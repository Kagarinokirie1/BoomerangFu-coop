using BoomerangFuOnline.Net;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    [HarmonyPatch(typeof(UIMenuPause), "UIResponse_Quit")]
    internal static class BlockQuitDuringOnlinePatch
    {
        private static bool Prefix()
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
            {
                return true;    // 单机照旧
            }

            // ★ 客机不许中途退出
            if (plugin.Session.Role == NetRole.Client)
            {
                Plugin.Log.LogInfo("[退出比赛] 客机联机中禁止退出比赛（保持与主机同步）");
                return false;
            }

            Plugin.Log.LogInfo("[退出比赛] 主机放开退出：回主菜单，之后可以重新开局");
            // UIManager.QuitMatch 的统一后缀负责复位。
            return true;
        }
    }
}
