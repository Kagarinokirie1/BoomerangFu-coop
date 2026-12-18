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
            try
            {
                // 开局冷却 / 关卡去重 / 种子这些是"一局内"的状态，跨局必须清干净，
                // 否则回主菜单点开始会被 6 秒冷却挡住、或者卡在大厅。
                plugin.ResetMatchState();
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[退出比赛] 重置开局状态失败：" + ex.Message);
            }
            return true;
        }
    }
}
