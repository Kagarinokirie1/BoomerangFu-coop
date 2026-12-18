using BoomerangFuOnline.Net;
using BoomerangFuOnline.Runtime;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    // 客机不能让本地碰撞再随机选一次出口，也不能推开其他玩家。
    [HarmonyPatch(typeof(Player), "EnterManhole")]
    internal static class ManholePatch
    {
        private static bool Prefix(Player __instance, Manhole manhole)
        {
            var s = Plugin.Instance?.Session;
            if (s == null || !s.Connected) return true;
            if (s.Role == NetRole.Client) return false;
            TunnelSync.Change(__instance, manhole, 1);
            return true;
        }
    }

    [HarmonyPatch(typeof(Player), "ExitManhole")]
    internal static class ManholeExitPatch
    {
        private static void Postfix(Player __instance, Manhole manhole)
        {
            var s = Plugin.Instance?.Session;
            if (s != null && s.Connected && s.Role == NetRole.Host)
                TunnelSync.Change(__instance, manhole, 2);
        }
    }

    [HarmonyPatch(typeof(Actor), "TeleportalToTargetPosition")]
    internal static class PortalPatch
    {
        private static bool Prefix(Actor __instance)
        {
            var s = Plugin.Instance?.Session;
            if (!(__instance is Player p) || s == null || !s.Connected) return true;
            if (s.Role == NetRole.Client) return false;
            TunnelSync.Warp(p);
            return true;
        }
    }
}
