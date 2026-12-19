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
                }
                else
                {
                    row.gameObject.SetActive(false);
                }
            }
            Plugin.Log.LogInfo("[结算] 客机已按槽号重排行序（P1 在最上），显示时再还原本轮起点");
        }
    }
}
