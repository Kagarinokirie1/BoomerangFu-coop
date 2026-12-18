using BoomerangFuOnline.Net;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 回合结算界面的行标：远端那个槽别显示成 "CPU"，统一显示成 P1 / P2 / P3 / P4。
    ///
    /// 槽位必须是 PlayerType.Bot —— CreatePlayer 才会走 PlayerAI 分支，
    /// 之后由 RemoteInputSource 接管。但 Bot 会让 UIPlayerIcon.SetPlayer
    /// 把名牌写成 ui_bot 的翻译，也就是屏幕上那个 CPU。
    ///
    /// 联机时这些槽就是"玩家位"，所以按槽号显示：playerID + 1。
    /// 以后加 P3/P4 不用改这里，槽号自己会长。
    /// </summary>
    [HarmonyPatch(typeof(UIScoreRow), "SetupCharacter")]
    internal static class ScoreRowNamePatch
    {
        private static void Postfix(UIScoreRow __instance, int playerID)
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null)
            {
                return;
            }
            // 不判 Connected（见 PlayerLabels.SlotOf 的注释）
            if (__instance == null || __instance.playerIcon == null)
            {
                return;
            }
            var icon = __instance.playerIcon;
            if (icon.text == null)
            {
                return;
            }
            string want = Runtime.PlayerLabels.Label(playerID);
            if (icon.text.text != want)
            {
                Plugin.Log.LogInfo($"[结算] 行标槽 {playerID} → {want}");
                icon.text.text = want;
            }
        }
    }
}
