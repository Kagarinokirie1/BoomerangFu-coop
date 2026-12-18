using BoomerangFuOnline.Net;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    internal static class ClientProxyDisguiseGuard
    {
        /// <summary>playerID → 主机下发的伪装下标（0 = 没伪装）。由 NetSyncBehaviour.ApplyDisguise 写入。</summary>
        internal static readonly System.Collections.Generic.Dictionary<int, byte> HostDisguise
            = new System.Collections.Generic.Dictionary<int, byte>();
    }

    [HarmonyPatch(typeof(Player), "set_IsDisguised")]
    internal static class ClientProxyNoSelfDisguisePatch
    {
        private static bool Prefix(Player __instance, bool value)
        {
            try
            {
                if (!value || __instance == null)
                {
                    return true;   // 取消伪装一律放行
                }
                var plugin = Plugin.Instance;
                if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
                {
                    return true;
                }
                if (plugin.Session.Role != NetRole.Client)
                {
                    return true;
                }
                if (__instance.playerID == plugin.Session.LocalPlayerId)
                {
                    return true;   // 本机自己的变装不问这里
                }
                byte want;
                if (ClientProxyDisguiseGuard.HostDisguise.TryGetValue(__instance.playerID, out want) && want != 0)
                {
                    return true;   // 主机确实让他变装了
                }
                return false;      // 主机没让变装：代理不许自己戴
            }
            catch
            {
                return true;
            }
        }
    }

    // 原版石头、竹子和陶罐会在每次穿戴时随机缩放。限定随机数作用域，避免影响其他系统。
    [HarmonyPatch(typeof(Player), "TurnOnDisguise")]
    internal static class DisguiseScalePatch
    {
        private static void Prefix(Player __instance, int disguiseIndex, out UnityEngine.Random.State? __state)
        {
            __state = null;
            var s = Plugin.Instance?.Session;
            if (s == null || !s.Connected || !s.WorldReady) return;
            int slot = s.Role == NetRole.Host ? __instance.playerID : SlotMap.Unmirror(__instance.playerID);
            __state = UnityEngine.Random.state;
            UnityEngine.Random.InitState(unchecked(s.PendingLevelSeed ^ (slot * 397) ^ (disguiseIndex * 7919)));
        }

        private static void Finalizer(UnityEngine.Random.State? __state)
        {
            if (__state.HasValue) UnityEngine.Random.state = __state.Value;
        }
    }
}
