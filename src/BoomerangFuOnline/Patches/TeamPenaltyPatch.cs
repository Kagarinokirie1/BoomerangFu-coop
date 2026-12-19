using System.Collections;
using System.Collections.Generic;
using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace BoomerangFuOnline.Patches
{
    // 客机用 StartMatch(true) 跟随换图，会多走一次 InitMatchScores。
    // 只在原回合结算页还在、两队行有效时保留已显示的分数，避免每轮从零重播所有得分和误杀。
    [HarmonyPatch(typeof(UIMenuRoundEnd), "ResetScores")]
    internal static class TeamRoundRowsPatch
    {
        private static bool Prefix(UIMenuRoundEnd __instance)
        {
            var s = Plugin.Instance?.Session;
            if (s == null || !s.Connected || s.Role != NetRole.Client ||
                !Singleton<SettingsManager>.Instance.teamMatch ||
                Singleton<UIManager>.Instance.GetCurrentMenu() != __instance) return true;
            var rows = __instance.uiScoreRows;
            return rows == null || rows.Length < 2 || !rows[0] || !rows[1] ||
                rows[0].RowID != 1 || rows[1].RowID != 2;
        }
    }

    // 原版误杀扣分仍尝试操作旧版 Animator 和 Fill，而当前圆点直接由 UIScorePoint.image 着色。
    [HarmonyPatch(typeof(UIScoreRow), "RemoveTeamKill")]
    internal static class TeamPenaltyPatch
    {
        private static bool Prefix(UIScoreRow __instance, List<UIScorePoint> ___uiScorePoints,
            float ___incrementWaitTime, ref IEnumerator __result)
        {
            var s = Plugin.Instance?.Session;
            if (s == null || !s.Connected || !Singleton<SettingsManager>.Instance.teamMatch) return true;
            int index = __instance.rowScore.Total - 1;
            if (index < 0 || index >= ___uiScorePoints.Count) return true;
            var point = ___uiScorePoints[index];
            var animator = point.GetComponent<Animator>();
            var fill = point.transform.Find("Fill")?.GetComponent<Image>();
            if (animator && fill) return true;
            Plugin.Log.LogInfo($"[组队扣分] 队={__instance.RowID} 动画={(bool)animator} 填充={(bool)fill} 使用计分点");
            __result = Deduct(__instance, point, ___incrementWaitTime);
            return false;
        }

        private static IEnumerator Deduct(UIScoreRow row, UIScorePoint point, float delay)
        {
            row.rowScore.TeamKills++;
            yield return new WaitForSecondsRealtime(delay);
            row.rowScore.Total--;
            point.SetActive(false, true);
            Singleton<AudioManager>.Instance.PlayOneShot("event:/ui/remove_point");
        }
    }
}
