using System.Collections.Generic;
using System.Text;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    /// <summary>
    /// 回旋镖表现同步（0.7.9 重做）。
    ///
    /// 0.7.8 的三次尝试都失败，根因写清楚一次，免得再走回头路：
    ///   - prefab 上的 sprite 全叫 "Disc"（GoldenShadow:Disc / Grenade:Disc / 本体），按名字挑不出本体；
    ///   - 手搓 SpriteRenderer 只有一张静止图 + 一个基础材质，游戏的真镖是
    ///     discRenderer（ColorManager.discMaterial，_Color/_OccludedColor 两个属性的特殊 shader）
    ///     + discAnimator（SpinSpeed 驱动的旋转动画）两件套一起才像镖，缺一样就退化成圆盘；
    ///   - 直接 Instantiate 整个 prefab 会出现贯穿全场的白条，那条白条是 Telekinesis:Pushwave 粒子。
    ///
    /// 现在的做法：克隆 prefab 的整条层级，然后把"会跑逻辑的东西"全拆掉——
    /// MonoBehaviour（Disc/Projectile/InterpolatedTransform/Grenade…）、Collider2D、Rigidbody2D、
    /// 以及 ParticleSystem/LineRenderer/TrailRenderer（白条就出在这里）。
    /// 留下来的正好是"渲染 + 动画"两层，所以外观和游戏里一模一样。
    /// 染色用游戏自己的 ColorManager.SetDiscColor，材质和属性块都由它给。
    ///
    /// 另外同步方向做成双向：客机扔的镖现在也会出现在主机画面里（踢掉"主机上不存在"的抱怨）。
    /// 判定仍然只在主机 —— 这里的影子镖没有任何碰撞体。
    /// </summary>
    internal static partial class DiscSync
    {
        // 镖的位置上报频率。原来是 30Hz，客机看到的镖就是字面意义的 30 帧；
        // 40 还不够丝滑（飞镖一闪而过，33ms 一步很扎眼），这里直接跟物理帧走 60Hz。
        // 场上最多两三颗镖，一帧几十字节，带宽完全不是问题。
        private const float SendInterval = 1f / 60f;

        /// <summary>影子镖的 Z，和游戏 ThrowDisc 里写死的 -0.75 对齐。</summary>
        private const float ShadowZ = -0.75f;

        private static float _sendTimer;
        private static int _lastSeq = -1;

        private static readonly Dictionary<int, Shadow> _shadows = new Dictionary<int, Shadow>();

        private static readonly Dictionary<int, float> _recycledTomb = new Dictionary<int, float>();
        private const float TombSeconds = 3f;
        private static int _tombBlocked;
        private static float _tombLogAt;

        private static void PruneTombstones()
        {
            if (_recycledTomb.Count < 24)
            {
                return;
            }
            float now = Time.realtimeSinceStartup;
            var old = new List<int>();
            foreach (var kv in _recycledTomb)
            {
                if (now - kv.Value > TombSeconds)
                {
                    old.Add(kv.Key);
                }
            }
            for (int i = 0; i < old.Count; i++)
            {
                _recycledTomb.Remove(old[i]);
            }
        }

        private static readonly Dictionary<int, ushort> _netIds = new Dictionary<int, ushort>();
        private static ushort _nextNetId = 1;

        /// <summary>主机侧：给一颗镖分配（或取回）稳定编号。0 表示"无编号"。</summary>
        internal static ushort NetIdOf(Disc d)
        {
            if (d == null)
            {
                return 0;
            }
            int iid = d.GetInstanceID();
            if (_netIds.TryGetValue(iid, out ushort id))
            {
                return id;
            }
            id = _nextNetId++;
            if (_nextNetId == 0)
            {
                _nextNetId = 1;   // 跳过 0
            }
            _netIds[iid] = id;
            return id;
        }

        /// <summary>主机侧：查一颗镖已经分配过的编号（不会新分配）。</summary>
        internal static ushort NetIdOfMapped(Disc d)
        {
            if (d == null)
            {
                return 0;
            }
            return _netIds.TryGetValue(d.GetInstanceID(), out ushort id) ? id : (ushort)0;
        }

        /// <summary>主机侧：取走编号（镖要消失了，之后不该再有它的状态）。</summary>
        // 只为刚从本人手中转为公共状态的同一颗真镖保留短期归属。
        private static readonly Dictionary<ushort, (Player owner, float at)> RecentOwners =
            new Dictionary<ushort, (Player, float)>();
        internal static bool RecentlyOwned(ushort id, Player player) =>
            RecentOwners.TryGetValue(id, out var value) && value.owner == player &&
            Time.realtimeSinceStartup - value.at <= 0.6f;

        internal static bool TakeNetId(Disc d, out ushort id)
        {
            id = 0;
            if (d == null)
            {
                return false;
            }
            int iid = d.GetInstanceID();
            if (!_netIds.TryGetValue(iid, out id))
            {
                return false;
            }
            RecentOwners.Remove(id);
            _netIds.Remove(iid);
            return true;
        }

        internal static void ResetNetIds()
        {
            RecentOwners.Clear();
            _netIds.Clear();
            _nextNetId = 1;
        }
        private static readonly HashSet<int> _ownerDumped = new HashSet<int>();

        private sealed class Shadow
        {
            public GameObject Go;
            public Renderer Main;
            public Animator Animator;
            public Color Applied;
            /// <summary>金镖专属的发光/生成特效，非金镖必须关掉（prefab 里默认是开的）。</summary>
            public GameObject GoldenPfx;
            public GameObject GoldenSpawnPfx;
            /// <summary>第二轮清扫做过了没有（见 StripLogic 的注释）。</summary>
            public bool Swept;

            // ── 位置插值（客机视角的镖不再 30Hz 跳）──
            //
            // 以前收到一帧 DiscState 就直接把 transform 摆过去，而包是 30Hz 发的 ——
            // 于是客机看到的镖就是"每秒 30 帧"，和周围 60 帧的世界一比非常明显。
            // 现在按"收到时间"记录上一段和这一段，渲染时用当前时间 - 延迟在两段之间插值，
            // 和玩家位置回放用的是同一套思路。
            public Vector3 FromPos;
            public float FromRot;
            public float FromTime;
            public Vector3 ToPos;
            public float ToRot;
            public float ToTime;
            public bool HaveSegment;

            /// <summary>
            /// 拖尾。真镖的拖尾是 Disc.AddTrail() 在运行时向 ParticleManager 要的，
            /// 不在 prefab 层级里 —— 当初"克隆 prefab 拆逻辑"那一轮根本没带上，
            /// 所以客机看到的镖是光秃秃飞过去的，主机那边却拖一条同色的尾巴。
            /// 这里照 Disc.AddTrail() 的做法补一条，挂在影子镖自己身上跟着走。
            /// </summary>
            public ParticleSystem Trail;
            public Color TrailColor = new Color(0f, 0f, 0f, 0f);

            /// <summary>这颗镖属于哪个槽（用来在回手时把光圈画到手上）。</summary>
            public int OwnerId;

            /// <summary>镖带的道具位掩码（火焰/冰冻要走地面特效）。</summary>
            public int Powerup;
            /// <summary>上一次发地面特效的位置（按 0.4 格间隔发，和真镖一致）。</summary>
            public Vector3 LastFxPos;
            public bool FxInited;

            // ── 钻头 / 受控飞行的表现 ──
            // 这两个粒子是 Disc prefab 上的子物体，影子镖克隆后还在，但没人按状态开关它，
            // 所以主机看到"镖在钻墙""镖被遥控着飞"，客机什么都看不到。
            /// <summary>主机下发的状态位（v8 扩到 16 位；含 bit5 燃烧 / bit6 结冰 / bit7 召回）。</summary>
            public ushort Flags;

            /// <summary>正在做爆炸前的闪烁（用来在拿掉爆炸镖后把颜色还原）。</summary>
            public bool Blinking;

            public ParticleSystem DrillingPfx;
            public ParticleSystem BoundaryPfx;
            public bool DrillingOn;
            public bool BoundaryOn;

            /// <summary>召回光圈（Disc.retrievePFX 的影子版，2.4.73）。</summary>
            public ParticleSystem RetrievePfx;
            public bool RetrieveOn;

            /// <summary>没有 retrieve 粒子时的替代光圈播放节流（2.4.79）。</summary>
            public float RetrieveFallbackAt;

            /// <summary>v8：最后一次在 DiscState 里出现的时间（消失判定给它一点宽限，防抖）。</summary>
            public float LastSeenAt;
        }

        public static void Tick(OnlineSession session, float dt)
        {
            TickThrowTraces();
            TrackSelfAfterTeleport();
            if (session == null || !session.Connected)
            {
                DestroyAll();
                ResetNetIds();
                return;
            }

            var gm = Singleton<GameManager>.Instance;
            if (gm == null || gm.gameState != GameManager.GameState.Playing)
            {
                // 回到菜单/换关时清空，别让上一局的镖停在画面上
                DestroyAll();
                ResetNetIds();
                return;
            }

            try
            {
                if (session.Role == NetRole.Host)
                {
                    while (session.NextThrow()) SpawnFromPeerThrow(session);
                    GoldenRecovery.Tick(session, gm);
                    if (NetworkClock.Due(ref _sendTimer, dt, 1f / 60f))
                    {
                        CaptureHands(session);
                        SendOwnDiscs(session);
                    }
                    return;
                }
                for (int id = 0; id < session.LocalCount; id++) ApplyHandsAuthority(session, id);
                ApplyDiscLife(session);   // v8：先把主机明说的"这颗没了"处理掉
                RenderPeerDiscs(session);
                SmoothShadows();
            }
            catch (System.Exception ex)
            {
                _errorCount++;
                if (_errorCount <= 3)
                {
                    Plugin.Log.LogError("[镖同步] 本帧出错（已吞掉，避免刷屏）：" + ex);
                }
            }
        }

        /// <summary>2.13.5 诊断：客机瞬移后本机是不是又动了一段（"额外冲刺"到底是谁在动）。</summary>
        private static void TrackSelfAfterTeleport()
        {
            float now = Time.realtimeSinceStartup;
            if (now >= Patches.ClientTeleportPatch.TrackUntil)
            {
                return;
            }
            if (now < Patches.ClientTeleportPatch.TrackNextAt)
            {
                return;
            }
            Patches.ClientTeleportPatch.TrackNextAt = now + 0.05f;
            try
            {
                var session = Plugin.Instance != null ? Plugin.Instance.Session : null;
                if (session == null || !session.Connected)
                {
                    return;
                }
                var self = FindPlayer(session.LocalPlayerId);
                if (self == null)
                {
                    return;
                }
                var p = self.transform.position;
                Plugin.Log.LogInfo(
                    $"[瞬移跟踪] 本机 pos=({p.x:F2},{p.y:F2}) |vel|={self.velocity.magnitude:F2} " +
                    $"冲刺={self.IsDashing} dashCd={(self.canDash ? "可" : "冷却")} 手={self.HasDiscs}");
            }
            catch { }
        }

        private static int _errorCount;
        private static int _drillDiag;
        private static int _drillCloneDiag;
        private static float _discDiagAt;
        private static int _cellErr;
        private static int _blinkLog;

        /// <summary>召回蓄力诊断限流（2.4.75）。</summary>
        private static float _retrieveDiagAt;

        private static readonly Dictionary<Disc, float> _throwTraces = new Dictionary<Disc, float>();
        private static readonly Dictionary<Disc, int> _throwTraceSteps = new Dictionary<Disc, int>();
    }
}
