using BoomerangFuOnline.Net;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 整场结束同步（2.4.93）。
    ///
    /// 之前挂在 GameManager.EndMatch 上，实测没触发（主机已经 10 分、胜利界面也出来了，
    /// 但两边日志一行都没有）——那条路径被 EndMatch 前面的一堆胜利条件卡住了。
    ///
    /// 改挂在**菜单推送**上：只要主机弹出 MatchEnd 菜单（就是"某某获胜！"那一页），
    /// 就说明整场真的结束了，这时发信号一定不会漏。
    /// </summary>
    [HarmonyPatch(typeof(UIManager), "PushMenu")]
    internal static class MatchEndSignalPatch
    {
        private static bool _sent;

        public static void ResetFlag()
        {
            _sent = false;
        }

        // PushMenu 调用 Init 后，原版才完成统计、随机排序和优先标签前置。
        private static void Postfix(UIMenuBase __0)
        {
            if (__0 == null || __0.MenuID != UIMenuBase.MenuType.MatchEnd)
            {
                return;
            }
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
            {
                return;
            }
            if (plugin.Session.Role != NetRole.Host || _sent)
            {
                return;
            }
            _sent = true;

            try
            {
                int winner = 0;
                var gm = Singleton<GameManager>.Instance;
                if (gm != null && gm.matchWinners != null && gm.matchWinners.Count > 0)
                {
                    winner = gm.matchWinners[0];
                }
                Plugin.Log.LogInfo($"[整场结束] 主机弹出胜利界面，赢家槽={winner}");
                plugin.Session.SendMatchEnd(winner, Runtime.NetSyncBehaviour.HideWinnerMask(gm), Runtime.VictoryAwards.Capture(gm));
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[整场结束] 发送失败：" + ex.Message);
            }
        }
    }
}
