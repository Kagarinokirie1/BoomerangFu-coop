using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// UIMenuLobby.Resume() 的兜底。
    ///
    /// 原版 Resume 只有三行：
    ///     base.Resume();
    ///     ResumeLobby();
    ///     uiPlayersScaleTweener.PlayBackwards();   ← 第一次进大厅时这个 tweener 还是 null
    ///     uiPlayersYPosTweener.PlayBackwards();
    /// 从主菜单第一次进大厅（或退出比赛后重新进）时两个 tweener 都是 null，
    /// 前一行就抛 NullReferenceException，后面把"玩家槽那一层挪回来"的那一步永远不会执行 ——
    /// 那 6 个"加入"圆圈就停在 Suspend() 挪出去的位置（屏幕上方 300 / 缩到 0.8），
    /// 单人进来自然选不了人。
    ///
    /// 这里用 Finalizer：异常照旧吞掉（它只是动画补间，缺了不影响功能），
    /// 然后无条件把玩家槽那一层摆回原位。
    /// </summary>
    [HarmonyPatch(typeof(UIMenuLobby), "Resume")]
    internal static class LobbyResumeFixPatch
    {
        private static System.Exception Finalizer(UIMenuLobby __instance, System.Exception __exception)
        {
            if (__exception != null)
            {
                Plugin.Log.LogWarning(
                    "[大厅守护] Resume() 抛异常已吞掉（补间对象还是 null）：" + __exception.Message);
            }
            try
            {
                LobbyInitGuardPatch.RestoreUiPlayersCanvas(__instance);
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[大厅守护] Resume() 后归位失败：" + ex.Message);
            }
            return null;
        }
    }
}
