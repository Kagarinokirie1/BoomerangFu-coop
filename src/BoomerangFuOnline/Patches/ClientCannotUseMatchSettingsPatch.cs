using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace BoomerangFuOnline.Patches
{
    internal static class MatchSettingsClientLock
    {
        private static int _logged;

        internal static bool IsClientInMatchSettings()
        {
            try
            {
                var plugin = Plugin.Instance;
                if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
                {
                    return false;
                }
                if (plugin.Session.Role != NetRole.Client)
                {
                    return false;
                }
                var ui = Singleton<UIManager>.Instance;
                var cur = ui != null ? ui.GetCurrentMenu() : null;
                if (cur == null || cur.MenuID != UIMenuBase.MenuType.MatchSettings)
                {
                    return false;
                }
                if (_logged++ % 20 == 0)
                {
                    Plugin.Log.LogInfo("[设置锁] 客机在比赛设置页的按键/点击已忽略（只许主机操作）");
                }
                return true;
            }
            catch
            {
                return false;
            }
        }
    }

    [HarmonyPatch(typeof(UIButton), "OnSubmit")]
    internal static class ClientNoMatchSettingsSubmitPatch
    {
        private static bool Prefix()
        {
            return !MatchSettingsClientLock.IsClientInMatchSettings();
        }
    }

    [HarmonyPatch(typeof(Button), "OnPointerClick")]
    internal static class ClientNoMatchSettingsClickPatch
    {
        private static bool Prefix(PointerEventData eventData)
        {
            return !MatchSettingsClientLock.IsClientInMatchSettings();
        }
    }
}