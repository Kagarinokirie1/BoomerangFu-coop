using System;
using System.Collections;
using System.Collections.Generic;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    public sealed partial class NetSyncBehaviour
    {
        private void SendLocalPos()
        {
            // 方案 1（主机权威）下，客机不再上报位置。
            //
            // 之前客机会把自己的位置报给主机，主机再用它去纠正代理。
            // 但客机位置现在本身由权威驱动 —— 权威没动、客机就没动、上报的就是出生点，
            // 主机于是把明明在走的代理又拉回出生点，客机跟着回去，形成死循环
            // （现象：往外走或者被撞都"回到原位"）。
            // 位置既然只有主机一个来源，这个上行就没有意义了。
            return;
        }

        private int _lastHostDiscs = -1;
        private int _animDumpCount;
        private int _lastWantDiscs = -1;
        private int _moveDiag;
        private bool _lastWantAiming;

        private bool _lastRetrieve;


        /// <summary>拼一个相对路径，用于诊断。</summary>
        private static string PathOf(Transform t, Transform root)
        {
            if (t == null)
            {
                return "null";
            }
            var s = t.name;
            var p = t.parent;
            int guard = 0;
            while (p != null && p != root && guard++ < 8)
            {
                s = p.name + "/" + s;
                p = p.parent;
            }
            return s;
        }

        /// <summary>全层级按名字找一个对象（Find 只查直接子级，游戏会把特效重新挂到手上）。</summary>
        private static GameObject FindDeep(Transform root, string name)
        {
            if (root == null)
            {
                return null;
            }
            var all = root.GetComponentsInChildren<Transform>(true);
            for (int i = 0; i < all.Length; i++)
            {
                if (all[i] != null && all[i].name == name)
                {
                    return all[i].gameObject;
                }
            }
            return null;
        }
        private bool _lastHostAiming;
        private int _hostAimDiag;

        private void SendSnapshot()
        {
            var gm = Singleton<GameManager>.Instance;
            if (gm == null)
            {
                return;
            }
            var me = FindPlayer(gm, Session.LocalPlayerId);
            if (me != null && me.HasDiscs != _lastHostDiscs)
            {
                _lastHostDiscs = me.HasDiscs;
                Diag.Log($"[持镖同步] 主机本体 HasDiscs → {me.HasDiscs}，将随快照下发");
            }
            if (me != null && me.IsAiming != _lastHostAiming)
            {
                _lastHostAiming = me.IsAiming;
                Plugin.Log.LogInfo($"[瞄准同步] 主机本体 IsAiming → {me.IsAiming}，将随快照下发");
            }

            // 主机侧瞄准状态诊断（每 2 秒一次）。
            // 之前客机一直收到 wantAiming=false，怀疑主机自己压根没进瞄准态。
            if (me != null && _hostAimDiag++ % 60 == 0)
            {
                var inp = me.GetComponent<PlayerInput>();
                float aimTimer = -1f;
                try
                {
                    var fld = typeof(Actor).GetField("aimTimer",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    if (fld != null)
                    {
                        aimTimer = (float)fld.GetValue(me);
                    }
                }
                catch { }
                Diag.Log(
                    $"[瞄准诊断] 主机本体 IsAiming={me.IsAiming} aimTimer={aimTimer:F2} " +
                    $"inputThrowHeld={(inp != null && inp.inputThrowHeld)} HasDiscs={me.HasDiscs}");
            }

            var snapshot = new WorldSnapshot();
            var settings = Singleton<SettingsManager>.Instance;
            snapshot.TeamRevives = settings && settings.teamMatch && settings.MatchSettings.teamRevives;
            if (settings && settings.matchType == SettingsManager.MatchType.HideAndSeek && Session.WorldReady)
                CaptureHidePhase(gm, snapshot);
            if (settings && settings.matchType == SettingsManager.MatchType.GoldenDisc &&
                settings.GetVictoryCondition == VictoryCondition.Survival)
                snapshot.GoldenGoal = gm.goldenGoalScore;
            // 计数放在循环外，否则每帧只打到一个玩家，代理的数值永远看不到
            bool dumpCounts = _discCountDiag++ % 60 == 0;
            for (int i = 0; i < gm.players.Count && snapshot.PlayerCount < SlotMap.MaxSlots; i++)
            {
                var p = gm.players[i];
                // 原版逐个生成玩家，不把还在待机区的坐标送入客机插值缓冲。
                if (!IsUsableRemote(p))
                {
                    continue;
                }
                if (dumpCounts)
                {
                    Plugin.Log.LogInfo(
                        $"[镖数量诊断] 主机 #{p.playerID} HasDiscs={p.HasDiscs} " +
                        $"pending={p.pendingDiscs} Golden={p.HasGoldenDisc} " +
                        $"攻击次数={p.attacksLeft}");
                }

                // 2.25.27：主机侧也记一条"这一帧在下发挥刀"，否则事后无法判断"发没发"
                // ★ 2.25.37：把主机上真实的动画状态序列打出来。
                // 主机上代理挥刀是正常的，它一定会走出一串真实状态；
                // 拿到这串就能在客机上照抄同一个顺序，不必再猜状态名。
                try
                {
                    if (p.character != null && p.character.anim != null)
                    {
                        int hNow = p.character.anim.GetCurrentAnimatorStateInfo(0).fullPathHash;
                        int hLast;
                        if (_hostAnimHash.TryGetValue(p.playerID, out hLast) && hLast != hNow
                            && _hostAnimDiag++ < 60)
                        {
                            Plugin.Log.LogInfo(
                                $"[动画序列] 主机 #{p.playerID} {hLast} → {hNow} attacking={p.IsAttacking} lunging={p.isLunging}");
                        }
                        _hostAnimHash[p.playerID] = hNow;
                    }
                }
                catch { }
                bool attackingNow = p.IsAttacking || p.isLunging;
                // 连击的两刀之间不一定有空闲快照。最近一刀的手别随序号持续发送。
                _attacks.TryGetValue(p.playerID, out var swing);
                byte extVal = (byte)((p.IsFrozen ? 1 : 0) | (p.isOnFire ? 2 : 0) |
                                     (p.HasGoldenDisc == Player.HoldingGoldenDisc.IsThrown ? 4 : 0) |
                                     (attackingNow ? 8 : 0) | (p.IsDashing ? 16 : 0) |
                                     (swing.Left ? 32 : 0) | (ShieldFlashActive(p) ? 64 : 0) |
                                     (p.HasGoldenDisc == Player.HoldingGoldenDisc.IsDropped ? 128 : 0));

                var rb = p.GetComponent<Rigidbody2D>();
                snapshot.Players[snapshot.PlayerCount++] = new PlayerState
                {
                    Id = (byte)p.playerID,
                    GoldenTime = p.goldenHoldTime,
                    ReviveProgress = snapshot.TeamRevives && p.actorState == Actor.ActorState.Dead
                        ? (byte)Mathf.RoundToInt(Mathf.Clamp01(p.reviveTimer / Actor.reviveDuration) * 255f) : (byte)0,
                    X = p.transform.position.x,
                    Y = p.transform.position.y,
                    // 必须用 Actor.velocity，不是 rb.velocity。
                    // 这游戏的移动是 MoveActor 直接改 transform.position，
                    // 物理体几乎不动，rb.velocity 永远是 0 —— 拿它当击退量等于什么都没发。
                    VX = p.velocity.x,
                    VY = p.velocity.y,
                    ActorState = (byte)p.actorState,
                    // bit1: 手里有没有镖；bit2: 是不是在瞄准（举手）。
                    // 代理不跑本地逻辑，这两个状态都得靠快照带过去，
                    // 否则它会一直卡在"举着镖瞄准"的姿势上。
                    // bit1: 手里有镖；bit2: 正在瞄准；bit3: 正在移动。
                    // 代理不跑本地位移，MoveSpeed 动画参数一直是初始值，
                    // 表现就是"主机站着不动，客机那边一直在原地跑"。
                    // bit4: 正在召回（长按 L 把飞出去的镖吸回来）。
                    // 游戏里由 retrieveCharge > 0 驱动：retrievePFX 亮 + IsRetrieving 动作。
                    // bit5: 无敌（复活的保护罩），bit6: 道具护盾
                    // bit0: 手里拿着金镖（"两个镖"其实是 一颗普通 + 一颗金镖，
                    // 金镖走 HasGoldenDisc，不在 HasDiscs 里，所以 bit7 永远不亮）
                    Flags = (byte)(
                        (p.HasGoldenDisc == Player.HoldingGoldenDisc.IsHolding ? 1 : 0) |
                        (p.HasDiscs > 0 ? (1 << 1) : 0) |
                        (p.IsAiming ? (1 << 2) : 0) |
                        (IsMoving(p) ? (1 << 3) : 0) |
                        (p.retrieveCharge > 0f ? (1 << 4) : 0) |
                        (p.IsInvulnerable ? (1 << 5) : 0) |
                        (p.IsShielded ? (1 << 6) : 0) |
                        // bit7: 手里是两颗（金镖双持）。只发"有没有镖"是布尔值，
                        // 双持永远传不过去 —— 这就是"主机视角我双持、客机视角只有一把"。
                        (p.HasDiscs >= 2 ? (1 << 7) : 0)),
                    RotationZ = p.transform.eulerAngles.z,
                    // 手里持有的道具：图标和"下次扔出去是什么镖"都得两边一致
                    Powerup = (int)p.activePowerup,
                    LivesLeft = (byte)Mathf.Max(0, p.numLivesLeft),
                PowerupPick = PowerupPickOf(p.playerID),
                // bit0 = 冻住（冰面）。客机靠这一位决定"显示成冰块"和"不能动"。
                // bit1 = 正在燃烧（2.4.73）。
                // 以前完全没同步：主机身上着火、客机代理看着干干净净，
                // 直到一条 PlayerDied(fire) 过来人突然倒下 —— 就是"没火焰但会死"。
                // bit2（2.22.6）= 金镖已经扔出去了（Player.HoldingGoldenDisc.IsThrown）。
                // 为什么必须单独发：Player.HasGoldenDisc 的 setter 在「变成 No/IsDropped」时会
                // 扣一手时间（Player.cs:553：goldenHoldTime -= goldenGoalScore * 0.05f），
                // 而 IsThrown 不扣。我们以前只发 bit0（= IsHolding），金镖一飞出去客机就把
                // 代理写成 No —— 每投掷往返一次客机白扣 5%，两端进度越走越远。
                // 这是 Ext 里的空闲位，PlayerState 布局没变，协议仍是 v8。
                // 2.24.0：伪装的**具体形态**（玩家当前激活的那个 disguise 子物体下标 + 1；0 = 没伪装）。
                // 状态本身仍然由主机这边的 IsDisguised 决定，这里只把「变成哪个物件」带过去。
                Disguise = DisguiseIndexOf(p),
                // 2.25.25：bit3 = 正在近战（挥刀）；2.25.30 抽成 extVal 便于对照日志
                Ext = extVal,
                // 2.25.33：事件计数（每挥一次 +1），客机看变化就播
                AttackSeq = swing.Sequence,
                TeleportSeq = unchecked((byte)p.metadata.Teleports),
                ReverseTicks = ReverseClock(p),
                    RetrieveTicks = (byte)Mathf.Clamp(Mathf.RoundToInt(p.retrieveCharge * 160f), 0, 255),
                };
                TunnelSync.Capture(p, ref snapshot.Players[snapshot.PlayerCount - 1]);
            }
            Session.SendSnapshot(snapshot);
        }


        private sealed class ProxyGuard
        {
            public Vector3 LastPos;
            public float InputSince;
            public float StuckSince;
            public float LastGateLog;
            public float LastNoGateLog;
            /// <summary>上次补头顶名牌的时间。</summary>
            public float LastNameTag;
            public int FixCount;
            public bool AimLogged;
        }

        private readonly Dictionary<int, ProxyGuard> _proxyGuards = new Dictionary<int, ProxyGuard>();

        /// <summary>有方向输入持续这么久还没动，才开始怀疑卡死。</summary>
        private const float StuckInputTime = 0.4f;

        /// <summary>冲刺(0.55s)/突进(0.5s)冷却的最长合法时长，超过就当它坏了。</summary>
        private const float StuckTolerate = 1.2f;

        /// <summary>出生动画最长时长（0.2+0.5+0.5），超过就认为 isSpawningIn 卡住了。</summary>
        private const float SpawnInTolerate = 3.0f;
    }
}
