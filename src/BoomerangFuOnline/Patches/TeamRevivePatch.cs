using BoomerangFuOnline.Net;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    // 插值中的队友有可能仍踩在倒地角色上。客机不得从这次接触自行启动复活。
    [HarmonyPatch(typeof(Player), "AddReviveTime")]
    internal static class TeamRevivePatch
    {
        private static bool Prefix()
        {
            var s = Plugin.Instance?.Session;
            return s == null || !s.Connected || s.Role != NetRole.Client ||
                !Singleton<SettingsManager>.Instance.teamMatch;
        }
    }
}
