using HarmonyLib;
namespace BoomerangFuOnline.Patches
{
    // 仅在三人演练开关存在时由 ScenarioCheck 覆盖本地控制器采样。
    [HarmonyPatch(typeof(RewiredController), "Update")]
    internal static class ScenarioInputPatch
    {
        private static void Postfix(PlayerInput ___playerInput) => Runtime.ScenarioCheck.Inject(___playerInput);
    }

    // 记录实际播放水花或云雾的次数，区分动画启动和真正落入危险区域。
    [HarmonyPatch(typeof(Actor), "FallInHazard")]
    internal static class ScenarioHazardPatch
    {
        private static bool Prepare() => Runtime.ScenarioCheck.TestVoyage;
        private static void Postfix(Actor __instance)
        {
            var s = Plugin.Instance?.Session;
            if (s == null || !s.WorldReady || !(__instance is Player p)) return;
            int id = s.Role == Net.NetRole.Host ? p.playerID : Net.SlotMap.Unmirror(p.playerID);
            string type = Singleton<LevelManager>.Instance.IsPositionOffCliff(p.transform.position) ? "悬崖" : "水面";
            Plugin.Log.LogInfo($"[掉落表现] 回合={s.LoadedRound} 槽={id} 地形={type}");
        }
    }

    // 仅在复活演练进程内临时启用三条命，不写入玩家配置。
    [HarmonyPatch(typeof(SettingsManager), "get_PlayersHaveLives")]
    internal static class ScenarioLivesPatch
    {
        private static bool Prepare() => Runtime.ScenarioCheck.TestLives;
        private static void Postfix(ref bool __result) => __result = true;
    }

    [HarmonyPatch(typeof(Player), "Init")]
    internal static class ScenarioStartingLivesPatch
    {
        private static bool Prepare() => Runtime.ScenarioCheck.TestLives;
        private static void Postfix(Player __instance, bool respawn)
        {
            if (!respawn) __instance.numLivesLeft = 3;
        }
    }
}
