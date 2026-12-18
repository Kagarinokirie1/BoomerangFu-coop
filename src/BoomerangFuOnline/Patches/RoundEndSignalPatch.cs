using BoomerangFuOnline.Net;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    [HarmonyPatch(typeof(GameManager), "EndRound")]
    internal static class RoundEndSignalPatch
    {
        private static void Prefix(GameManager __instance)
        {
            try
            {
                var plugin = Plugin.Instance;
                string role = plugin != null && plugin.Session != null
                    ? plugin.Session.Role.ToString()
                    : "?";
                string state = __instance != null ? __instance.gameState.ToString() : "?";
                Plugin.Log.LogInfo($"[回合结束] EndRound 进来了 role={role} 局状态={state}");
                if (plugin == null || plugin.Sync == null)
                {
                    return;
                }
                // 2.22.5：走和轮询同一个去重入口，两边都到也只发一次
                plugin.Sync.NotifyRoundEndOnce("EndRound");
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[回合结束] 通知客机失败：" + ex.Message);
            }
        }
    }

    // 原版金镖在专用协程内直接显示结算，不会调用 EndRound。
    [HarmonyPatch(typeof(GameManager), "AddGoldenDiscPoint")]
    internal static class GoldenDiscPointPatch
    {
        private static void Postfix(Player winningPlayer)
        {
            if (winningPlayer)
                Plugin.Instance?.Sync?.NotifyRoundEndOnce("金镖得分", winningPlayer);
        }
    }
}
