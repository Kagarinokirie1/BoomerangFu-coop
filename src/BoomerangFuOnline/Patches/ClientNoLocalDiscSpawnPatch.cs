using BoomerangFuOnline.Net;
using BoomerangFuOnline.Runtime;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    [HarmonyPatch(typeof(Player), "ThrowDisc")]
    internal static class ClientNoLocalDiscSpawnPatch
    {
        private static int _logged;

        private static void Prefix(Player __instance, out bool __state)
        {
            __state = __instance != null && __instance.HasGoldenDisc == Player.HoldingGoldenDisc.IsHolding;
        }

        private static void Postfix(Player __instance, bool __result, bool __state)
        {
            if (!__result || __instance == null)
            {
                return;
            }
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
            {
                return;
            }
            if (plugin.Session.Role != NetRole.Client)
            {
                return;
            }
            if (!plugin.Session.IsLocal(__instance.playerID))
            {
                return;   // 只管本机；代理那颗是主机在模拟
            }
            DiscSync.LocalThrowCount[__instance.playerID]++;   // 和主机的确认数对齐用（见 ApplyHandsAuthority）

            var list = __instance.thrownDiscs;
            Disc disc = __state ? __instance.thrownGoldenDisc :
                list != null && list.Count > 0 ? list[list.Count - 1] : null;
            if (disc == null)
            {
                return;
            }
            try
            {
                DiscPickupProbePatch.Suppress = true;
                disc.GetPickedUp();
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[镖同步] 客机收掉本地镖失败：" + ex.Message);
            }
            finally
            {
                DiscPickupProbePatch.Suppress = false;
            }
            if (_logged++ < 10)
            {
                Plugin.Log.LogInfo(
                    "[镖同步] 客机本地不保留这颗镖（真身由主机下发；手上镖数听主机）");
            }
        }
    }
}
