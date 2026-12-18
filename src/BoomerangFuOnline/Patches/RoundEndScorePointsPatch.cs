using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    [HarmonyPatch(typeof(UIMenuRoundEnd), "Init")]
    internal static class RoundEndScorePointsDiagPatch
    {
        /// <summary>上一回合结算时各自的累计自杀数（2.5.2）。</summary>
        private static readonly System.Collections.Generic.Dictionary<int, int> _lastRoundSuicides =
            new System.Collections.Generic.Dictionary<int, int>();

        private static void Postfix(UIMenuRoundEnd __instance)
        {
            if (__instance == null)
            {
                return;
            }
            try
            {
                var gm = Singleton<GameManager>.Instance;
                var sm = Singleton<SettingsManager>.Instance;
                // 组队的两行已经收到可靠终值，让原版 TallyRow 同时处理得分、自杀和误伤扣分。
                if (sm && sm.teamMatch) return;
                int playerCount = gm != null && gm.players != null ? gm.players.Count : -1;
                int goal = sm != null ? sm.matchScoreGoal : -1;
                var sb = new System.Text.StringBuilder();
                sb.Append("[结算诊断] 打开结算界面 玩家=").Append(playerCount)
                  .Append(" 目标=").Append(goal)
                  .Append(" 行数=").Append(__instance.uiScoreRows != null ? __instance.uiScoreRows.Length : -1);

                var fPoints = typeof(UIScoreRow).GetField(
                    "uiScorePoints",
                    System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.NonPublic
                    | System.Reflection.BindingFlags.Public);

                if (__instance.uiScoreRows != null)
                {
                    for (int i = 0; i < __instance.uiScoreRows.Length; i++)
                    {
                        var row = __instance.uiScoreRows[i];
                        if (row == null)
                        {
                            sb.Append(" | [").Append(i).Append("]空");
                            continue;
                        }
                        int rowId = row.RowID;
                        bool has = gm != null && gm.matchScores != null && gm.matchScores.ContainsKey(rowId);
                        int pts = has ? gm.matchScores[rowId].Points : -1;
                        int total = has ? gm.matchScores[rowId].Total : -1;
                        int pointCount = -1;
                        var list = fPoints != null ? fPoints.GetValue(row) as System.Collections.IList : null;
                        if (list != null)
                        {
                            pointCount = list.Count;
                        }
                        var pluginRole = Plugin.Instance;
                        Plugin.Log.LogInfo(
                            $"[结算诊断] 直点判定 role={(pluginRole != null && pluginRole.Session != null ? pluginRole.Session.Role.ToString() : "无会话")} " +
                            $"isClient={(pluginRole != null && pluginRole.Session != null && pluginRole.Session.Role == BoomerangFuOnline.Net.NetRole.Client)} 槽={rowId}");
                        bool isClient = pluginRole != null && pluginRole.Session != null
                                        && pluginRole.Session.Role == BoomerangFuOnline.Net.NetRole.Client;
                        if (isClient && has && gm != null && gm.matchScores[rowId] != null)
                        {
                            int want = gm.matchScores[rowId].Points;
                            int sucTotal = gm.matchScores[rowId].Suicides;
                            int sucBefore;
                            _lastRoundSuicides.TryGetValue(rowId, out sucBefore);
                            int sucThisRound = Mathf.Max(0, sucTotal - sucBefore);
                            _lastRoundSuicides[rowId] = sucTotal;
                            int winCells = Mathf.Clamp(want - sucTotal, 0, want);
                            int totalCells = winCells + sucThisRound;
                            bool alreadyDrawn = want > 0
                                                && row.rowScore != null
                                                && row.rowScore.Suicides == gm.matchScores[rowId].Suicides
                                                && row.rowScore.TeamKills == gm.matchScores[rowId].TeamKills
                                                && row.rowScore.Points == want
                                                && row.rowScore.Total == totalCells;
                            if (alreadyDrawn)
                            {
                                sb.Append(" | 已画过跳过");
                            }
                            else
                            try
                            {
                                row.rowScore.Points = want;
                                // 原版 Total 的语义是"还剩几个亮点"：每自杀一次 Total--
                                // （UIScoreRow.RemoveSuicide 里就是这样）。同步成 winCells，
                                // 原版所有 while 才会立即不成立，不会再补画一遍。
                                row.rowScore.Total = totalCells;
                                // 关键：把自杀/助攻击杀也钉成终值，原版 TallyRow 的
                                // RemoveSuicide / RemoveTeamKill 才会停下（它们是"累计值"驱动）。
                                row.rowScore.Suicides = gm.matchScores[rowId].Suicides;
                                row.rowScore.TeamKills = gm.matchScores[rowId].TeamKills;
                                var list2 = fPoints != null ? fPoints.GetValue(row) as System.Collections.IList : null;
                                int suc = sucThisRound;
                                int win = winCells;
                                Plugin.Log.LogInfo(
                                    $"[结算诊断] 槽 {rowId} 累计自杀 {sucBefore} → {sucTotal}，" +
                                    $"本回合骷髅 {suc} 个，亮点 {win} 个，点数 {gm.matchScores[rowId].Points}");
                                int lit = 0;
                                if (list2 != null)
                                {
                                    for (int k = 0; k < list2.Count; k++)
                                    {
                                        var point = list2[k] as UIScorePoint;
                                        if (point == null)
                                        {
                                            continue;
                                        }
                                        if (k < win)
                                        {
                                            point.SetActive(active: true, animate: false);
                                            point.ResetScaleAndIcon();
                                            lit++;
                                        }
                                        else if (k < win + suc)
                                        {
                                            // 自杀格：明确的骷髅图标
                                            point.SetActive(active: false, animate: false);
                                            try
                                            {
                                                if (point.image != null && point.skullSprite != null)
                                                {
                                                    point.image.sprite = point.skullSprite;
                                                }
                                            }
                                            catch { }
                                        }
                                        else
                                        {
                                            // 2.5.1：剩下的格子必须是"灰圆点"，不能停在初始的骷髅上。
                                            // CreateScorePoints 建出来的点默认就是骷髅图标，
                                            // 只有点亮时才被 ResetScaleAndIcon 换回圆点 ——
                                            // 之前我没管它们，于是客机那边"最后那一分"永远显示成骷髅。
                                            point.SetActive(active: false, animate: false);
                                            point.ResetScaleAndIcon();
                                        }
                                    }
                                }
                                if (lit > 0)
                                {
                                    sb.Append(" | 直点=").Append(lit);
                                }
                            }
                            catch (System.Exception exLit)
                            {
                                sb.Append(" | 直点失败:").Append(exLit.GetType().Name);
                            }
                        }

                        sb.Append(" | [").Append(i).Append("]rowID=").Append(rowId)
                          .Append(" 显示=").Append(row.gameObject.activeSelf ? "是" : "否")
                          .Append(" rowScore.Points=").Append(row.rowScore != null ? row.rowScore.Points : -1)
                          .Append(" game.Points=").Append(pts)
                          .Append(" game.Total=").Append(total)
                          .Append(" 点数=").Append(pointCount);
                    }
                }
                Plugin.Log.LogInfo(sb.ToString());
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[结算诊断] 读取失败：" + ex.Message);
            }
        }
    }
}
