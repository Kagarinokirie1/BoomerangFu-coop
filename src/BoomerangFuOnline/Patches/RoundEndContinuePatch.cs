using BoomerangFuOnline.Net;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    // 客机先按重开会自行清分并开始等地图，主机仍然可能停在颁奖页甚至退出。
    [HarmonyPatch(typeof(UIMenuMatchEnd), "UIResponse_Rematch")]
    internal static class HostOnlyRematchPatch
    {
        private static int _last = -1;
        private static bool Prefix(UIMenuMatchEnd __instance)
        {
            var s = Plugin.Instance?.Session;
            if (s == null || !s.Connected) return true;
            if (SilentTestPatch.Enabled && Runtime.ScenarioCheck.Rematch && !Runtime.RematchScenario.Clicking)
                return false;
            if (s.Role != NetRole.Client)
            {
                if (_last == UnityEngine.Time.frameCount) return false;
                _last = UnityEngine.Time.frameCount;
                return true;
            }
            __instance.rematchButton?.GetComponent<UIButtonStyle>()?.Shake();
            Plugin.Log.LogInfo("[整场重开] 客机等待主机继续");
            return false;
        }
    }

    /// <summary>
    /// 回合结算界面只允许主机点「继续」。
    ///
    /// 客机自己点继续会走 UIMenuRoundEnd.ContinueToNextRound()——
    /// 那是"本机推进到下一回合"的本地流程，会自己加载下一张图。
    /// 而联机时关卡是主机决定的（LevelPath 包 + rematch 跟随），
    /// 客机抢跑就变成：客机先进了一张图、主机还在结算界面，
    /// 之后主机的关卡路径才到 —— 两边卡在不同地图上，谁都动不了。
    ///
    /// 所以客机这个入口直接封掉：等主机点，客机靠已有的"跟随主机"路径进下一关。
    /// </summary>
    [HarmonyPatch(typeof(UIMenuRoundEnd), "UIResponse_Continue")]
    internal static class HostOnlyRoundEndContinuePatch
    {
        private static int _last = -1;
        private static bool Prefix(UIMenuRoundEnd __instance)
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
            {
                return true;   // 单机照旧
            }
            if (plugin.Session.Role == NetRole.Host)
            {
                if (SilentTestPatch.Enabled && Runtime.ScenarioCheck.Rematch) return Runtime.RematchScenario.Clicking;
                if (_last == UnityEngine.Time.frameCount) return false;
                _last = UnityEngine.Time.frameCount;
                if (Runtime.ScenarioCheck.Clash) return Runtime.ClashScenario.Continuing;
                if (SilentTestPatch.Enabled && Runtime.ScenarioCheck.Team) return Runtime.TeamScenario.Continuing;
                if (SilentTestPatch.Enabled && Runtime.ScenarioCheck.HidePlay) return Runtime.HideScenario.Continuing;
                if (SilentTestPatch.Enabled && Runtime.ScenarioCheck.Golden) return Runtime.GoldenScenario.Continuing;
                // 静默混战和地形演练只接受脚本的继续请求，避免后台按键越过最后一回合。
                if (SilentTestPatch.Enabled && Runtime.ScenarioCheck.TestVoyage && !Runtime.VoyageScenario.Continuing)
                {
                    Plugin.Log.LogInfo("[静默测试] 已忽略演练之外的继续请求");
                    return false;
                }
                return true;
            }

            try
            {
                var fld = AccessTools.Field(typeof(UIMenuRoundEnd), "continueButton");
                var btn = fld != null ? fld.GetValue(__instance) as UnityEngine.UI.Button : null;
                if (btn != null)
                {
                    var style = btn.GetComponent<UIButtonStyle>();
                    if (style != null)
                    {
                        style.Shake();
                    }
                }
            }
            catch { }
            Plugin.Log.LogInfo("[结算] 客机不能推进回合，等主机点继续（客机会跟随主机的下一关）");
            return false;
        }
    }
}
