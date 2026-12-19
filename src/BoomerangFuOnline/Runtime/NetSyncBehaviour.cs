using System;
using System.Collections;
using System.Collections.Generic;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    /// <summary>
    /// 每帧把网络和游戏接起来。
    ///
    /// 分工（0.5.1 起）：
    /// - 主机：用远端输入驱动代理模拟（游戏自己的 MoveActor），判定权只在这里
    /// - 客机：自己角色本地模拟；对端角色按 100ms 延迟回放两帧快照插值
    /// - 位置纠正：主机只在误差超阈值时软拉一把，既不每帧硬贴，也不清 velocity
    ///
    /// 之前的写法是每帧把代理 rigidbody 摆到客机上报的坐标并 velocity=0，
    /// 那是把"判定权威"建在 10Hz 延迟数据上：冲刺/击退/投掷后坐力全被抹平，
    /// 打击判定自然时有时无。现在位置以主机自己的模拟为准，上报只用来纠偏。
    /// </summary>
    public sealed partial class NetSyncBehaviour : MonoBehaviour
    {
        // 60Hz：30Hz 时冲刺这段每 33ms 才有一个采样点，客机插值出来就是一段段的。
        // 每包只带两个玩家的状态，带宽代价很小（镖已经是 60Hz）。
        private const float SnapshotInterval = 1f / 60f;
        // ★ 2.25.74：40 Hz → 60 Hz。输入上行量化误差从「平均 12.5 ms / 最坏 25 ms」
        // 降到「平均 8.3 ms / 最坏 16.7 ms」。客机的每次按键（挥刀/冲刺/扔镖）都靠这条上行，
        // 这 8~17 ms 是**异地能直接感觉到的固定开销**，且与网速无关。
        // 代价：每秒多 20 个 18 字节的包 ≈ 360 B/s，可以忽略。
        private const float InputInterval = 1f / 60f;
        private const float ClientPosInterval = 0.1f;

        /// <summary>
        /// 对端角色回放延迟（秒）。太短会追帧抖动，太长动作看着钝。
        ///
        /// ★ 2.25.72：从 const 改成**面板可调**（10 ms 一档以下只给 100/80/60 三档）。
        /// 这是异地联机手感里最大的一块固定开销 —— 0.1 s 等于凭空多 100 ms 延迟，
        /// 抖动小的时候压到 0.06 s 能直接省掉 40 ms 的「钝感」。
        /// 默认仍是 0.1（行为不变）；F1 面板上有三档按钮，按「网络：抖动 xx ms」来选。
        /// 判据：抖动 < 15 ms 用 60，15~30 用 80，> 30 用 100。
        /// </summary>
        public static float InterpDelay = 0.1f;

        /// <summary>回放缓冲最多留这么久，超过就丢，防止断线后攒一堆旧帧。</summary>
        private const float MaxBufferAge = 1f;

        /// <summary>位置误差超过这个值才纠正（单位：世界坐标，一个玩家直径约 1）。</summary>
        private const float HardCorrectThreshold = 1.8f;

        /// <summary>中等误差的软纠正阈值，避免在阈值边缘来回抖。</summary>
        private const float SoftCorrectThreshold = 0.9f;

        private const float HardCorrectBlend = 0.25f;
        private const float SoftCorrectBlend = 0.05f;

        public OnlineSession Session;

        private float _snapshotTimer;

        private float _syncBeatAt;
        private int _snapSentCount;
        private int _snapBeatSent;
        private int _snapErrorCount;
        private int _lastSnapRecv;
        private float _posTimer;
        private float _bindTimer;
        private float _diagTimer;

        private readonly Dictionary<int, RemoteInputSource> _remoteSources = new Dictionary<int, RemoteInputSource>();

        // ★ 2.25.57：2.25.56 那个「写旋转后复位子物体」每帧都调了 GetComponentsInChildren，
        // 每次都会新建一个数组 —— 角色层级越大（比如 Pineapple）分配越大、GC 抖动越明显，
        // 表现就是某些角色走路一卡一卡。这里按槽缓存一次，只有槽换了才重取。
        private readonly Dictionary<int, IgnoreParentRotation[]> _ignoreRotCache = new Dictionary<int, IgnoreParentRotation[]>();

        private readonly Dictionary<int, float> _proxyJumpLogAt = new Dictionary<int, float>();
        private readonly Dictionary<int, int> _proxyJumpLogCount = new Dictionary<int, int>();

        /// <summary>2.25.25：每个代理上一帧是否在挥刀（做边沿触发用）。</summary>
        private readonly Dictionary<int, bool> _proxyAttacking = new Dictionary<int, bool>();
        private readonly Dictionary<int, int> _animHash = new Dictionary<int, int>();
        private int _attackDiag;
        private int _sawAttackBit;
        private int _animHashDiag;
        private readonly Dictionary<int, (byte Sequence, bool Left)> _attacks = new Dictionary<int, (byte, bool)>();

        internal void RecordAttack(int id, bool left)
        {
            if (ScenarioCheck.Keys) KeyScenario.Write("出刀", id, "挥刀");
            if (ScenarioCheck.AwardTest != "" && Session.Role == NetRole.Host)
                Plugin.Log.LogInfo($"[重开出刀] 回合={Session.LoadedRound} 槽={id}");
            _attacks.TryGetValue(id, out var last);
            _attacks[id] = (unchecked((byte)(last.Sequence + 1)), left);
        }

        // 2.25.37：主机侧记录每个玩家的动画状态序列（用来拿真实的挥刀状态链）
        private readonly Dictionary<int, int> _hostAnimHash = new Dictionary<int, int>();
        private int _hostAnimDiag;
        // 2.25.33：客机上按主机槽记"上一次看到第几次挥刀"，以及本地代理的挥刀展示截止时刻
        private readonly Dictionary<byte, byte> _lastAttackSeq = new Dictionary<byte, byte>();
        private readonly Dictionary<int, float> _attackUntil = new Dictionary<int, float>();
        private readonly Dictionary<int, bool> _wasDead = new Dictionary<int, bool>();

        /// <summary>被对端通知放倒的玩家，别再回声报回去（否则两边互踢，一杀全倒）。</summary>
        private readonly HashSet<int> _suppressedDeath = new HashSet<int>();

        /// <summary>快照回放缓冲，按本地接收时间升序。</summary>
        private struct SnapEntry
        {
            public float RecvTime;
            public PlayerState[] Players;
            public int Count;
        }

        private readonly List<SnapEntry> _snaps = new List<SnapEntry>(64);
        private int _lastSnapshotSeq = -1;
        private int _lastClientPosSeq = -1;

        // 诊断累计
        private float _errSum;
        private int _errCount;
        private int _correctCount;

        public IReadOnlyDictionary<int, RemoteInputSource> RemoteSources => _remoteSources;

        internal void FreezePeerProxy(byte hostSlot)
        {
            RemoteInputSource source;
            if (!_remoteSources.TryGetValue(hostSlot, out source) || source == null)
            {
                return;
            }
            source.Push(default(InputFrame));
            Plugin.Log.LogWarning(string.Format(
                "[掉线清理] 代理槽 P{0} 已冻结（推一帧空输入，站在原地）", hostSlot + 1));
        }

        internal void OnPeerLost(byte hostSlot)
        {
            try
            {
                RemoteInputSource lost;
                if (_remoteSources.TryGetValue(hostSlot, out lost))
                {
                    _remoteSources.Remove(hostSlot);
                    var target = lost != null ? lost.Target : null;
                    if (lost != null)
                    {
                        RemoteInputSource.Detach(target);
                    }
                    Plugin.Log.LogWarning(
                        "[掉线清理] 槽 P" + (hostSlot + 1) + " 的代理已交回 AI" +
                        "（" + (target != null ? target.name : "空") + "）");
                }
                else
                {
                    Plugin.Log.LogWarning("[掉线清理] 槽 P" + (hostSlot + 1) + " 没有接管记录，跳过");
                }
                _lastAttackSeq.Remove(hostSlot);
                _teleports.Remove(hostSlot);
                _ignoreRotCache.Remove(hostSlot);   // 2.25.57：槽换人后朝向缓存也要作废
                _attackUntil.Remove(hostSlot);
                _powerShowRetryAt.Remove(hostSlot);
                _powerShowRetryType.Remove(hostSlot);
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[掉线清理] 交回 AI 失败：" + ex.Message);
            }
        }

        /// <summary>
        /// 对端"自己那个真人"在主机快照里的槽位。
        ///
        /// 注意这里不是 Session.RemotePlayerId：那个是「本端代表对端的 Bot 槽」(客机上=1)，
        /// 而主机快照里的 id 是主机自己的槽位，主机真人是 0。两者是镜像关系，
        /// 用 Session.RemotePlayerId 直接去快照里查，查到的是客机自己的代理。
        /// </summary>
        // 2.25.23：PeerSlotInSnapshot 已删除 —— 它把「本端槽」当「主机槽」去 Mirror，
        // 三开起就是错的（2 人时 1-x 恰好对称才没暴露）。所有调用点改成按槽采样/Unmirror。

        public void RegisterRemote(int playerId, RemoteInputSource source)
        {
            _remoteSources[playerId] = source;
        }

        private static string LocalCharName()
        {
            try
            {
                var gmC = Singleton<GameManager>.Instance;
                var pluginC = Plugin.Instance;
                if (gmC == null || pluginC == null || pluginC.Session == null)
                {
                    return "?";
                }
                var selfC = FindPlayer(gmC, pluginC.Session.LocalPlayerId);
                if (selfC == null || selfC.character == null)
                {
                    return "?";
                }
                return selfC.character.characterType.ToString();
            }
            catch
            {
                return "?";
            }
        }

        public void ClearAll()
        {
            _remoteSources.Clear();
            _ignoreRotCache.Clear();          // 2.25.57：新一局玩家对象全换了，缓存必须作废
            _wasDead.Clear();
            _suppressedDeath.Clear();
            _snaps.Clear();
            _teleports.Clear();
            ClearShieldFlash();
            _attacks.Clear();
            _lastAttackSeq.Clear();
            _dispatch = default;
            _lastSnapshotSeq = -1;
            _lastClientPosSeq = -1;
            _errSum = 0f;
            _errCount = 0;
            _correctCount = 0;
        }

        /// <summary>临时开关：验证"大厅卡死"是否由本循环引起</summary>
        private static readonly bool SuspendLoop = false;   // 恢复联机逻辑

        private int _actionFrame = -1;

        private void SendSnapshotIfDue()
        {
            if (InputDispatch.SnapshotDue(ref _snapshotTimer, Time.unscaledDeltaTime, SnapshotInterval, _actionFrame == Time.frameCount))
            {
                // ★ 2.25.93：**单独兜住 SendSnapshot。**
                // 以前它一抛异常，`Update` 后面那一大串（ClientPos/输入/结构检查）全被跳过，
                // 而且异常只在 Unity 日志里一闪 —— 表现就是「客机快照 0/s，但 Ping 照回」。
                try
                {
                    SendSnapshot();
                    _snapSentCount++;
                }
                catch (System.Exception ex)
                {
                    _snapErrorCount++;
                    if (_snapErrorCount <= 5)
                    {
                        Plugin.Log.LogError("[快照发送异常] 第 " + _snapErrorCount + " 次：" + ex);
                    }
                }
            }
        }

        private void Update()
        {
            if (SuspendLoop)
            {
                return;
            }
            // ★ 2.25.92：**心跳必须在 Connected 判断之前** —— 否则「主循环停了」和
            // 「Connected 变 false」在日志里长得一模一样，而这两种要改的地方完全不同。
            if (Time.realtimeSinceStartup - _syncBeatAt >= 5f)
            {
                _syncBeatAt = Time.realtimeSinceStartup;
                int sent = _snapSentCount - _snapBeatSent;
                _snapBeatSent = _snapSentCount;
                int recv = Session != null ? Session.SnapshotRecv : 0;
                int recvDelta = recv - _lastSnapRecv;
                _lastSnapRecv = recv;
                float gap = Session != null && Session.LastSnapshotAt > 0f
                    ? Time.realtimeSinceStartup - Session.LastSnapshotAt : -1f;
                var gmBeat = Singleton<GameManager>.Instance;
                string st = gmBeat != null ? gmBeat.gameState.ToString() : "?";
                Plugin.Log.LogInfo(string.Format(
                    "[同步心跳] 角色={0} 连接={1} 局状态={2} 5秒发出={3} 5秒收到={4} 距上帧={5:F1}s 发送异常={6} 代理={7} 帧={8} 待确认={9}",
                    Session != null ? Session.Role : NetRole.None,
                    Session != null && Session.Connected ? 1 : 0,
                    st, sent, recvDelta, gap, _snapErrorCount, _remoteSources.Count, Time.frameCount, Session?.PendingConfirmations ?? 0));
            }

            if (Session == null || !Session.Connected)
            {
                return;
            }

            if (_sampleRound != Session.PendingLevelPathStamp || _generation != Session.Generation)
            {
                _sampleRound = Session.PendingLevelPathStamp;
                _generation = Session.Generation;
                _snaps.Clear();
                _lastScoreSeq = -1;
                _scoreTimer = 0;
                _teleports.Clear();
                ClearShieldFlash();
                _attacks.Clear();
                _lastAttackSeq.Clear();
                _attackUntil.Clear();
                _proxyAttacking.Clear();
                _lastShownPowerAt.Clear();
                _lastShownPowerMask.Clear();
                _powerShowRetryAt.Clear();
                _powerShowRetryType.Clear();
                _proxySnapIgnoreUntil.Clear();
                _reviveHoldUntil.Clear();
                _selfSnapIgnoreUntil = _dashLeadUntil = 0f;
                Patches.ClientProxyDisguiseGuard.HostDisguise.Clear();
                TunnelSync.Reset();
                _lastSnapshotSeq = -1;
                _dispatch = default;
                _attackLatch = _dashLatch = _throwLatch = false;
            }
            Patches.HideLayoutPatch.Tick(Session);
            WorldSync.Tick(Session);
            // 每局开赛都会重建玩家，这里定期把"还没被接管的 Bot"接过来当远端玩家
            _bindTimer -= Time.unscaledDeltaTime;
            if (_bindTimer <= 0f)
            {
                _bindTimer = 1f;
                EnsureRemoteBound();
            }

            TickNameTags();
            CheckDeaths();
            if (ApplyMatchQuit()) return;
            ApplyRoundEnd();
            ApplySelfShield();
            HostAutoBalanceShield();
            EnsureMatchEndMenu();
            EnsureUnlockedMenuUsable();
            ApplyShrink();
            ApplyDiscBoom();
            Patches.FallingFloorListPatch.Apply(Session);
            // 镖的视觉同步：已改成"只造一个 SpriteRenderer"，不再复制整个 prefab
            DiscSync.Tick(Session, Time.unscaledDeltaTime);

            if (Session.Role == NetRole.Host)
            {
                // 代理卡死保护要在发快照之前跑：本帧修好、本帧就同步出去
                ProxyGuardTick();
                SendScoresTick();
                HostRoundEndWatch();
                HostSendMatchMode();
                SeekerPfxWatch();
                HideSeekLevelDiagTick();
                DumpSceneSpritesOnce();
            }
            else if (Session.Role == NetRole.Client)
            {
                ApplyScores();
                ApplySeekerIndex();
                SeekerPfxWatch();
                ClearSelfVelocityWhenIdle();
                DisguiseDiagTick();
                HideSeekLevelDiagTick();
                DumpSceneSpritesOnce();
            }


            if (Session.Role == NetRole.Client)
            {
                IngestSnapshot();
                ApplyRespawnPos();

                _posTimer -= Time.unscaledDeltaTime;
                if (_posTimer <= 0f)
                {
                    _posTimer = ClientPosInterval;
                    SendLocalPos();
                }
            }

            ObstacleSync.Tick(Session, Time.unscaledDeltaTime);
            PowerupSync.Tick(Session, Time.unscaledDeltaTime);

            DiagTick();
        }

        private static float _balanceNextAt;
        /// <summary>本回合已经给过自动平衡盾的 playerID（每回合只给一次）。</summary>
        private static readonly HashSet<int> _balanceGiven = new HashSet<int>();
        private static GameManager.GameState _balanceLastState = GameManager.GameState.Menu;

        internal static float BalanceShieldHoldUntil;
    }
}
