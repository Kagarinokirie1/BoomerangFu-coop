using BoomerangFuOnline.Net;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 2.22.3：客机不许**本地判**金镖得分。
    ///
    /// 金色回旋镖模式是「拿着金镖攒时间，攒满 goldenGoalScore 就赢一回合」：
    ///   Player.Update（Player.cs:3319）每帧 → GameManager.UpdateGoldenDiscScore
    ///   → playerScore >= goldenGoalScore → AddGoldenDiscPoint(player)
    ///   → gameState = TransitionOut → EndGoldenDiscRound。
    ///
    /// 我们给代理/本机补上 HasGoldenDisc 之后（2.22.3，为了显示计时圈），
    /// 客机本地那个 goldenHoldTime 也会自己涨到满 —— 客机会**自己结束回合**，
    /// 和主机那一边的回合进度对不上。判定权只能在主机，这里直接拦掉。
    ///
    /// 只拦这一个方法：Player.Update 里写 goldenTimeUIClock.fillAmount 的那句（3320）
    /// 仍在跑，所以计时圈的填充照常动，只是不会再触发任何结算。
    /// </summary>
    [HarmonyPatch(typeof(GameManager), "UpdateGoldenDiscScore")]
    internal static class ClientNoLocalGoldenScorePatch
    {
        private static bool Prefix()
        {
            try
            {
                var plugin = Plugin.Instance;
                if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
                {
                    return true;
                }
                if (plugin.Session.Role != NetRole.Client)
                {
                    return true;
                }
                return false;
            }
            catch
            {
                return true;
            }
        }
    }
}