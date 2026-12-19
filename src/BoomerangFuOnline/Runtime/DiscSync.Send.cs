using System.Collections.Generic;
using System.Text;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    internal static partial class DiscSync
    {
        // 取原版实际开关。投掷后停下的金镖不一定带生成光圈。
        private static int GoldenSpawnFlag(Disc d) =>
            d.IsGoldenDisc && d.goldenDiscSpawnPFX && d.goldenDiscSpawnPFX.activeInHierarchy
                ? OnlineSession.DiscState.GoldenSpawn : 0;

        private static void SendOwnDiscs(OnlineSession session)
        {
            var gm = Singleton<GameManager>.Instance;
            if (gm == null || gm.players == null)
            {
                return;
            }

            if (session.Role != NetRole.Host || gm.activeDiscs == null) return;
            // 复活会清空玩家的引用，场上真镖仍可能带有主人。只按活动实例发一次。
            var list = new OnlineSession.DiscState[32];
            int n = 0;
            var seen = new HashSet<ushort>();
            foreach (var d in gm.activeDiscs)
            {
                if (n == list.Length) break;
                if (!d || !d.gameObject.activeInHierarchy) continue;
                ushort id = NetIdOf(d);
                if (id == 0 || !seen.Add(id)) continue;
                var owner = d.DiscOwner;
                n = owner == null ? AddPublic(d, list, n) : Add(owner, d, list, n, owner.playerID, session.Role);
            }
            session.SendDiscState(list, n);
        }

        /// <summary>2.19.7：没有主人的镖（被缴械掉出来的）也要能发给客机。OwnerId 用 255 表示「无主」。</summary>
        private static int AddPublic(Disc d, OnlineSession.DiscState[] list, int n)
        {
            if (d == null || n >= list.Length)
            {
                return n;
            }
            var t = d.transform;
            var pos = t.position;
            var c = d.projectileColor;
            if (c.a < 0.05f)
            {
                c.a = 1f;
            }
            list[n] = new OnlineSession.DiscState
            {
                NetId = NetIdOf(d),
                OwnerId = 255,
                Powerup = (int)d.discPowerup,
                X = pos.x,
                Y = pos.y,
                RotZ = t.eulerAngles.z,
                VX = d.velocity.x,
                VY = d.velocity.y,
                Movement = (byte)d.movement,
                Visible = 1,
                Flags = (ushort)(
                    (d.isMiniDisc ? 1 : 0) |
                    (d.IsGoldenDisc ? 2 : 0) | GoldenSpawnFlag(d) |
                    ((d.movement == Projectile.Movement.Free ||
                      d.movement == Projectile.Movement.Dropped) ? 4 : 0) |
                    (IsDrilling(d) ? 8 : 0) |
                    ((d.movement == Projectile.Movement.Controlled) ? 16 : 0) |
                    (IsFlagOn(d, ref _burnField, "isBurning") ? 32 : 0) |
                    (IsFlagOn(d, ref _slimeField, "isSliming") ? 64 : 0) |
                    (HasLiveGrenade(d) ? 256 : 0)),
                Color = c,
            };
            return n + 1;
        }

        private static bool HasLiveGrenade(Disc d)
        {
            try
            {
                return d != null && d.grenadeInstance != null && d.grenadeInstance.gameObject.activeSelf;
            }
            catch { return false; }
        }

        private static int Add(Player owner, Disc d, OnlineSession.DiscState[] list, int n, int slot, NetRole role)
        {
            if (d == null || n >= list.Length)
            {
                return n;
            }
            if (role == NetRole.Host && d.DiscOwner == owner)
                RecentOwners[NetIdOf(d)] = (owner, Time.realtimeSinceStartup);
            var t = d.transform;
            var pos = t.position;
            var c = d.projectileColor;
            // 掉在地上变回公共色的镖 projectileColor 会被改成 discColorPublic，alpha 可能很小，
            // 这里兜一下，免得客机拿到一个透明镖
            if (c.a < 0.05f)
            {
                c.a = 1f;
            }
            list[n] = new OnlineSession.DiscState
            {
                // ★ v8：主机分配稳定编号；客机发的编号主机侧用不上（RenderPeerDiscs 会跳过客机的镖）
                NetId = role == NetRole.Host ? NetIdOf(d) : (ushort)0,
                OwnerId = (byte)slot,
                Powerup = (int)d.discPowerup,
                X = pos.x,
                Y = pos.y,
                RotZ = t.eulerAngles.z,
                VX = d.velocity.x,
                VY = d.velocity.y,
                Movement = (byte)d.movement,
                Visible = 1,
                // bit0=迷你镖 bit1=金镖 bit2=静止（落地/插地上不转）
                // bit3=正在钻（drillingPFX） bit4=受控飞行（controlledBoundaryPFX）
                Flags = (ushort)(
                    (d.isMiniDisc ? 1 : 0) |
                    (d.IsGoldenDisc ? 2 : 0) | GoldenSpawnFlag(d) |
                    ((d.movement == Projectile.Movement.Free ||
                      d.movement == Projectile.Movement.Dropped) ? 4 : 0) |
                    (IsDrilling(d) ? 8 : 0) |
                    ((d.movement == Projectile.Movement.Controlled) ? 16 : 0) |
                    (IsFlagOn(d, ref _burnField, "isBurning") ? 32 : 0) |
                    (IsFlagOn(d, ref _slimeField, "isSliming") ? 64 : 0) |
                    // bit7 = 主人正在召回（Disc.retrievePFX 的开关条件，Disc.cs:502）
                    (IsOwnerRetrieving(d) ? 128 : 0) |
                    // ★ 2.19.8 bit8 = **引信真的在跑**（grenadeInstance 处于激活态）
                    (HasLiveGrenade(d) ? 256 : 0)),
                Color = c,
            };
            // 诊断（2.4.75）：召回蓄力到底有没有值 —— bit7 一直不亮就是卡在这一步
            try
            {
                if (d.DiscOwner != null && d.DiscOwner.retrieveCharge > 0f
                    && _retrieveDiagAt < Time.realtimeSinceStartup)
                {
                    _retrieveDiagAt = Time.realtimeSinceStartup + 0.5f;
                    Plugin.Log.LogInfo(
                        $"[镖光圈] 主机召回蓄力 charge={d.DiscOwner.retrieveCharge:F2} " +
                        $"镖={d.name} 上报bit7={(IsOwnerRetrieving(d) ? 1 : 0)}");
                }
            }
            catch { }

            return n + 1;
        }

        /// <summary>
        /// 镖的回放延迟。
        ///
        /// 包是 30Hz 发的（33ms 一个），留 50ms 保证渲染时刻永远落在"上一段和这一段之间"，
        /// 这样位置是连续的；小于 33ms 的话每段末端都会撞到 t=1 卡一下，看起来像一抽一抽。
        /// </summary>
        private const float DiscInterpDelay = 0.033f;
    }
}
