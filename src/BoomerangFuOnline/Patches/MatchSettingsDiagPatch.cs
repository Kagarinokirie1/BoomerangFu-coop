using BoomerangFuOnline.Net;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    internal static class MatchSettingsDiag
    {
        internal static void Log(string what, bool withStack = false)
        {
            try
            {
                var plugin = Plugin.Instance;
                string role = plugin != null && plugin.Session != null
                    ? plugin.Session.Role.ToString()
                    : "?";
                string menu = "?";
                string state = "?";
                try
                {
                    var ui = Singleton<UIManager>.Instance;
                    var cur = ui != null ? ui.GetCurrentMenu() : null;
                    menu = cur != null ? cur.MenuID.ToString() : "无";
                    var gm = Singleton<GameManager>.Instance;
                    state = gm != null ? gm.gameState.ToString() : "?";
                }
                catch { }
                Plugin.Log.LogWarning($"[比赛设置诊断] {what} role={role} 当前菜单={menu} 局状态={state}");
                if (withStack)
                {
                    Plugin.Log.LogWarning("[比赛设置诊断] 调用栈：" + System.Environment.StackTrace);
                }
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(UIMenuMatchSettings), "UIResponse_Fight")]
    internal static class MatchSettingsFightDiagPatch
    {
        private static void Prefix()
        {
            MatchSettingsDiag.Log("UIResponse_Fight（开始比赛）←", withStack: true);
        }
    }

    [HarmonyPatch(typeof(UIMenuMatchSettings), "UIResponse_DeathMatch")]
    internal static class MatchSettingsDeathMatchDiagPatch
    {
        private static void Prefix() { MatchSettingsDiag.Log("UIResponse_DeathMatch（自由击杀）←"); }
    }

    [HarmonyPatch(typeof(UIMenuMatchSettings), "UIResponse_TeamUp")]
    internal static class MatchSettingsTeamUpDiagPatch
    {
        private static void Prefix() { MatchSettingsDiag.Log("UIResponse_TeamUp（组队）←"); }
    }

    [HarmonyPatch(typeof(UIMenuMatchSettings), "UIResponse_HideAndSeek")]
    internal static class MatchSettingsHideAndSeekDiagPatch
    {
        private static void Prefix() { MatchSettingsDiag.Log("UIResponse_HideAndSeek（捉迷藏）←"); }
    }

    [HarmonyPatch(typeof(UIMenuMatchSettings), "UIResponse_GoldenBoomerang")]
    internal static class MatchSettingsGoldenDiagPatch
    {
        private static void Prefix() { MatchSettingsDiag.Log("UIResponse_GoldenBoomerang（金色回旋镖）←"); }
    }
}