using BoomerangFuOnline.Net;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    [HarmonyPatch(typeof(UIManager), "PushMenu")]
    internal static class NoInstructionsPatch
    {
        private static bool Prefix(UIMenuBase menu)
        {
            try
            {
                if (menu == null || menu.MenuID != UIMenuBase.MenuType.Instructions)
                {
                    return true;
                }
                var plugin = Plugin.Instance;
                if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
                {
                    return true;   // 单机照旧
                }
                Plugin.Log.LogInfo("[操作提示] 联机中跳过「操作方法」菜单");
                return false;
            }
            catch
            {
                return true;
            }
        }
    }
    [HarmonyPatch(typeof(UIMenuInstructions), "ShowInstructionPanels")]
    internal static class NoInstructionsPanelsPatch
    {
        private static bool Prefix()
        {
            try
            {
                var plugin = Plugin.Instance;
                if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
                {
                    return true;   // 单机照旧
                }
                Plugin.Log.LogInfo("[操作提示] 联机中跳过操作面板（不暂停、不糊屏）");
                return false;
            }
            catch
            {
                return true;
            }
        }
    }
}