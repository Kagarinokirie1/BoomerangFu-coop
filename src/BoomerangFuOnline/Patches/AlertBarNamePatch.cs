using BoomerangFuOnline.Net;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 对局中玩家头顶那个名牌：远端槽别再显示成 "CPU"，统一显示 P1 / P2 / P3 / P4。
    ///
    /// AlertBar.ShowAlert 里判断得很直白（AlertBar.cs:175-184）：
    ///     if (player.GetComponent<PlayerAI>() != null) text.text = "CPU";
    ///     else                                          text.text = "P" + (playerID + 1);
    /// 而远端代理身上必须挂着 PlayerAI（CreatePlayer 走 AI 分支才能生成出来，
    /// 之后由 RemoteInputSource 接管并把它 disable）。只是 disable 的话组件还在，
    /// GetComponent 依然非空 —— 于是永远显示 CPU。
    ///
    /// 这里不去拆组件（拆了掉线恢复逻辑会乱），只在显示那一刻把文本改成槽号。
    /// </summary>
    [HarmonyPatch(typeof(AlertBar), "ShowAlert")]
    internal static class AlertBarNamePatch
    {
        /// <summary>
        /// 原版给 Bot 调的是 duration = 0（常驻不隐藏）。
        /// 联机时希望它只显示 2 秒就收 —— 直接改参数，而不是再补调一次
        /// （补调会导致"显示两次"：先常驻、再被 2 秒那次顶掉）。
        /// </summary>
        /// <summary>为 true 时放行一次（我们主动调用时置位，调完立刻清）。</summary>
        internal static bool AllowOnce;

        /// <summary>我们主动给某个玩家显示编号（绕过上面那道拦截）。</summary>
        internal static void ShowFor(AlertBar bar, float seconds)
        {
            if (bar == null)
            {
                return;
            }
            DialogAllow();
            try
            {
                bar.ShowAlert(AlertBar.AlertType.PlayerID, seconds, 0f);
            }
            finally
            {
                AllowOnce = false;
            }
        }

        private static void DialogAllow()
        {
            AllowOnce = true;
        }

        private static bool Prefix(ref AlertBar.AlertType alertType, ref float duration, AlertBar __instance)
        {
            if (alertType != AlertBar.AlertType.PlayerID)
            {
                return true;
            }
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
            {
                return true;
            }
            // 联机时编号名牌**完全由我们控制**（NetSyncBehaviour.TickNameTags）：
            // 原版这条调用一律拦掉。
            //
            // 这样才可能做到"每次开局、所有人、各显示一次"。之前是"原版给 Bot 显示"
            // + "我们给真人补一次"，两边时机不同（SpawnPlayer 里 vs 进 Playing 第一帧），
            // 加上 SpawnPlayer 偶尔被跑两遍，就变成闪两次甚至有的不显示。
            if (!AllowOnce)
            {
                return false;
            }
            duration = 2f;
            return true;
        }

        private static void Postfix(AlertBar __instance, AlertBar.AlertType alertType)
        {
            if (alertType != AlertBar.AlertType.PlayerID || __instance == null)
            {
                return;
            }
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
            {
                return;   // 单机照旧
            }
            var p = __instance.player;
            if (p == null || __instance.text == null)
            {
                return;
            }
            string want = Runtime.PlayerLabels.Label(p.playerID);
            if (__instance.text.text != want)
            {
                __instance.text.text = want;
                Plugin.Log.LogInfo($"[名牌] 玩家槽 {p.playerID} 头顶显示 {want}（原先是 CPU）");
            }
        }
    }
}
