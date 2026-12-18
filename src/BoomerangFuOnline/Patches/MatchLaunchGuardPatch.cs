using System.Collections;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    // 插件和原版按钮都可能排入开局协程。必须在过渡动画之前互斥，
    // 否则两份 StartMatch(false) 会各自按大厅名单追加一组相同 ID 的角色。
    [HarmonyPatch(typeof(UIManager), "WaitForMatchStartThenClose")]
    internal static class MatchLaunchGuardPatch
    {
        private static int _pendingGeneration = -1;

        internal static void Reset() => _pendingGeneration = -1;

        internal static bool Busy(GameManager gm)
        {
            var s = Plugin.Instance?.Session;
            if (s == null || !s.Connected || gm == null) return false;
            return _pendingGeneration == s.Generation ||
                gm.players != null && gm.players.Count > 0 &&
                (gm.gameState == GameManager.GameState.Loading ||
                 gm.gameState == GameManager.GameState.TransitionIn ||
                 gm.gameState == GameManager.GameState.Playing);
        }

        private static void Postfix(bool rematch, ref IEnumerator __result)
        {
            if (!rematch && Plugin.Instance?.Session?.Connected == true)
                __result = Once(__result, Plugin.Instance.Session.Generation);
        }

        private static IEnumerator Once(IEnumerator original, int generation)
        {
            if (Plugin.Instance?.Session?.Generation != generation) yield break;
            if (Busy(Singleton<GameManager>.Instance))
            {
                Plugin.Log.LogInfo("[开局保护] 忽略重复的完整开局");
                yield break;
            }
            _pendingGeneration = generation;
            try { yield return original; }
            finally
            {
                if (_pendingGeneration == generation) _pendingGeneration = -1;
            }
        }
    }
}