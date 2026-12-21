using System.Collections.Generic;
using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    [HarmonyPatch(typeof(Disc), "Init")]
    internal static class HostPeerDiscBornPatch
    {
        private static void Postfix(Disc __instance)
        {
            DiscHostEchoRecyclePatch.MarkBorn(__instance);
        }
    }

    [HarmonyPatch(typeof(Disc), "FixedUpdate")]
    internal static class DiscHostEchoRecyclePatch
    {
        /// <summary>出生后这么多秒还贴在主人身上，就认为没飞出去。</summary>
        private const float Grace = 0.15f;

        /// <summary>离代理这么近就算"贴着主人"。</summary>
        private const float TooClose = 1.5f;

        private static readonly Dictionary<int, float> BornAt = new Dictionary<int, float>();
        private static int _diag;

        /// <summary>这颗镖出生多久了（秒）；没记录过返回极大值。</summary>
        internal static float AgeOf(Disc d)
        {
            if (d == null)
            {
                return float.MaxValue;
            }
            if (BornAt.TryGetValue(d.GetInstanceID(), out float born))
            {
                return Time.realtimeSinceStartup - born;
            }
            return float.MaxValue;
        }

        internal static void MarkBorn(Disc d)
        {
            if (d == null)
            {
                return;
            }
            if (BornAt.Count > 512)
            {
                BornAt.Clear();
            }
            BornAt[d.GetInstanceID()] = Time.realtimeSinceStartup;
        }

        private static void Postfix(Disc __instance)
        {
            try
            {
                if (__instance == null || __instance.isMiniDisc || __instance.IsGoldenDisc || !__instance.gameObject.activeInHierarchy)
                {
                    return;
                }
                var plugin = Plugin.Instance;
                if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
                {
                    return;
                }
                // 只在主机侧做：主机才是"代理那颗真镖"的产地
                if (plugin.Session.Role != NetRole.Host)
                {
                    return;
                }
                // ★ 2.25.23：主机侧只要"主人是客机代理"（playerID != 0）就处理。
                // 以前写的是 Mirror(LocalPlayerId) = 恒等于 1，只认第一个客机。
                var owner = __instance.DiscOwner;
                if (owner == null || plugin.Session.IsLocal(owner.playerID) || plugin.Session.HostCpu(owner.playerID))
                {
                    return;
                }
                if (__instance.movement == Projectile.Movement.Returning
                    || __instance.movement == Projectile.Movement.Controlled)
                {
                    return;
                }

                int id = __instance.GetInstanceID();
                float born;
                if (!BornAt.TryGetValue(id, out born))
                {
                    BornAt[id] = Time.realtimeSinceStartup;
                    return;
                }
                if (Time.realtimeSinceStartup - born < Grace)
                {
                    return;
                }

                float dist = Vector2.Distance(
                    __instance.transform.position, owner.transform.position);
                if (dist >= TooClose)
                {
                    return;
                }

                // 客机那颗已经弹回手里了，主机这颗留着只会自己分裂爆炸 → 按回手收掉
                if (_diag++ < 20)
                {
                    Plugin.Log.LogInfo(
                        $"[镖同步] 客机的镖贴着代理 {dist:F2} 格没飞出去（已回手）→ 主机这颗收掉，" +
                        $"movement={__instance.movement} 位置=({__instance.transform.position.x:F2}," +
                        $"{__instance.transform.position.y:F2})");
                }
                __instance.GetPickedUp();

                // ★ 2.11.2：提前收掉这颗，就替它把原版该给的那颗镖排上。
                // 原版贴墙这颗会被主人捡回（等于白扔一颗、手上不变），
                // 或者飞到 0.45 秒后分裂，再由 MultiDiscBurst 里 RespawnDisc(3.25f) 补回来。
                // 我们现在提前收掉，如果不排这一颗，客机就会一直空手（玩家看着"扔完没镖了"）。
                float delay = 1.75f;
                try
                {
                    if (__instance.discPowerup.HasPowerup(PowerupType.MultiDisc))
                    {
                        delay = 3.25f;   // 和 Disc.cs:1299-1302 一致
                    }
                }
                catch { }
                owner.RespawnDisc(delay);
            }
            catch { }
        }
    }
}
