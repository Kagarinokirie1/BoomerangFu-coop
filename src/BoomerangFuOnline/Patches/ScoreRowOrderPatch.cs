using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 结算界面的行序：客机也按"主机视角的槽号"排，让 P1 永远在第一行。
    ///
    /// 原版 ResetScores 是按 GameManager.players 的顺序建行的，
    /// 而这个列表每边都是「自己排在第一个」——于是：
    ///     主机：第一行 P1（自己）、第二行 P2（对手）
    ///     客机：第一行 P2（自己）、第二行 P1（对手）
    /// 同一个人的行位两边不同，对比分数时看着就像"两边数不一样"。
    ///
    /// 这里在客机上按槽号重排一次（名字和分数本来就按 playerID 取，所以只动顺序）。
    /// </summary>
    [HarmonyPatch(typeof(UIMenuRoundEnd), "ResetScores")]
    internal static class ScoreRowOrderPatch
    {
        /// <summary>ResetScores 之前抓下来的"各玩家已显示分数"。</summary>
        private static System.Collections.Generic.Dictionary<int, int> _savedTotals;

        /// <summary>
        /// 必须在 Prefix 里抓：原生 ResetScores 内部会对每一行 Cleanup()，
        /// 而 Cleanup 第一行就是 rowScore = new MatchScore() —— 等到 Postfix 再读，
        /// 拿到的已经是清零后的 0（上一版就是这么白改的）。
        /// </summary>
        private static void Prefix(UIMenuRoundEnd __instance)
        {
            _savedTotals = null;
            if (__instance == null || __instance.uiScoreRows == null)
            {
                return;
            }
            var saved = new System.Collections.Generic.Dictionary<int, int>();
            for (int i = 0; i < __instance.uiScoreRows.Length; i++)
            {
                var row = __instance.uiScoreRows[i];
                if (row != null && row.rowScore != null)
                {
                    int id = row.RowID;
                    int total = row.rowScore.Total;
                    if (!saved.ContainsKey(id) || saved[id] < total)
                    {
                        saved[id] = total;
                    }
                }
            }
            _savedTotals = saved;
        }

        private static void Postfix(UIMenuRoundEnd __instance)
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null)
            {
                return;
            }
            // 不判 Connected：连接状态在结算那一帧可能还没刷新，
            // 一旦早退，行序就退回"本地自己在上"，和标签一起错（看起来就是主客机互换）。
            if (plugin.Session.Role != NetRole.Client)
            {
                return;   // 主机本来就是 P1 在上
            }

            var gm = Singleton<GameManager>.Instance;
            var sm = Singleton<SettingsManager>.Instance;
            if (gm == null || sm == null || gm.players == null || __instance == null || __instance.uiScoreRows == null)
            {
                return;
            }
            if (sm.teamMatch)
            {
                return;   // 组队模式两行代表队伍，别动
            }

            var ordered = new System.Collections.Generic.List<Player>(gm.players);
            ordered.Sort((a, b) =>
            {
                if (a == null || b == null)
                {
                    return 0;
                }
                return Runtime.PlayerLabels.SlotOf(a.playerID).CompareTo(Runtime.PlayerLabels.SlotOf(b.playerID));
            });

            // ── 先记住每行"已经显示到第几分"，重排之后再放回去 ──
            //
            // UIScoreRow.Cleanup() 第一行就是 rowScore = new MatchScore()，
            // 所以每次重排都会把"已显示分数"清零；而结算界面打开时 TallyRow()
            // 是从 rowScore 一路加到 matchScores 的 —— 清零就等于把整条动画重播一遍，
            // 表现就是"结算界面打开时点数从 0 一口气加到当前总分"。
            // 主机端不重排（Role != Client 直接 return），所以那边看着是接着上次的值。
            var remembered = _savedTotals ?? new System.Collections.Generic.Dictionary<int, int>();

            for (int i = 0; i < __instance.uiScoreRows.Length; i++)
            {
                var row = __instance.uiScoreRows[i];
                if (row == null)
                {
                    continue;
                }
                if (i < ordered.Count && ordered[i] != null)
                {
                    var p = ordered[i];
                    row.gameObject.SetActive(true);
                    row.Cleanup();
                    row.SetupCharacter(p.playerID, p.playerType, p.character);
                    row.CreateScorePoints(sm.matchScoreGoal, __instance.uiScorePointPrefab);

                    int lit = 0;
                    if (gm.matchScores != null
                        && gm.matchScores.TryGetValue(row.RowID, out var realScore)
                        && realScore != null)
                    {
                        lit = realScore.Points;
                    }
                    else if (remembered.TryGetValue(row.RowID, out int rememberedLit))
                    {
                        lit = rememberedLit;
                    }

                    if (lit > 0)
                    {

                        row.rowScore.Points = lit;
                        row.rowScore.Total = lit;
                        try
                        {
                            var fPoints = typeof(UIScoreRow).GetField(
                                "uiScorePoints",
                                System.Reflection.BindingFlags.Instance
                                | System.Reflection.BindingFlags.NonPublic
                                | System.Reflection.BindingFlags.Public);
                            var list = fPoints != null ? fPoints.GetValue(row) as System.Collections.IList : null;
                            if (list != null)
                            {
                                for (int k = 0; k < list.Count && k < lit; k++)
                                {
                                    var point = list[k] as UIScorePoint;
                                    if (point != null)
                                    {
                                        point.SetActive(active: true, animate: false);
                                        point.ResetScaleAndIcon();
                                    }
                                }
                            }
                        }
                        catch (System.Exception exPt)
                        {
                            Plugin.Log.LogWarning("[结算] 恢复圆点失败：" + exPt.Message);
                        }
                    }
                }
                else
                {
                    row.gameObject.SetActive(false);
                }
            }
            Plugin.Log.LogInfo("[结算] 客机已按槽号重排行序（P1 在最上），并保留各行已显示的分数");
        }
    }
}
