using System.Collections.Generic;
using System.Reflection;
using BoomerangFuOnline.Net;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 关卡同步：主机生成完播放列表就把顺序发下去，客机照着用同一份，
    /// 免得两边随机到不同的图（那会各打各的）。
    /// </summary>
    [HarmonyPatch(typeof(LevelManager), "BuildMatchPlaylist")]
    internal static class LevelSyncPatch
    {
        private static readonly FieldInfo PlaylistField =
            typeof(LevelManager).GetField("matchPlaylist", BindingFlags.NonPublic | BindingFlags.Instance);

        private static bool Prefix(LevelManager __instance)
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null)
            {
                return true;
            }
            if (plugin.Session.Role != NetRole.Client)
            {
                return true;
            }
            var names = plugin.Session.PendingLevelList;
            if (names == null || names.Length == 0)
            {
                Plugin.Log.LogWarning("客机还没收到关卡顺序，先用自己随机的（可能会不同步）");
                return true;
            }

            var list = new List<LevelAsset>();
            for (int i = 0; i < names.Length; i++)
            {
                var asset = __instance.levelAssets.Find(a => a != null && a.path == names[i]);
                if (asset != null)
                {
                    list.Add(asset);
                }
            }
            if (list.Count == 0)
            {
                Plugin.Log.LogWarning("主机的关卡在本地找不到，先用自己随机的");
                return true;
            }

            PlaylistField.SetValue(__instance, list);
            __instance.matchIndex = 0;
            // 跳过了原方法，原方法末尾这些初始化也得补上，
            // 否则后面初始化关卡时会因为道具池为空而中断（安全区边界就画不出来）
            try
            {
                __instance.BuildPossiblePowerups();
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("补做 BuildPossiblePowerups 失败：" + ex.Message);
            }
            Plugin.Log.LogInfo($"客机采用主机关卡顺序：{list.Count} 张，首张 {list[0].path}");
            return false;
        }

        [HarmonyPriority(Priority.Last)]
        private static void Postfix(LevelManager __instance)
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || plugin.Session.Role != NetRole.Host)
            {
                return;
            }
            var list = PlaylistField.GetValue(__instance) as List<LevelAsset>;
            if (list == null) return;
            if (list.Count > 0) Runtime.ScenarioCheck.ChooseMap(__instance, list);
            // 设置确认后若有人补入，按最新名单重新筛选。原版 LoadNewLevel 会退出空列表。
            Runtime.SharedMaps.Filter(plugin.Session, list);
            if (list.Count == 0)
            {
                plugin.Panel.WarnMaps();
                return;
            }
            var names = new string[list.Count];
            for (int i = 0; i < list.Count; i++)
            {
                names[i] = list[i] != null ? list[i].path : string.Empty;
            }
            plugin.Session.BroadcastLevelList(names);
            Plugin.Log.LogInfo($"主机关卡顺序已下发：{names.Length} 张，首张 {(names.Length > 0 ? names[0] : "-")}");
        }
    }
}
