using System;
using System.Collections;
using System.Collections.Generic;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    public sealed partial class NetSyncBehaviour
    {
        /// <summary>
        /// 临时探针：定位"客机开局两个人都跳两下（进入跳一下、读秒结束后又跳一下）"。
        ///
        /// 每 0.1 秒记一次本体/代理的 y 曲线，另外单独抓两种"看起来就是跳"的帧：
        ///   · 单帧 y **往上弹**（>0.25）—— 已经落地又被抬起来；
        ///   · 单帧 |Δy| 很大（>1.0）—— 直接被搬走。
        /// 只读，不改任何状态。定位完连这个方法和字段一起删。
        /// </summary>
        internal void ArmJumpTrail()
        {
            _jtUntil = Time.realtimeSinceStartup + 9f;
            _jtNext = 0f;
            _jtSelfId = 0;
            _jtProxyId = 0;
            Diag.Log("[跳跃探针] 开始记录开局 9 秒内的 y 曲线（本体 / 代理）");
        }

        private void JumpTrailTick()
        {
            if (Session == null || Session.Role != NetRole.Client)
            {
                return;
            }
            float now = Time.realtimeSinceStartup;
            if (now > _jtUntil)
            {
                return;
            }
            var gm = Singleton<GameManager>.Instance;
            if (gm == null || gm.players == null)
            {
                return;
            }
            var self = FindPlayer(gm, Session.LocalPlayerId);
            Player proxy = null;
            foreach (var kv in _remoteSources)
            {
                if (kv.Value != null && kv.Value.Target != null)
                {
                    proxy = kv.Value.Target;
                    break;
                }
            }
            if (self == null)
            {
                return;
            }

            float sy = self.transform.position.y;
            float py = proxy != null ? proxy.transform.position.y : 0f;
            int sid = self.GetInstanceID();
            int pid = proxy != null ? proxy.GetInstanceID() : 0;

            if (sid == _jtSelfId)
            {
                float d = sy - _jtLastSelfY;
                if (d > 0.25f)
                {
                    Diag.Log($"[跳跃探针] 本体 y 往上弹 {_jtLastSelfY:F2} → {sy:F2} (+{d:F2}) 局状态={gm.gameState} 出生中={self.isSpawningIn} 状态={self.actorState}");
                }
                else if (Mathf.Abs(d) > 1.0f)
                {
                    Diag.Log($"[跳跃探针] 本体 y 被搬 {_jtLastSelfY:F2} → {sy:F2} ({d:F2}) 局状态={gm.gameState} 状态={self.actorState}");
                }
            }
            if (proxy != null && pid == _jtProxyId)
            {
                float d = py - _jtLastProxyY;
                if (d > 0.25f)
                {
                    Diag.Log($"[跳跃探针] 代理 y 往上弹 {_jtLastProxyY:F2} → {py:F2} (+{d:F2}) 局状态={gm.gameState} 出生中={proxy.isSpawningIn} 状态={proxy.actorState}");
                }
                else if (Mathf.Abs(d) > 1.0f)
                {
                    Diag.Log($"[跳跃探针] 代理 y 被搬 {_jtLastProxyY:F2} → {py:F2} ({d:F2}) 局状态={gm.gameState} 状态={proxy.actorState}");
                }
            }
            _jtSelfId = sid;
            _jtLastSelfY = sy;
            _jtProxyId = pid;
            _jtLastProxyY = py;

            if (now >= _jtNext)
            {
                _jtNext = now + 0.1f;
                Plugin.Log.LogInfo(
                    $"[跳跃曲线] {now:F2} 局状态={gm.gameState}" +
                    $" | 本体#{self.playerID} y={sy:F2} 出生中={self.isSpawningIn} 状态={self.actorState}" +
                    (proxy != null
                        ? $" | 代理#{proxy.playerID} y={py:F2} 出生中={proxy.isSpawningIn} 状态={proxy.actorState}"
                        : " | 代理=无"));
            }
        }

        private readonly Dictionary<int, int> _barFixLogged = new Dictionary<int, int>();

        /// <summary>把每个 HealthBar 的 followTarget 重新绑到"当前那个 Player"身上。</summary>
        private void RebindHealthBars(GameManager gm)
        {
            var bars = gm.healthBars;
            if (bars == null)
            {
                return;
            }
            for (int i = 0; i < bars.Length; i++)
            {
                var bar = bars[i];
                if (bar == null || bar.player == null)
                {
                    continue;
                }
                int pid = bar.player.playerID;

                // 不能直接用 FindPlayer —— 它可能返回那个停在出生点的幽灵对象，
                // 而 bar.followTarget 恰好也是它，于是"看起来一致"就跳过了，
                // UI 就一直留在原地。这里挑"真正在场上跑"的那一个。
                Player real = null;
                for (int j = 0; j < gm.players.Count; j++)
                {
                    var cand = gm.players[j];
                    if (cand == null || cand.playerID != pid)
                    {
                        continue;
                    }
                    if (IsUsableRemote(cand))
                    {
                        real = cand;
                        break;
                    }
                    if (real == null)
                    {
                        real = cand;
                    }
                }
                if (real == null)
                {
                    continue;
                }
                if (bar.followTarget != real.transform)
                {
                    bar.followTarget = real.transform;
                    bar.player = real;
                    Plugin.Log.LogInfo(
                        $"[生命值UI] 槽 {i} 重新绑定到 playerID={pid} " +
                        $"({real.name} @ {real.transform.position.x:F1},{real.transform.position.y:F1})");
                }
            }
        }

        private int _convergeDiag;
        private int _selfInputDiag;
        private bool _typesDumpedOnce;
        private int _platDump;
        private int _powerupDump;
        private int _lastPowerupSeen = -1;
        private int _settingsDump;
        private bool _settingsApplied;
        /// <summary>已经套用过的设置包序号（0 表示还没套用过）。</summary>
        private int _appliedSetSeq;
        private int _transitionFix;
        private int _mapHashDump;
        private InterpolatedTransform _selfInterp;

        /// <summary>客机侧：把主机判定的击退效果施加到自己的角色上。</summary>
        private void ApplyPeerKnockback(SnapEntry entry)
        {
            if (Session.Role != NetRole.Client)
            {
                return;
            }
            var gm = Singleton<GameManager>.Instance;
            if (gm == null || gm.players == null)
            {
                return;
            }
            var self = FindPlayer(gm, Session.LocalPlayerId);
            if (self == null || self.actorState != Actor.ActorState.Alive)
            {
                return;
            }

            // 快照里"代表我"的那一槽 = 主机视角的客机槽
            int mySlotInPeerView = SlotMap.Unmirror(Session.LocalPlayerId);
            for (int i = 0; i < entry.Count; i++)
            {
                var st = entry.Players[i];
                if (st.Id != mySlotInPeerView)
                {
                    continue;
                }
                var peerVel = new Vector2(st.VX, st.VY);
                // 只把"明显是被打飞"的速度接过来，正常移动/冲刺不干扰本地手感
                // 窗口内每帧都对齐，窗口外只有速度够大才接管。
                // 只在速度大的那一帧对齐是不够的：下一帧速度掉下去，
                // 主机那边的纠正立刻又把代理拉回去了。
                bool inWindow = Time.realtimeSinceStartup < _alignUntil;
                bool fastEnough = peerVel.magnitude >= KnockbackThreshold;
                if (!inWindow && !fastEnough)
                {
                    return;
                }
                if (fastEnough)
                {
                    _alignUntil = Time.realtimeSinceStartup + 0.5f;
                    // 击退期间把收敛拉到 1.0（直接贴权威位置）。
                    // 平时 0.3 的收敛要 3 帧才到位，撞飞这种大幅位移在碰撞瞬间就对不上了 ——
                    // 你看到的"撞的距离不一样"就是这几帧的差。
                    _convergeBoostUntil = Time.realtimeSinceStartup + 0.4f;
                }
                else
                {
                    // 窗口尾段：速度已经衰减到阈值以下，这时候别再去写 velocity ——
                    // 写 0 等于把正在滑行的角色一脚刹停，也是一种"被拽住"的手感。
                    return;
                }
                // 只给速度，绝不写位置。
                //
                // 之前这里写过 self.transform.position = (st.X, st.Y) —— 那是【100ms 前的快照位置】，
                // 每帧把客机瞬移回 100ms 前，表现出来就是"被一直往回拖"。
                // 那个"拉回"根本不是主机的纠正造成的（主机侧 dist 一直只有 0.24，在死区内
                // 完全没纠正），是我自己在客机侧拖的。
                self.velocity = peerVel;
                var rbSelf = self.GetComponent<Rigidbody2D>();
                if (rbSelf != null)
                {
                    rbSelf.velocity = Vector2.zero;
                }
                if (_knockDiag++ % 20 == 0)
                {
                    Plugin.Log.LogInfo(
                        $"[击退同步] 主机判定我被撞飞：({peerVel.x:F1},{peerVel.y:F1}) 已应用到自己角色");
                }
                return;
            }
        }

        private int _knockDiag;
        private int _pullDiag;
        private int _discCountDiag;
        private Vector2 _lastProxyPos;
        private float _knockWindowUntil;
        /// <summary>被撞的判定阈值。之前用 4，实测代理被撞后 Actor.velocity 峰值只有 2~3，永远不触发。</summary>
        private const float KnockbackThreshold = 1.2f;

        /// <summary>击退后持续对齐位置的截止时间。</summary>
        private float _alignUntil;
        private float _convergeBoostUntil;

        /// <summary>按"当前时间 - 回放延迟"采样对端位置，在相邻两帧之间插值。</summary>
        private bool SampleRemote(int remoteId, float renderTime, out Vector3 pos, out float rotZ)
        {
            return SampleRemote(remoteId, renderTime, out pos, out rotZ, out _);
        }

        private bool SampleRemote(int remoteId, float renderTime, out Vector3 pos, out float rotZ, out byte flags)
        {
            return SampleRemote(remoteId, renderTime, out pos, out rotZ, out flags, out _, out _, out _);
        }

        private bool SampleRemote(int remoteId, float renderTime, out Vector3 pos, out float rotZ, out byte flags, out int powerup, out int livesLeft, out byte actorState)
        {
            return SampleRemote(remoteId, renderTime, out pos, out rotZ, out flags, out powerup, out livesLeft, out actorState, out _, out _);
        }

        public void ResetPerMatchState()
        {
            try
            {
                _proxyState.Clear();
                _proxyPowerInit.Clear();
                _lastShownPowerMask.Clear();
                _powerShowRetryAt.Clear();
                _powerShowRetryType.Clear();
                _matchStartAt = Time.realtimeSinceStartup;
                _matchEnded = false;
                _matchEndedAt = 0f;
                _matchEndForcedAt = 0f;
                Plugin.Log.LogInfo("[道具同步] 新一局：代理状态已重置（不会再把上局道具当新捡的）");
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[道具同步] 重置代理状态失败：" + ex.Message);
            }
        }

        private static readonly HashSet<int> _proxyPowerInit = new HashSet<int>();

        /// <summary>
        /// 代理头顶道具提示的补播（2.4.76）。
        ///
        /// AlertBar 只有一个槽位：主机拿到道具那一刻，客机这边可能正在显示别的东西
        /// （复活提示、名牌），提示直接被顶掉 —— 表现就是"主机捡了心灵控制，
        /// 客机头上什么都不显示"。这里记下这次要显示的类型，0.6 秒后再补一次。
        /// </summary>
        private static readonly Dictionary<int, float> _powerShowRetryAt = new Dictionary<int, float>();
        private static readonly Dictionary<int, PowerupType> _powerShowRetryType = new Dictionary<int, PowerupType>();

        /// <summary>本局开始时刻（2.4.91）：开局头两秒的道具同步不弹提示。</summary>
        private static float _matchStartAt;

        /// <summary>客机上次上报的按住投掷状态（2.6.8）。</summary>
        private static bool _lastThrowHeldSent;

        /// <summary>
        /// 整场已经结束（2.4.96）。
        ///
        /// 主机的 RoundEnd 包是按回合发的，整场结束那一回合它可能又来一条，
        /// 客机收到后把结算页重新推上来 —— 盖住刚弹出的获胜页，看起来像
        /// "进了个页面又退回来了"。整场结束后一律不再响应回合结束。
        /// </summary>
        private static bool _matchEnded;
        private static float _matchEndedAt;
        private static float _matchEndForcedAt;
    }
}
