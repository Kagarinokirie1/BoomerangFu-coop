using BoomerangFuOnline.Net;
using BoomerangFuOnline.Runtime;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    [HarmonyPatch(typeof(Player), "PickUpDisc")]
    internal static class ProxyDiscGrantCounterPatch
    {
        private static int _diag;

        private static void Postfix(Player __instance, Collider2D collider, bool __runOriginal)
        {
            if (!__runOriginal || __instance == null)
            {
                return;
            }
            // 2.11.4：`collider == null` 是 RespawnDiscRoutine 补的；
            // `collider != null` 是代理当场把自己的镖捡回来（贴墙扔出去立刻回手，原版行为）。
            // 两种都要告诉客机"手上多了一颗"，否则客机会一直空手。
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
            {
                return;
            }
            if (plugin.Session.Role != NetRole.Host)
            {
                return;
            }
            if (plugin.Session.IsLocal(__instance.playerID) || plugin.Session.HostCpu(__instance.playerID))
            {
                return;   // 只管代理：主机本体不需要下发
            }
            DiscSync.ProxyRespawnCount++;
            if (_diag++ < 10)
            {
                Diag.Log(
                    $"[持镖同步] 代理 #{__instance.playerID} 补到一颗镖（计数={DiscSync.ProxyRespawnCount}）→ 通知客机");
            }
        }
    }
}
