using System;
using BoomerangFuOnline.Net;
using BoomerangFuOnline.Patches;
using BoomerangFuOnline.Runtime;
using BoomerangFuOnline.UI;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline
{
    public partial class Plugin
    {
        /// <summary>
        /// 2.22.0：客机跟随主机切换模式。
        ///
        /// 只在「当前正停在比赛设置界面」时动手 —— 别的时候调 UIResponse_XXX 会把
        /// 一个没 Init 的菜单推进下一页，纯属添乱。
        /// </summary>
        private void ApplyRemoteMatchMode()
        {
            if (Session == null || Session.Role != NetRole.Client || !Session.HasMatchMode)
            {
                return;
            }
            if (Session.MatchMode == _lastAppliedMatchMode)
            {
                return;
            }
            var ui = Singleton<UIManager>.Instance;
            var cur = ui != null ? ui.GetCurrentMenu() : null;
            bool inSettings = cur != null && cur.MenuID == UIMenuBase.MenuType.MatchSettings;

            if (!inSettings)
            {
                _lastAppliedMatchMode = Session.MatchMode;
                var smC = Singleton<SettingsManager>.Instance;
                if (smC != null)
                {
                    switch (Session.MatchMode)
                    {
                        case Runtime.QuickMatch.ModeDeathMatch:
                            smC.matchType = SettingsManager.MatchType.DeathMatch;
                            smC.teamMatch = false;
                            break;
                        case Runtime.QuickMatch.ModeTeamUp:
                            smC.matchType = SettingsManager.MatchType.DeathMatch;
                            smC.teamMatch = true;
                            break;
                        case Runtime.QuickMatch.ModeHideAndSeek:
                            smC.matchType = SettingsManager.MatchType.HideAndSeek;
                            smC.teamMatch = false;
                            break;
                        case Runtime.QuickMatch.ModeGoldenDisc:
                            smC.matchType = SettingsManager.MatchType.GoldenDisc;
                            smC.teamMatch = false;
                            break;
                    }
                    Log.LogInfo(
                        $"[模式选择] 客机直接套用模式「{Runtime.QuickMatch.ModeName(Session.MatchMode)}」" +
                        $"（matchType={smC.matchType} teamMatch={smC.teamMatch}，不在设置界面）");
                }
                return;
            }

            var settings = ui.GetMenu(UIMenuBase.MenuType.MatchSettings) as UIMenuMatchSettings;
            if (settings == null)
            {
                return;
            }
            _lastAppliedMatchMode = Session.MatchMode;
            Runtime.QuickMatch.ApplyMode(settings, Session.MatchMode);
            Log.LogInfo(
                $"[模式选择] 客机跟随主机切到「{Runtime.QuickMatch.ModeName(Session.MatchMode)}」");
        }

        private int _autoStep;
        private float _autoStepTimer;

        /// <summary>
        /// 自测：按真人的节奏把大厅走一遍。每一步之间留 2.5 秒，
        /// 否则选人界面还没渲染出来就被推开了（踩过）。
        ///
        /// 步骤：进选人界面 → 加电脑玩家 → 真人选角色 → 战斗准备 → 点面板准备就绪。
        /// 最后一步发的是联机面板的 Ready，主机收到双方就绪才会开赛。
        /// </summary>
        private void AutoTestTick()
        {
            // 关闭整套"自动开局/自动准备"流程。
            //
            // 它会用代码去点主菜单的开始、自动准备、自动开赛 ——
            // 当玩家自己也去点主菜单的开始，两套指令同时驱动菜单栈，
            // 结果就是菜单叠在一起、UI 卡死（手柄提示全部堆在屏幕上那种）。
            // 自动【连接】不受影响（那部分在 Update 里），只是不再代玩家操作菜单。
            if (true)
            {
                return;
            }

            if (!_autoTest || _autoStep < 0)
            {
                return;
            }

            // 大厅操作全部停用。
            // 实测：从代码里推进大厅（UIResponse_Start / PushMenu）之后，
            // 大厅的键盘输入会失效，按 J 完全没反应；手动点「开始」则一切正常。
            // 所以只保留 flag 的自动开房/自动连接，大厅完全交回真人。
            return;
#pragma warning disable CS0162


            // 「操作方法」overlay 挡在进局画面，走它自己的继续回调
            var instructions = UnityEngine.Object.FindObjectOfType<UIMenuInstructions>();
            if (instructions != null && instructions.gameObject.activeInHierarchy)
            {
                Log.LogInfo("[自动测试] 关闭操作方法界面");
                instructions.UIResponse_Continue();
                return;
            }

            if (_autoStepTimer > 0f)
            {
                _autoStepTimer -= Time.unscaledDeltaTime;
                return;
            }

            var gm = Singleton<GameManager>.Instance;
            var ui = Singleton<UIManager>.Instance;
            if (gm == null || ui == null)
            {
                _autoStepTimer = 0.5f;
                return;
            }
            if (gm.gameState != GameManager.GameState.Menu)
            {
                _autoStepTimer = 1f;
                return;
            }

            var lobby = ui.GetMenu(UIMenuBase.MenuType.Lobby) as UIMenuLobby;
            if (lobby == null || lobby.uiPlayers == null)
            {
                _autoStepTimer = 0.5f;
                return;
            }

            switch (_autoStep)
            {
                case 0:
                {
                    // 必须走主菜单自己的「开始」回调，不能让 PushMenu 直接怼。
                    // IsMenu() 只是说菜单栈里有这个对象，不代表它被推到前台 ——
                    // 之前就是靠 IsMenu 判断，结果主菜单一直盖在上面，
                    // 日志写着"进入选人界面"，画面其实还是标题页。
                    var main = ui.GetMenu(UIMenuBase.MenuType.Main) as UIMenuMain;
                    if (main != null && main.gameObject.activeInHierarchy)
                    {
                        Log.LogInfo("[自动测试] 步骤 1/5：点开始，进入选人界面");
                        main.UIResponse_Start();
                        _autoStep = 1;
                        _autoStepTimer = 3f;
                        return;
                    }

                    // 主菜单已经不在了、lobby 却还没激活：等游戏自己把它切过来。
                    // 不再用 PushMenu 强推 —— 强推之后大厅的键盘输入分配可能没做全，
                    // 表现就是「按 J 没反应」。宁可多等两秒，也要走游戏自己的流程。
                    if (!lobby.gameObject.activeInHierarchy)
                    {
                        Log.LogInfo("[自动测试] 等游戏自己切到选人界面……");
                        _autoStepTimer = 1f;
                        return;
                    }

                    Log.LogInfo("[自动测试] 选人界面已在前台");
                    _autoStep = 1;
                    _autoStepTimer = 2f;
                    return;
                }

                case 1:
                {
                    // 不再替真人加 Bot / 选人。
                    // 从外部改大厅 UI 状态这条路走不通：AddBot 只写角色不激活槽位、
                    // SetReadyState 设完会被重置、playerType 赋值反而把槽位打回隐藏，
                    // 补一个冒一个。加 Bot 和选人交给真人操作，镜像照常工作。
                    DumpLobby(lobby, "交给真人");
                    Log.LogInfo("[自动测试] 已进入选人界面，加电脑/选人请手动操作");
                    _autoStep = -1;
                    return;
                }

                case 3:
                    // 停在选人界面。不替真人点准备、不发 Ready ——
                    // 先让人看清楚两个窗口的名单是不是同一份，再谈开赛。
                    _autoStep = -1;
                    Log.LogInfo("[自动测试] 已停在选人界面，准备/开赛交给真人");
                    return;
            }
        }

        private static Player FindPlayerById(GameManager gm, int id)
        {
            if (gm == null || gm.players == null)
            {
                return null;
            }
            for (int i = 0; i < gm.players.Count; i++)
            {
                if (gm.players[i] != null && gm.players[i].playerID == id)
                {
                    return gm.players[i];
                }
            }
            return null;
        }

        /// <summary>把大厅每个槽的状态打出来：谁是谁、选了什么、界面激没激活。</summary>
        private static void DumpLobby(UIMenuLobby lobby, string tag)
        {
            if (lobby == null || lobby.uiPlayers == null)
            {
                Plugin.Log.LogInfo($"[大厅] {tag}: lobby/uiPlayers 为空");
                return;
            }
            var sb = new System.Text.StringBuilder();
            sb.Append($"[大厅] {tag}: 共 {lobby.uiPlayers.Length} 槽 |");
            for (int i = 0; i < lobby.uiPlayers.Length; i++)
            {
                var u = lobby.uiPlayers[i];
                if (u == null)
                {
                    sb.Append($" [{i}]null");
                    continue;
                }
                sb.Append($" [{i}]{u.readyState}/{u.playerType}/" +
                          $"{(u.character != null ? u.character.characterType.ToString() : "无角色")}/" +
                          $"{(u.gameObject.activeSelf ? "显示" : "隐藏")}");
            }
            Plugin.Log.LogInfo(sb.ToString());
        }

        /// <summary>【只读诊断】把主机下发的大厅槽表打成一行（客机侧用）。</summary>
        private static string DumpLobbySlots()
        {
            try
            {
                var s = Instance != null ? Instance.Session : null;
                if (s == null || !s.HasLobbyState || s.LobbySlotCount <= 0)
                {
                    return "无主机槽表";
                }
                var sb = new System.Text.StringBuilder();
                for (int i = 0; i < s.LobbySlotCount && i < s.LobbySlots.Length; i++)
                {
                    if (i > 0)
                    {
                        sb.Append(' ');
                    }
                    sb.Append($"[{i}]pid={s.LobbySlots[i].PlayerId}/type={s.LobbySlots[i].PlayerType}/" +
                              $"char={(CharacterType)s.LobbySlots[i].CharType}/ready={s.LobbySlots[i].Ready}");
                }
                return sb.ToString();
            }
            catch (System.Exception ex)
            {
                return "槽表读取异常：" + ex.Message;
            }
        }

        /// <summary>客机收到主机开赛指令后，用「自己的角色 + 主机的角色」构造同样的两槽，进比赛设置。</summary>
        /// <summary>开局流程的代号：每发起一次 +1，正在跑的旧协程看到代号变了就自己退出。</summary>
        private int _launchToken;
    }
}
