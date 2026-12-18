using BoomerangFuOnline.Net;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    [HarmonyPatch(typeof(PlayerInput), "Update")]
    internal static class InputTimingPatch
    {
        private static readonly System.Reflection.MethodInfo Sample =
            AccessTools.Method(typeof(RewiredController), "Update");

        [HarmonyPriority(Priority.First)]
        private static void Prefix(PlayerInput __instance)
        {
            var plugin = Plugin.Instance;
            var s = plugin?.Session;
            if (s == null || !s.Connected || !__instance.player || !plugin.Sync) return;
            if (__instance.player.playerID != s.LocalPlayerId)
            {
                plugin.Sync.PrepareRemoteInput(__instance.player);
                return;
            }
            if (s.Role != NetRole.Client || !s.WorldReady ||
                Singleton<GameManager>.Instance.gameState != GameManager.GameState.Playing) return;

            // 原版这两个 Update 没有固定先后。只在尚未采样时提前运行同一控制器，
            // 按键映射、手柄、暂停键和原版冷却都交给游戏处理。
            var controller = __instance.rewiredController;
            if (controller && controller.isActiveAndEnabled && !ScenarioInputPatch.Sampled(controller))
                Sample.Invoke(controller, null);
            // 原版会在 Update 返回前清空松键。实物镖仍由可靠投掷事件生成。
            if (__instance.inputThrow) plugin.Sync.CaptureRelease();
        }
    }
}
