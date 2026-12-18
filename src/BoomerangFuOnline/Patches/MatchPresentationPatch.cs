using BoomerangFuOnline.Runtime;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    // 原版在创建或复用角色之后才清分。此时同步摘掉旧冠，普通小回合不清分。
    [HarmonyPatch(typeof(GameManager), "InitMatchScores")]
    internal static class MatchPresentationPatch
    {
        private static void Postfix(GameManager __instance)
        {
            var s = Plugin.Instance?.Session;
            if (s == null || !s.Connected) return;
            // 直接重开复用玩家，不再经过发送阵容的完整开局分支。
            MatchEndSignalPatch.ResetFlag();
            CrownSync.Apply(__instance, 0, false);
            DecoySync.Clear(__instance);
            if (s.WorldReady) s.EndPresentation();
            Plugin.Log.LogInfo("[整场重置] 已清理上场王冠和分身");
        }
    }
}
