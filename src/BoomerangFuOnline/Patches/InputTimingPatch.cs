using BoomerangFuOnline.Net;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    [HarmonyPatch(typeof(PlayerInput), "Update")]
    internal static class InputTimingPatch
    {
        private static readonly System.Reflection.MethodInfo Sample =
            AccessTools.Method(typeof(RewiredController), "Update");

        // 原版已处理冲刺、瞬移与瞄准，本地动作可以立即上行，避免等待其他组件和动画。
        [HarmonyPriority(Priority.Last)]
        private static void Postfix(PlayerInput __instance)
        {
            var plugin = Plugin.Instance;
            var s = plugin?.Session;
            if (s?.Role != NetRole.Client || !s.Connected || !s.WorldReady || !plugin.Sync ||
                !__instance.player || !s.IsLocal(__instance.player.playerID) ||
                Singleton<GameManager>.Instance.gameState != GameManager.GameState.Playing) return;
            plugin.Sync.SendLocalInputOnce(__instance.player.playerID);
        }

        [HarmonyPriority(Priority.First)]
        private static void Prefix(PlayerInput __instance)
        {
            var plugin = Plugin.Instance;
            var s = plugin?.Session;
            if (s == null || !s.Connected || !__instance.player || !plugin.Sync) return;
            if (!s.IsLocal(__instance.player.playerID))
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
            if (__instance.inputThrow) plugin.Sync.CaptureRelease(__instance.player.playerID);
        }
    }
}
