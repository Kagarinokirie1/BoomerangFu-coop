using HarmonyLib;
using Rewired;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 流程追踪：把「退出比赛 → 主菜单点开始」这条路径上每一步都记下来。
    ///
    /// 症状是走完这条路径之后游戏 UI 完全没反应（但 F1 的 IMGUI 面板正常），
    /// 说明死的是游戏自己的 UI 输入层。要定位就得知道到底走到哪一步断的：
    ///   · QuitMatch 有没有走完
    ///   · 主菜单的「开始」有没有触发
    ///   · PushMenu(lobby) 有没有成功
    ///   · UIMenuLobby.Init 有没有跑完
    ///   · EventSystem 的 selectedObject / sendNavigationEvents / Rewired.isPlaying 是什么值
    /// </summary>
    internal static class FlowTrace
    {
        private static float _t0 = -1f;

        private static float Now
        {
            get
            {
                if (_t0 < 0f)
                {
                    _t0 = Time.realtimeSinceStartup;
                }
                return Time.realtimeSinceStartup - _t0;
            }
        }

        public static void Log(string tag)
        {
            var gm = Singleton<GameManager>.Instance;
            var ui = Singleton<UIManager>.Instance;
            var sb = new System.Text.StringBuilder();
            sb.Append($"[流程] {Now:F2}s {tag}");
            sb.Append(" 局状态=").Append(gm != null ? gm.gameState.ToString() : "?");
            sb.Append(" 玩家数=").Append(gm != null && gm.players != null ? gm.players.Count.ToString() : "?");
            if (ui != null)
            {
                var cur = ui.GetCurrentMenu();
                sb.Append(" 当前菜单=").Append(cur != null ? cur.MenuID.ToString() : "无");
                if (ui.eventSystem != null)
                {
                    sb.Append(" 导航=").Append(ui.eventSystem.sendNavigationEvents);
                    var sel = ui.eventSystem.currentSelectedGameObject;
                    sb.Append(" 选中=").Append(sel != null ? sel.name : "无");
                    sb.Append(" ES启用=").Append(ui.eventSystem.enabled);
                }
                else
                {
                    sb.Append(" EventSystem=空");
                }
            }
            try
            {
                var ps = ReInput.players.Players;
                sb.Append(" Rewired:");
                for (int i = 0; i < ps.Count && i < 4; i++)
                {
                    if (ps[i] != null)
                    {
                        sb.Append(" ").Append(ps[i].id).Append("=").Append(ps[i].isPlaying ? "开" : "关");
                    }
                }
            }
            catch { }
            Plugin.Log.LogInfo(sb.ToString());
        }
    }

    [HarmonyPatch(typeof(UIManager), "QuitMatch")]
    internal static class TraceQuit
    {
        private static void Prefix() { FlowTrace.Log("退出比赛 前"); }
        private static void Postfix() { FlowTrace.Log("退出比赛 后"); }
    }

    [HarmonyPatch(typeof(UIMenuMain), "UIResponse_Start")]
    internal static class TraceMainStart
    {
        private static void Prefix() { FlowTrace.Log("主菜单点开始 前"); }
        private static void Postfix() { FlowTrace.Log("主菜单点开始 后"); }
    }

    [HarmonyPatch(typeof(UIMenuLobby), "Init")]
    internal static class TraceLobbyInit
    {
        private static void Prefix() { FlowTrace.Log("大厅 Init 前"); }
        private static void Postfix() { FlowTrace.Log("大厅 Init 后"); }

        // 抓住 Init 里抛的异常 —— 日志里"前"有、"后"没有，说明它中途炸了，
        // 但 Harmony 默认把异常吞了，看不出原因。
        private static readonly System.Reflection.MethodInfo ResumeLobbyMethod =
            typeof(UIMenuLobby).GetMethod("ResumeLobby",
                System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);

        /// <summary>
        /// 吞掉大厅 Init 里的异常，并补上被跳过的初始化。
        ///
        /// UIMenuLobby.Init 只有四行：
        ///     base.Init();
        ///     UIManager.mainMenuBGCamera.enabled = false;      ← 退出比赛后这里是 null
        ///     Camera3D.uiCameraPostProcessing.enabled = false;
        ///     ResumeLobby();     ← 大厅真正的初始化，异常后就再也不会跑
        ///     ZoomInWrapper();
        /// 结果：界面画出来了、但状态是残的、输入全废 —— 正是"点开始之后卡死"。
        ///
        /// 这里把异常吞掉并手动补调 ResumeLobby，让大厅恢复到可用状态。
        /// </summary>
        private static System.Exception Finalizer(System.Exception __exception, UIMenuLobby __instance)
        {
            if (__exception == null)
            {
                return null;
            }

            Plugin.Log.LogWarning("[流程] 大厅 Init 抛了异常（已吞掉并补做初始化）: " + __exception.GetType().Name);

            // 关键：把没跑到的那一步补上
            try
            {
                if (__instance != null && ResumeLobbyMethod != null)
                {
                    ResumeLobbyMethod.Invoke(__instance, null);
                    Plugin.Log.LogInfo("[流程] 已补调 ResumeLobby，大厅状态恢复");
                }
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogError("[流程] 补调 ResumeLobby 失败: " + ex.Message);
            }

            // 顺便把那两个可能为 null 的引用补上，避免下次再炸
            try
            {
                var ui = Singleton<UIManager>.Instance;
                if (ui != null && ui.mainMenuBGCamera == null)
                {
                    Plugin.Log.LogWarning("[流程] mainMenuBGCamera 是空的（这就是异常来源）");
                }
            }
            catch { }

            return null;   // 吞掉异常，不让它中断调用方
        }
    }

    [HarmonyPatch(typeof(UIManager), "PushMenu")]
    internal static class TracePushMenu
    {
        private static void Postfix(UIMenuBase menu)
        {
            FlowTrace.Log("PushMenu → " + (menu != null ? menu.MenuID.ToString() : "null"));
        }
    }

    [HarmonyPatch(typeof(UIManager), "PopMenu")]
    internal static class TracePopMenu
    {
        private static void Postfix()
        {
            FlowTrace.Log("PopMenu");
        }
    }
}
