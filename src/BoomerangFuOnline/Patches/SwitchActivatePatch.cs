using System.Collections.Generic;
using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    internal static class SwitchSync
    {
        internal static bool ApplyingRemote { get; private set; }
        private static readonly Dictionary<string, Switch> Cache = new Dictionary<string, Switch>();
        private static readonly System.Reflection.MethodInfo Activate = AccessTools.Method(typeof(Switch), "Activate");

        internal static void Reset()
        {
            ApplyingRemote = false;
            Cache.Clear();
        }

        internal static void Tick(OnlineSession s)
        {
            if (s == null || !s.Connected || !s.WorldReady || s.Role != NetRole.Client) return;
            if (Cache.Count == 0 && s.HasSwitchEvents)
            {
                foreach (var sw in Object.FindObjectsOfType<Switch>())
                    Cache[WorldKey.Path(sw.transform)] = sw;
            }
            while (s.TryDequeueSwitchFlip(out string key))
            {
                if (!Cache.TryGetValue(key, out var sw) || sw == null)
                {
                    Plugin.Log.LogWarning("[开关同步] 找不到开关 " + key);
                    continue;
                }
                if (!sw.isActive) continue;
                try
                {
                    // 同步调用实际翻转方法，避免协程恢复时已离开远端应用区间。
                    ApplyingRemote = true;
                    Activate.Invoke(sw, new object[] { null });
                    Plugin.Log.LogInfo($"[开关同步] 已执行 {key} 冷却={sw.cooldownTimer:F2}");
                }
                finally { ApplyingRemote = false; }
            }
        }
    }

    [HarmonyPatch(typeof(Switch), "Activate")]
    internal static class SwitchActivatePatch
    {
        private static bool Prefix()
        {
            var s = Plugin.Instance?.Session;
            return s == null || !s.Connected || s.Role == NetRole.Host || SwitchSync.ApplyingRemote;
        }

        private static void Postfix(Switch __instance)
        {
            var s = Plugin.Instance?.Session;
            if (s != null && s.Connected && s.Role == NetRole.Host)
                s.SendSwitchFlip(WorldKey.Path(__instance.transform));
        }
    }
}
