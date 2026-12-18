using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 联机时 ESC 只弹暂停菜单，不冻结对局。
    ///
    /// UIManager.Pause() 做三件事：
    ///     GameManager.Pause()        ← timeScale=0 + gameState=Paused（联机时是灾难）
    ///     CameraFX.Blur()
    ///     PushMenu(UIMenuPause)      ← 「继续游戏 / 退出战斗」菜单
    ///
    /// 这里拦掉第一件，但还要处理第二件带来的副作用：
    /// PushMenu 是无条件压栈的，连按 ESC 会压出好几层暂停菜单，
    /// 点「继续游戏」只弹出一层，剩下的还压着，timeScale / gameState 被反复改，
    /// 表现就是两边一起卡死。所以已经在暂停菜单里就不再压栈。
    /// </summary>
    [HarmonyPatch(typeof(UIManager), "Pause")]
    internal static class NoPausePatch
    {
        private static bool Prefix(UIManager __instance)
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
            {
                return true; // 单机照旧
            }

            // 已经在暂停菜单里 → 不重复弹
            var current = __instance != null ? __instance.GetCurrentMenu() : null;
            if (current != null && current.MenuID == UIMenuBase.MenuType.Pause)
            {
                return false;
            }

            // 只弹菜单，不调 GameManager.Pause()。
            // 音乐过滤/音效需要 FMOD 程序集（EventInstance），这里不引，跳过即可。
            try
            {
                Singleton<CameraFX>.Instance.Blur();
            }
            catch { }

            var pauseMenu = __instance.GetMenu(UIMenuBase.MenuType.Pause) as UIMenuPause;
            if (pauseMenu != null)
            {
                __instance.PushMenu(pauseMenu);
            }

            Plugin.Log.LogInfo("[暂停] 联机中：只弹菜单，对局继续运行");
            return false;   // 跳过原方法（它内部会 GameManager.Pause）
        }
    }

    /// <summary>
    /// 恢复时确保时间真的在跑。
    ///
    /// 因为 GameManager.Pause() 被拦下了，gameState 一直是 Playing，
    /// 但万一之前有残留的 timeScale=0（比如单机时按过、或者菜单层数乱了），
    /// 这里兜一次底，否则整个游戏静止、看起来就是"卡住"。
    /// </summary>
    [HarmonyPatch(typeof(UIManager), "Unpause")]
    internal static class UnpauseFixPatch
    {
        private static void Postfix()
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
            {
                return;
            }
            if (Time.timeScale < 0.99f)
            {
                Time.timeScale = 1f;
                Plugin.Log.LogWarning("[暂停] 恢复时发现 timeScale 异常，已修正为 1");
            }

            // 关键：点「继续游戏」后不能退回菜单。
            //
            // UIResponse_Continue 会 PopMenu()，而我们是"主菜单直跳比赛设置"、
            // 菜单栈本来就浅，弹出暂停菜单后栈里没有"游戏内"这一层，
            // gameState 就掉成 Menu —— 表现就是两台机器都忽然动不了（其实是对局结束了）。
            var gm = Singleton<GameManager>.Instance;
            if (gm != null && gm.gameState != GameManager.GameState.Playing)
            {
                var prev = gm.gameState;
                gm.gameState = GameManager.GameState.Playing;
                Plugin.Log.LogWarning($"[暂停] 恢复后局状态是 {prev}，已强制回到 Playing");
            }
        }
    }
}
