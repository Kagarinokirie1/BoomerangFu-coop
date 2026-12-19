using HarmonyLib;
namespace BoomerangFuOnline.Patches
{
    // 同一帧若已在 PlayerInput 读取前采集，跳过稍后由 Unity 触发的重复调用。
    [HarmonyPatch(typeof(RewiredController), "Update")]
    internal static class ScenarioInputPatch
    {
        private static readonly System.Collections.Generic.HashSet<RewiredController> _sampled = new System.Collections.Generic.HashSet<RewiredController>();
        private static int _frame = -1;

        internal static bool Sampled(RewiredController controller) =>
            _frame == UnityEngine.Time.frameCount && _sampled.Contains(controller);

        private static bool Prefix(RewiredController __instance, out bool __state)
        {
            __state = !Sampled(__instance);
            return __state;
        }

        private static void Postfix(RewiredController __instance, PlayerInput ___playerInput, bool __state)
        {
            if (!__state) return;
            var s = Plugin.Instance?.Session;
            if (s != null && s.Connected && s.Role == Net.NetRole.Client &&
                ___playerInput && ___playerInput.player && s.IsLocal(___playerInput.player.playerID))
            {
                if (_frame != UnityEngine.Time.frameCount) _sampled.Clear();
                _sampled.Add(__instance);
                _frame = UnityEngine.Time.frameCount;
            }
            Runtime.ScenarioCheck.Inject(___playerInput);
        }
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
