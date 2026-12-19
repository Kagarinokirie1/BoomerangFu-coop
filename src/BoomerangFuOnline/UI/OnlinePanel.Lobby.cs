using System;
using BoomerangFuOnline.Net;
using BoomerangFuOnline.Runtime;
using UnityEngine;

namespace BoomerangFuOnline.UI
{
    public sealed partial class OnlinePanel
    {
        private void DrawLobbyButtons()
        {
            GUILayout.Space(6);
            GUILayout.Label("—— 联机大厅（鼠标操作）——");

            // 这一块就是"一个大厅"：两边显示同一份名单。
            // 主机从 LobbySelf 拿到客机的角色，客机从 LobbyState 拿到主机的角色。
            bool isHost = Session != null && Session.Role == NetRole.Host;

            // 房主按原版设置显示选队入口，客机跟随房主广播的模式。
            bool teamMode = false;
            try
            {
                if (Session != null && Session.Role == NetRole.Host)
                {
                    var smT = Singleton<SettingsManager>.Instance;
                    teamMode = smT != null && smT.teamMatch;
                }
                else if (Session != null && Session.Role == NetRole.Client)
                {
                    teamMode = Session.MatchMode == QuickMatch.ModeTeamUp;
                }
            }
            catch
            {
                teamMode = false;
            }
            if (teamMode)
            {
                var uiTm = Singleton<UIManager>.Instance;
                var gmTm = Singleton<GameManager>.Instance;
                var curTm = uiTm != null ? uiTm.GetCurrentMenu() : null;
                bool inMatchUi = (curTm != null && curTm.MenuID == UIMenuBase.MenuType.MatchSettings)
                    && gmTm != null && gmTm.gameState == GameManager.GameState.Menu;
                if (!inMatchUi)
                {
                    teamMode = false;
                }
            }

            DrawSeats(teamMode);
            GUILayout.Space(4);
            if (isHost)
            {
                DrawSharedMaps();
                GUILayout.Label("选择模式（两边同时进比赛设置）：");
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("自由击杀")) { HostPickMode(QuickMatch.ModeDeathMatch); }
                if (GUILayout.Button("组队")) { HostPickMode(QuickMatch.ModeTeamUp); }
                GUILayout.EndHorizontal();
                GUILayout.BeginHorizontal();
                if (GUILayout.Button("捉迷藏")) { HostPickMode(QuickMatch.ModeHideAndSeek); }
                if (GUILayout.Button("金色回旋镖")) { HostPickMode(QuickMatch.ModeGoldenDisc); }
                GUILayout.EndHorizontal();

                GUILayout.Space(6);
                var uiBack = Singleton<UIManager>.Instance;
                var curBack = uiBack != null ? uiBack.GetCurrentMenu() : null;
                bool atMainMenu = curBack == null || curBack.MenuID == UIMenuBase.MenuType.Main;
                var prevBackEnabled = GUI.enabled;
                GUI.enabled = !atMainMenu;
                if (GUILayout.Button(atMainMenu ? "返回主菜单（已在主菜单）" : "返回主菜单（两边一起）",
                                     GUILayout.Height(26)))
                {
                    HostBackToMainMenu();
                }
                GUI.enabled = prevBackEnabled;
            }
            else
            {
                GUILayout.Label("等主机选模式……");
            }

