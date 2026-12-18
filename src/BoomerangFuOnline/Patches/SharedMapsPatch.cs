using BoomerangFuOnline.Net;
using BoomerangFuOnline.Runtime;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    [HarmonyPatch(typeof(UIMenuMatchSettings), "UIResponse_Fight")]
    internal static class SharedMapsPatch
    {
        private static bool Prefix()
        {
            var s = Plugin.Instance?.Session;
            if (s == null || s.Role != NetRole.Host || SharedMaps.HasSelection(s))
                return true;
            Plugin.Instance.Panel.WarnMaps();
            return false;
        }
    }

    // 原版跳图会在已生成的列表中插入地图，也需满足本场交集。
    [HarmonyPatch(typeof(LevelManager), "InsertLevelNextInPlaylist")]
    internal static class SharedMapInsertPatch
    {
        private static bool Prefix(LevelAsset __0)
        {
            var s = Plugin.Instance?.Session;
            return s == null || s.Role != NetRole.Host || SharedMaps.AllowInsert(s, __0);
        }
    }
}
