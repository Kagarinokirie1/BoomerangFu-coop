using BoomerangFuOnline.Net;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 大厅名牌：远端那个槽别再显示成 "CPU"。
    ///
    /// 槽位必须是 PlayerType.Bot —— 进局时 CreatePlayer 才会走 PlayerAI 分支，
    /// 之后被 RemoteInputSource 接管。但 Bot 这个类型会让 UIPlayerIcon.SetPlayer
    /// 把名牌写成 ui_bot 的翻译（就是屏幕上那个 CPU），看着像加了电脑。
    ///
    /// 名字来源：客机握手包里带过来的机器名（OnlineSession.RemoteName）。
    /// 客机自己这边拿不到主机名字，退回 "主机"。
    /// </summary>
    [HarmonyPatch(typeof(UIPlayerIcon), "SetPlayer")]
    internal static class LobbyNamePatch
    {
        private static void Postfix(UIPlayerIcon __instance, int playerID)
        {
            // 临时停用：它 hook 的 UIPlayerIcon.SetPlayer 正是大厅初始化时
            // 逐个槽位调用的方法，这里一旦抛异常会让大厅初始化中断，
            // 表现就是"界面画出来了、但状态是残的、输入全失效"。
            // 先关掉验证是不是它。
            if (true)
            {
                return;
            }

            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
            {
                return;
            }
            if (__instance == null || __instance.text == null)
            {
                return;
            }
            var session = plugin.Session;
            if (playerID != session.RemotePlayerId)
            {
                return;
            }

            string name = session.Role == NetRole.Client ? "主机" : session.RemoteName;
            if (string.IsNullOrEmpty(name))
            {
                name = "玩家" + (playerID + 1);
            }
            if (name.Length > 10)
            {
                name = name.Substring(0, 10);
            }
            __instance.text.text = name;
            Plugin.Log.LogInfo($"[大厅] 槽 {playerID} 名牌 \"{name}\"（原先是 CPU）");
        }
    }
}
