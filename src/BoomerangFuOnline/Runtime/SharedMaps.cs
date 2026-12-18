using System.Collections.Generic;
using BoomerangFuOnline.Net;

namespace BoomerangFuOnline.Runtime
{
    internal static class SharedMaps
    {
        internal const string Empty = "所选地图没有全员都能玩的关卡，请在地图设置中加入基础地图。";

        internal static MapPacks ReadLocal()
        {
            var gm = Singleton<GameManager>.Instance;
            if (gm == null) return MapPacks.Base;
            if (Patches.SilentTestPatch.Enabled && System.IO.File.Exists(
                System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "bfo_base_maps.flag")))
                return MapPacks.Base;
            var packs = MapPacks.Base;
            if (gm.IsDLCUnlocked(DownloadableContentID.JustDessertsPack)) packs |= MapPacks.Desserts;
            if (gm.IsDLCUnlocked(DownloadableContentID.StreetFoodPack)) packs |= MapPacks.Street;
            return packs;
        }

        // 当前原版按地图包授权。新增或未知包不能误算作基础地图。
        private static bool Allowed(LevelAsset asset, MapPacks common, out MapPacks required)
        {
            required = MapPacks.Base;
            if (asset == null || asset.complexity == LevelAsset.Complexity.Tutorial) return false;
            switch (asset.requiredDLC)
            {
                case DownloadableContentID.None: return true;
                case DownloadableContentID.JustDessertsPack: required = MapPacks.Desserts; break;
                case DownloadableContentID.StreetFoodPack: required = MapPacks.Street; break;
                default: return false;
            }
            return (common & required) == required;
        }

        // 在原版关闭菜单和导航之前检查。自选地图沿用原版忽略人数范围的规则。
        internal static bool HasSelection(OnlineSession session)
        {
            var lm = Singleton<LevelManager>.Instance;
            var sm = Singleton<SettingsManager>.Instance;
            int count = sm.numPlayers + sm.numBots;
            var common = session.CommonMaps();
            foreach (var asset in lm.levelAssets)
            {
                if (Allowed(asset, common, out _) && asset.supportedMatchTypes.Contains(sm.matchType) &&
                    (sm.UseCustomMaps || count >= asset.minPlayers && count <= asset.maxPlayers) &&
                    lm.IsLevelEnabledInMatchSettings(asset)) return true;
            }
            return false;
        }

        internal static void Filter(OnlineSession session, List<LevelAsset> list)
        {
            var common = session.CommonMaps();
            var required = MapPacks.Base;
            int before = list.Count;
            list.RemoveAll(asset =>
            {
                if (!Allowed(asset, common, out var pack)) return true;
                required |= pack;
                return false;
            });
            session.RequiredMaps = required;
            Plugin.Log.LogInfo($"[共同地图] 共同包={(byte)common} 原列表={before} 保留={list.Count} 本场需要={(byte)required}");
        }

        internal static bool AllowInsert(OnlineSession session, LevelAsset asset)
        {
            if (!Allowed(asset, session.CommonMaps(), out var pack)) return false;
            session.RequiredMaps = session.RequiredMaps.GetValueOrDefault() | pack;
            return true;
        }

        // 仅在隔离演练中临时切换预设，验证真实开赛入口拦截后导航仍可用。
        internal static void VerifySelection(OnlineSession session)
        {
            var sm = Singleton<SettingsManager>.Instance;
            var ui = Singleton<UIManager>.Instance;
            var menu = ui.GetMenu(UIMenuBase.MenuType.MatchSettings) as UIMenuMatchSettings;
            var previous = sm.CurrentMapsPreset;
            bool navigation = ui.eventSystem.sendNavigationEvents;
            try
            {
                foreach (var preset in new[] { MapsPreset.DLCTwoOnly, MapsPreset.DLCThreeOnly })
                {
                    sm.CurrentMapsPreset = preset;
                    if (HasSelection(session)) { Plugin.Log.LogError("[共同地图] 错误放行扩展地图"); return; }
                    menu.UIResponse_Fight();
                    if (ui.eventSystem.sendNavigationEvents != navigation ||
                        Patches.MatchLaunchGuardPatch.Busy(Singleton<GameManager>.Instance))
                    {
                        Plugin.Log.LogError("[共同地图] 空交集未保留设置界面");
                        return;
                    }
                }
                sm.CurrentMapsPreset = MapsPreset.OriginalOnly;
                if (!HasSelection(session)) { Plugin.Log.LogError("[共同地图] 基础图不可选"); return; }
                Plugin.Log.LogInfo("[共同地图] 两套扩展图均拦截，导航保持，基础图可开赛");
            }
            finally { sm.CurrentMapsPreset = previous; }
        }
    }
}