            if (teamMode && Session != null && Session.Connected)
            {
                GUILayout.Space(6);
                for (int i = 0; i < Session.LocalCount; i++)
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label($"本机 {i + 1}   P{Session.FirstSlot + i + 1}", GUILayout.Width(104));
                    if (GUILayout.Button("红队", GUILayout.Height(26))) PickTeam(1, i);
                    if (GUILayout.Button("蓝队", GUILayout.Height(26))) PickTeam(2, i);
                    GUILayout.EndHorizontal();
                }
                if (Session.Role == NetRole.Host)
                {
                    bool ready = CanStartTeamMatch();
                    var prevTeamEnabled = GUI.enabled;
                    GUI.enabled = ready;
                    if (GUILayout.Button(ready ? "开始比赛（组队已就绪）" : "开始比赛（等所有人选队）",
                                         GUILayout.Height(28)))
                    {
                        HostStartTeamMatch();
                    }
                    GUI.enabled = prevTeamEnabled;
                }
                else
                {
                    GUILayout.Label("选好队后等主机点「开始比赛」");
                }
            }

        }

        /// <summary>
        /// 2.22.0：主机点了一个模式 → 两边同时进比赛设置，并落到对应模式页。
        ///
        /// 顺序（每一步都有原因）：
        ///   1) 先发 MatchMode：客机 Prepare 之后要靠它落地模式，早到比晚到好；
        ///   2) Prepare：两个槽写成 Ready + 推大厅 + 推比赛设置（与原来完全一样）；
        ///   3) 本地 ApplyMode：在这个**已经 Init 过**的设置菜单上调 UIResponse_XXX
        ///      （没 Init 就直接调会 NRE，见 QuickMatch.ApplyMode 注释）；
        ///   4) SendStartMatch：客机收到后照做一遍（它自己那边也用同一个模式）。
        ///
        /// 已经在比赛设置里时只切模式、不再推菜单 —— 重复 PushMenu 会把菜单栈叠起来。
        /// </summary>
        private void HostPickMode(int mode)
        {
            if (Session == null || Session.Role != NetRole.Host)
            {
                return;
            }
            var ui = Singleton<UIManager>.Instance;
            if (ui == null)
            {
                return;
            }
            var lobby = ui.GetMenu(UIMenuBase.MenuType.Lobby) as UIMenuLobby;
            var settings = ui.GetMenu(UIMenuBase.MenuType.MatchSettings) as UIMenuMatchSettings;
            if (lobby == null || settings == null)
            {
                Plugin.Log.LogWarning("[面板] 找不到大厅或比赛设置对象");
                return;
            }

            Session.SendMatchMode((byte)mode);

            var cur = ui.GetCurrentMenu();
            bool already = cur != null && cur.MenuID == UIMenuBase.MenuType.MatchSettings;
            if (already)
            {
                QuickMatch.ApplyMode(settings, mode);
                Plugin.Log.LogInfo($"[面板] 已在比赛设置里，只切换模式 → {QuickMatch.ModeName(mode)}");
                return;
            }

            var peer = Session.HasRemoteLobby ? (CharacterType)Session.RemoteLobbyChar : _peerChar;
            if (!Session.HasRemoteLobby)
            {
                Plugin.Log.LogWarning($"[快速开局] 还没收到对方选的角色，先用面板默认值 {peer}");
            }
            if (!QuickMatch.Prepare(lobby, QuickMatch.MyChar, peer))
            {
                return;
            }
            QuickMatch.ApplyMode(settings, mode);
            Session.SendStartMatch();
            Plugin.Log.LogInfo($"[面板] 主机选了「{QuickMatch.ModeName(mode)}」，已带客机进比赛设置");
        }

        /// <summary>
        /// 2.25.46：主机点「返回主菜单」——**两边一起**退回主菜单，比赛设置页也能用。
        ///
        /// 只调原版 `UIManager.QuitMatch()`：
        ///   · 它就是游戏自己的退出路径（PopAllMenus + push 主菜单 + 停协程 + 换回菜单音乐），
        ///     从比赛设置页调用一样成立（PopAllMenus 会把 Lobby/MatchSettings 全弹掉）；
        ///   · 通知客机不用在这里发：MatchQuitResetPatch 挂在 QuitMatch 的 Postfix 上，
        ///     主机在该补丁里已经会 `SendMatchQuit()` —— 重复发只会多包，不会多退。
        /// </summary>
        private void HostBackToMainMenu()
        {
            if (Session == null || Session.Role != NetRole.Host)
            {
                return;
            }
            var gmB = Singleton<GameManager>.Instance;
            var uiB = Singleton<UIManager>.Instance;
            var curB = uiB != null ? uiB.GetCurrentMenu() : null;
            Plugin.Log.LogInfo(
                "[面板] 主机点「返回主菜单」→ 局状态=" + (gmB != null ? gmB.gameState.ToString() : "?") +
                " 当前菜单=" + (curB != null ? curB.MenuID.ToString() : "无") +
                " 在线客机=" + Session.ActivePeerCount);
            try
            {
                if (uiB != null)
                {
                    uiB.QuitMatch();
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("[面板] 返回主菜单失败：" + ex.Message);
            }
            _status = "已返回主菜单";
        }

        /// <summary>2.25.47：选自己的队。主机直接改表并广播；客机上报给主机（由主机统一下发）。</summary>
        private void PickTeam(byte team, int local)
        {
            if (Session == null)
            {
                return;
            }
            if (Session.Role == NetRole.Host)
            {
                Session.SetHostTeam(team, local);
            }
            else
            {
                Session.SendMyTeam(team, local);
            }
            _status = "已选 " + OnlineSession.TeamName(team);
        }

        /// <summary>2.25.47：主机判「能不能开打」—— 参战槽都选了队，且红蓝两边都有人。</summary>
        private bool CanStartTeamMatch()
        {
            if (Session == null)
            {
                return false;
            }
            int n = SlotMap.PlayerCount;
            if (n < 2)
            {
                n = 2;
            }
            int red = 0;
            int blue = 0;
            for (int i = 0; i < n && i < SlotMap.MaxSlots; i++)
            {
                byte t = Session.Teams[i];
                if (t == 0)
                {
                    return false;
                }
                if (t == 1)
                {
                    red++;
                }
                else if (t == 2)
                {
                    blue++;
                }
            }
            return red > 0 && blue > 0;
        }

        /// <summary>
        /// 2.25.47：主机点「开始比赛」→ 先把队表落到两端大厅槽位，再走原版开赛入口。
        ///
        /// UIResponse_Fight() 就是比赛设置页最后那个「开始」：
        /// PrepareMatchLength → 存设置 → WaitForMatchStartThenClose → GameManager 建玩家。
        /// 之后关卡 list/path/seed 照旧由 Mod 下发，客机跟着加载，不需要额外通知。
        /// </summary>
        private void HostStartTeamMatch()
        {
            if (Session == null || Session.Role != NetRole.Host)
            {
                return;
            }
            var uiS = Singleton<UIManager>.Instance;
            var settingsS = uiS != null
                ? uiS.GetMenu(UIMenuBase.MenuType.MatchSettings) as UIMenuMatchSettings
                : null;
            if (settingsS == null)
            {
                Plugin.Log.LogWarning("[组队] 找不到比赛设置菜单，开不了赛");
                _status = "找不到比赛设置菜单";
                return;
            }
            QuickMatch.ApplyTeamsToLobby(Session);
            var sbTeam = new System.Text.StringBuilder("[组队] 开始比赛，队表");
            for (int i = 0; i < SlotMap.MaxSlots; i++)
            {
                if (Session.Teams[i] == 0)
                {
                    continue;
                }
                sbTeam.Append(" P").Append(i + 1).Append('=').Append(OnlineSession.TeamName(Session.Teams[i]));
            }
            Plugin.Log.LogInfo(sbTeam.ToString());
            try
            {
                settingsS.UIResponse_Fight();
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[组队] 开始比赛失败：" + ex.Message);
            }
            _status = "组队开赛";
        }
    }
}
