using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    [HarmonyPatch(typeof(Player), "OnPickupColliderTriggered")]
    internal static class HostPeerDiscPickupGuardPatch
    {
        /// <summary>出生后这段时间内不许代理捡自己的镖（只针对贴墙那种当帧捡回）。</summary>
        private const float GuardWindow = 0.25f;

        private static int _diag;

        private static bool Prefix(Player __instance, Collider2D collider)
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
            {
                return true;
            }
            if (plugin.Session.Role != NetRole.Host || __instance == null || collider == null)
            {
                return true;
            }
            if (plugin.Session.IsLocal(__instance.playerID) || plugin.Session.HostCpu(__instance.playerID))
            {
                return true;   // 主机本体不管
            }
            if (!collider.CompareTag("Disc"))
            {
                return true;
            }
            var disc = collider.GetComponent<Disc>();
            if (disc == null || disc.DiscOwner != __instance)
            {
                return true;   // 别人的镖 / 公共镖：原版怎么判就怎么判
            }
            if (disc.movement == Projectile.Movement.Returning
                || disc.movement == Projectile.Movement.Controlled)
            {
                return true;   // 召回/受控：正常接自己的镖
            }
            if (DiscHostEchoRecyclePatch.AgeOf(disc) >= GuardWindow)
            {
                return true;   // 飞出去过一阵子了，原版逻辑照旧
            }
            if (_diag++ < 20)
            {
                Plugin.Log.LogInfo(
                    $"[镖同步] 代理不捡刚出手的镖（movement={disc.movement} 位置=" +
                    $"({disc.transform.position.x:F2},{disc.transform.position.y:F2})）" +
                    "→ 这是贴墙出生在身上的那种，留着交给收镖逻辑");
            }
            return true;
        }
    }
}
