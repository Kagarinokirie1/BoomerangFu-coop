using System.Collections.Generic;
using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    // 主机在 EndRound 前记录仍显示在各行的旧分。客机换图常会重新创建行，
    // 因而不能用本机上一帧或本机重建出来的零分推算动画起点。
    [HarmonyPatch(typeof(UIScoreRow), "Show")]
    internal static class RoundEndScorePointsPatch
    {
        internal static OnlineSession.ScoreEntry[] ReadRows()
        {
            var menu = Singleton<UIManager>.Instance.GetMenu(UIMenuBase.MenuType.RoundEnd) as UIMenuRoundEnd;
            if (!menu || menu.uiScoreRows == null) return null;
            var result = new List<OnlineSession.ScoreEntry>();
            int count = Singleton<SettingsManager>.Instance.teamMatch ? 2 : Singleton<GameManager>.Instance.players.Count;
            for (int i = 0; i < count && i < menu.uiScoreRows.Length; i++)
            {
                var row = menu.uiScoreRows[i];
                if (!row || row.rowScore == null) continue;
                var old = row.rowScore;
                result.Add(new OnlineSession.ScoreEntry
                {
                    Id = (byte)row.RowID, Points = old.Points, Total = old.Total,
                    Suicides = old.Suicides, TeamKills = old.TeamKills
                });
            }
            return result.ToArray();
        }

        // ResetScores 会更换 MatchScore 实例。只在同一次结算、同一行对象上去重。
        private static readonly HashSet<MatchScore> Restored = new HashSet<MatchScore>();
        private static int _generation, _sequence;

        private static void Postfix(UIScoreRow __instance, List<UIScorePoint> ___uiScorePoints)
        {
            var s = Plugin.Instance?.Session;
            if (s == null || s.Role != NetRole.Client || !s.Connected || !s.WorldReady) return;
            var row = __instance.rowScore;
            var gm = Singleton<GameManager>.Instance;
            if (row == null || !gm.matchScores.TryGetValue(__instance.RowID, out var target)) return;
            if (_generation != s.Generation || _sequence != s.RoundEndSeq)
            {
                Restored.Clear();
                _generation = s.Generation;
                _sequence = s.RoundEndSeq;
            }
            int id = Singleton<SettingsManager>.Instance.teamMatch ? __instance.RowID : SlotMap.Unmirror(__instance.RowID);
            if (!s.BeforeTally.TryGetValue((byte)id, out var old)) return;
            if (!Restored.Add(row)) return;

            // Show 已清掉上一轮骷髅，TallyRow 尚未开始。只恢复旧点，增减和音效由原版处理。
            row.Points = Mathf.Clamp(old.Points, 0, target.Points);
            row.Suicides = Mathf.Clamp(old.Suicides, 0, target.Suicides);
            row.TeamKills = Mathf.Clamp(old.TeamKills, 0, target.TeamKills);
            row.Total = Mathf.Clamp(old.Total, 0, ___uiScorePoints.Count);
            for (int i = 0; i < ___uiScorePoints.Count; i++)
                ___uiScorePoints[i].SetActive(i < row.Total, false);
            if (SilentTestPatch.Enabled)
                Plugin.Log.LogInfo($"[结算起点] 轮={s.LoadedRound} 行={id} 显示={row.Total} 得分={target.Points-row.Points} 自杀={target.Suicides-row.Suicides} 误伤={target.TeamKills-row.TeamKills}");
        }
    }

    [HarmonyPatch(typeof(UIScorePoint), "SetActive")]
    internal static class ScoreAnimationCheck
    {
        private static bool Prepare() => SilentTestPatch.Enabled;
        private static void Postfix(bool active, bool animate)
        {
            if (animate) Plugin.Log.LogInfo($"[计分动画] 轮={Plugin.Instance.Session.LoadedRound} 变化={(active ? 1 : -1)}");
        }
    }
}
