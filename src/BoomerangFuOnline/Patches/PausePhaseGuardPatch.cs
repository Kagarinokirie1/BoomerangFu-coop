using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 回合过渡期（Loading / TransitionIn / TransitionOut）不弹暂停菜单。
    ///
    /// 实测卡死（2.4.21，主机日志）：
    ///   103.41s PushMenu → Pause        局状态=TransitionIn 导航=True
    ///   104.02s PushMenu → RoundTitles  局状态=TransitionIn 导航=False   ← 标题盖到暂停菜单之上
    ///   104.99s PushMenu → Pause        局状态=TransitionIn 导航=False   ← 从此所有按钮都不响应
    ///
    /// 原版靠 GameManager.Pause() 把状态设成 Paused，让回合开始协程在
    /// "while (gameState == Paused) yield return null;" 处停住，标题就不会顶上来。
    /// 联机必须拦掉那次真正的暂停（否则整个对局和快照都冻住），回合流程就照常跑，
    /// 于是菜单栈打架：暂停菜单被回合标题盖住，按钮按下去设的
    /// sendNavigationEvents=false 没人恢复 —— UI 全哑。
    ///
    /// 过渡期本来就不该暂停：那几百毫秒里玩家也没法操作。
    /// Playing 时按 ESC 照常弹菜单，只是不冻结对局（NoPausePatch 维持原样）。
    /// </summary>
    [HarmonyPatch(typeof(UIManager), "Pause")]
    internal static class PausePhaseGuardPatch
    {
        private static bool Prefix()
        {
            var gm = Singleton<GameManager>.Instance;
            if (gm == null)
            {
                return true;
            }
            var st = gm.gameState;
            if (st == GameManager.GameState.Loading ||
                st == GameManager.GameState.TransitionIn ||
                st == GameManager.GameState.TransitionOut)
            {
                Plugin.Log.LogInfo($"[暂停] 回合过渡中（{st}）不弹暂停菜单，避免和回合标题抢菜单栈");
                return false;
            }
            return true;
        }
    }
}
