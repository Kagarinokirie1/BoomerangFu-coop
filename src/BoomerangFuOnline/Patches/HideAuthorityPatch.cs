using BoomerangFuOnline.Runtime;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    // 客机重放一次近战可能重复走扣次数代码。撤销本地扣减，剩余量与动画统一由快照推进。
    [HarmonyPatch(typeof(GameManager), "OnSeekAttempted")]
    internal static class HideAttemptPatch
    {
        private static bool Prefix(GameManager __instance)
        {
            if (!AuthorityUtil.IsClientSide) return true;
            var seeker = __instance.GetSeeker();
            if (seeker) seeker.seekAttemptsRemaining++;
            return false;
        }
    }

    [HarmonyPatch(typeof(GameManager), "HidersWin")]
    internal static class HideRevealPatch
    {
        private static bool Prefix(ref float ___seekTimer)
        {
            if (!AuthorityUtil.IsClientSide) return true;
            var snap = Plugin.Instance.Session.LatestSnapshot;
            if (snap?.HidePhase == 3) return true;
            // 本地计时提前走到终点时仍应留在搜索期，否则下一帧会跳过揭晓演出。
            if (snap?.HidePhase == 2) ___seekTimer = snap.PhaseSeconds;
            return false;
        }
    }

    [HarmonyPatch(typeof(GameManager), "AddHideAndSeekPoint")]
    internal static class HideScorePatch
    {
        private static bool Prefix() => !AuthorityUtil.IsClientSide;
    }

    [HarmonyPatch(typeof(GameManager), "EndRound")]
    internal static class HideEndPatch
    {
        private static bool Prefix() => NetSyncBehaviour.ApplyingRoundEnd || !AuthorityUtil.IsClientSide ||
            Singleton<SettingsManager>.Instance.matchType != SettingsManager.MatchType.HideAndSeek;
    }
}
