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

        internal static int Epoch { get; private set; }

        internal static void Reset()
        {
            Epoch++;
            _pendingGeneration = -1;
        }

        // QuitMatch 只停 GameManager 和 LevelManager 自己挂载的协程。
        // UIManager 或插件托管的父协程在下一次恢复时也必须停下，不能再 StartRound 或 PopAllMenus。
        internal static IEnumerator UntilQuit(IEnumerator original, int epoch, int generation)
        {
            while (epoch == Epoch && Plugin.Instance.Session.Generation == generation && original.MoveNext())
                yield return original.Current;
        }

        internal static bool Starting => _pendingGeneration == Plugin.Instance.Session.Generation;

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
            var session = Plugin.Instance?.Session;
            if (session?.Connected != true) return;
            __result = UntilQuit(__result, Epoch, session.Generation);
            if (!rematch) __result = Once(__result, session.Generation, Epoch);
        }

        private static IEnumerator Once(IEnumerator original, int generation, int epoch)
        {
            if (epoch != Epoch || Plugin.Instance?.Session?.Generation != generation) yield break;
            if (Busy(Singleton<GameManager>.Instance))
            {
                Plugin.Log.LogInfo("[开局保护] 忽略重复的完整开局");
                yield break;
            }
            _pendingGeneration = generation;
            try { yield return original; }
            finally
            {
                if (epoch == Epoch && _pendingGeneration == generation) _pendingGeneration = -1;
            }
        }
    }

    [HarmonyPatch(typeof(GameManager), "StartMatch")]
    internal static class CancelMatchStartPatch
    {
        private static void Postfix(ref IEnumerator __result)
        {
            var session = Plugin.Instance?.Session;
            if (session?.Connected == true)
                __result = MatchLaunchGuardPatch.UntilQuit(__result, MatchLaunchGuardPatch.Epoch, session.Generation);
        }
    }
}
