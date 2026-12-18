using System.Collections.Generic;
using BoomerangFuOnline.Net;
using HarmonyLib;
using Phase = BoomerangFuOnline.Net.OnlineSession.FloorPhase;

namespace BoomerangFuOnline.Patches
{
    [HarmonyPatch(typeof(Level), "Init")]
    internal static class FallingFloorListPatch
    {
        private static readonly Dictionary<string, FallingFloor> Floors = new Dictionary<string, FallingFloor>();
        internal static readonly Dictionary<FallingFloor, Phase> Targets = new Dictionary<FallingFloor, Phase>();
        private static Level _level;

        private static void Postfix(Level __instance)
        {
            Floors.Clear();
            Targets.Clear();
            _level = null;
            var session = Plugin.Instance?.Session;
            if (session == null || !session.Connected || session.Role != NetRole.Client || __instance == null) return;
            _level = __instance;
            __instance.fallingFloorPlaylist?.Clear();
            if (__instance.allFallingFloors == null) return;
            foreach (var tile in __instance.allFallingFloors)
                if (tile != null) Floors[WorldKey.Path(tile.transform)] = tile;
        }

        internal static void Apply(OnlineSession session)
        {
            if (session.Role != NetRole.Client || _level == null ||
                _level != Singleton<LevelManager>.Instance?.level) return;
            while (session.NextFloor(out var key, out var phase))
            {
                if (!Floors.TryGetValue(key, out var tile) || tile == null)
                {
                    Plugin.Log.LogWarning($"[塌陷同步] 回合={session.LoadedRound} 缺少对象 {key}");
                    continue;
                }
                if ((Phase)tile.fallState >= phase) continue;
                if (tile.fallState == FallingFloor.FallState.Idle) tile.StartFalling();
                if (phase > Phase.Warning) Targets[tile] = phase;
            }
        }
    }

    [HarmonyPatch(typeof(FallingFloor), "StartFalling")]
    internal static class FallingFloorReportPatch
    {
        internal static void Postfix(FallingFloor __instance)
        {
            var s = Plugin.Instance?.Session;
            if (s?.Role == NetRole.Host && s.WorldReady)
                s.SendFloorFall(WorldKey.Path(__instance.transform), (Phase)__instance.fallState);
        }
    }

    // 落后时只推进计时，由原版 Update 依次处理图层、寻路、道具、音效及隐藏。
    [HarmonyPatch(typeof(FallingFloor), "Update")]
    internal static class FallingFloorPhasePatch
    {
        private static void Prefix(FallingFloor __instance, out Phase __state,
            ref float ___warningTimer, ref float ___fallTimer)
        {
            __state = (Phase)__instance.fallState;
            if (__state == Phase.Idle || !FallingFloorListPatch.Targets.TryGetValue(__instance, out var target)) return;
            if (__state == Phase.Warning && target >= Phase.Falling) ___warningTimer = 2f;
            if (__state == Phase.Falling && target >= Phase.Fallen) ___fallTimer = 0.75f;
        }

        private static void Postfix(FallingFloor __instance, Phase __state)
        {
            var current = (Phase)__instance.fallState;
            if (current == __state) return;
            if (FallingFloorListPatch.Targets.TryGetValue(__instance, out var target) && current >= target)
                FallingFloorListPatch.Targets.Remove(__instance);
            FallingFloorReportPatch.Postfix(__instance);
        }
    }
}