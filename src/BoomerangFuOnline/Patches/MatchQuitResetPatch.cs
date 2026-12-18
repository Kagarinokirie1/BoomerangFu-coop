using BoomerangFuOnline.Net;
using HarmonyLib;
using Rewired;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 退出比赛后的状态复位。
    ///
    /// 复现步骤（实测）：进一局 → ESC → 退出比赛 → 回主菜单点开始 → 卡在大厅界面动不了。
    ///
    /// 原因是我们有一堆"一局内"的状态从来没在退出时清掉：
    ///   · Plugin._lastLaunchTime（6 秒开赛冷却）—— 卡在冷却里就不开局
    ///   · _lastHandledLevelPath（关卡去重）—— 同一个路径会被当成"已经处理过"
    /// 另外从代码驱动过菜单之后，输入焦点也要还给玩家，否则键盘完全没反应。
    /// </summary>
    [HarmonyPatch(typeof(UIManager), "QuitMatch")]
    internal static class MatchQuitResetPatch
    {
        private static void Prefix(UIManager __instance)
        {
            // 房主仍在房间内退出比赛时，QuitMatch 只弹普通菜单，需另外移除服装解锁层。
            if (Plugin.Instance?.Session?.Connected == true)
                Plugin.CloseMatchAwards(__instance);
        }

        private static void Postfix(UIManager __instance)
        {
            var plugin = Plugin.Instance;
            if (plugin != null)
            {
                plugin.ResetMatchState();
            }

            // 主机退出比赛时，必须通知客机也退。
            //
            // 不通知的后果（实测）：主机退出、重新开一把，客机还停在上一局的
            // gameState = Playing，于是它进到比赛设置后一看"自己已经在打了"，
            // 就跳过 LaunchMatch —— 卡在比赛设置界面，两边再也对不上。
            try
            {
                if (plugin != null && plugin.Session != null && plugin.Session.Connected
                    && plugin.Session.Role == NetRole.Host)
                {
                    plugin.Session.SendMatchQuit();
                    Plugin.Log.LogInfo("[退出比赛] 已通知客机一起退出");
                }
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[退出比赛] 通知客机失败：" + ex.Message);
            }

            // 关键：把 UI 导航恢复。
            //
            // UIMenuMatchSettings 在点"开始"的时候会把 sendNavigationEvents 设成 false
            // （UIMenuMatchSettings.cs:274），退出比赛时没有任何地方把它改回来。
            // 这个标志是全局的，一旦是 false，所有 UI 都失去导航 ——
            // 表现就是"界面能看到、但按什么都没反应"，正是你遇到的那个卡住。
            try
            {
                if (__instance != null && __instance.eventSystem != null)
                {
                    if (!__instance.eventSystem.sendNavigationEvents)
                    {
                        __instance.eventSystem.sendNavigationEvents = true;
                        Plugin.Log.LogInfo("[退出比赛] 已恢复 UI 导航（sendNavigationEvents=true）");
                    }
                }
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[退出比赛] 恢复导航失败：" + ex.Message);
            }

            // 再把输入焦点还给玩家
            try
            {
                if (__instance != null)
                {
                    __instance.AssignAllPlayersToEventSystem();
                }
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[退出比赛] 恢复输入焦点失败：" + ex.Message);
            }

            // 关键一步：强制把 1 号 Rewired 玩家设为"在玩"。
            //
            // UIEventSystemPlayerSwapper 只会把输入分给 isPlaying == true 的玩家，
            // 而 SwapEventSystemMasterPlayer 会把其余玩家全设成 false。
            // 退出比赛时如果没人被设为 true，整台机器就再也收不到 UI 输入 ——
            // 表现就是"界面能看到、按什么都没反应"。
            try
            {
                var players = ReInput.players.Players;
                bool anyPlaying = false;
                for (int i = 0; i < players.Count; i++)
                {
                    if (players[i] != null && players[i].isPlaying)
                    {
                        anyPlaying = true;
                        break;
                    }
                }
                if (!anyPlaying && players.Count > 0)
                {
                    for (int i = 0; i < players.Count; i++)
                    {
                        if (players[i] != null)
                        {
                            players[i].isPlaying = (i == 0);
                        }
                    }
                    Plugin.Log.LogInfo("[退出比赛] 没有任何 Rewired 玩家处于激活状态，已强制启用 1P");
                }
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[退出比赛] 恢复 Rewired 激活状态失败：" + ex.Message);
            }

            try
            {
                var lobbyMenu = __instance != null
                    ? __instance.GetMenu(UIMenuBase.MenuType.Lobby) as UIMenuLobby
                    : null;
                if (lobbyMenu != null && lobbyMenu.uiPlayers != null)
                {
                    int resetCount = 0;
                    for (int i = 0; i < lobbyMenu.uiPlayers.Length; i++)
                    {
                        var u = lobbyMenu.uiPlayers[i];
                        if (u == null)
                        {
                            continue;
                        }
                        if (u.readyState == UILobbyPlayer.ReadyState.Ready)
                        {
                            try
                            {
                                u.SetReadyState(UILobbyPlayer.ReadyState.Available, skipAnimation: true);
                                resetCount++;
                            }
                            catch { }
                        }
                    }
                    Plugin.Log.LogInfo($"[退出比赛] 大厅就绪状态已退回可选（{resetCount} 个槽，角色保留）");
                }
            }
            catch (System.Exception exL)
            {
                Plugin.Log.LogWarning("[退出比赛] 大厅槽位复位失败：" + exL.Message);
            }

            // 把上一局的玩家对象彻底清掉。
            //
            // 实测：退出比赛后大厅界面能显示，但"玩家列表"是空的、按 J 也没反应 ——
            // 因为上一局的 Player / 血条还挂在场景里，大厅重建时拿不到干净的槽位。
            try
            {
                var gm = Singleton<GameManager>.Instance;
                if (gm != null)
                {
                    int before = gm.players != null ? gm.players.Count : 0;
                    if (before > 0)
                    {
                        gm.CleanUpPlayers();
                        gm.CleanUpHealthBars();
                        Plugin.Log.LogInfo($"[退出比赛] 清掉了残留的 {before} 个角色和血条");
                    }
                }
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[退出比赛] 清理残留角色失败：" + ex.Message);
            }

            Plugin.Log.LogInfo("[退出比赛] 已复位，主菜单可以重新开局");

            // 【只读诊断】2.4.68：退出后的槽位快照（历史上这里曾把角色清掉，见 2.4.66 的 3.25）
            SlotDiag.DumpLobby("退出比赛复位后");
            SlotDiag.DumpPlayers("退出比赛复位后");
        }
    }
}
