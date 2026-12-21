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
        /// 退出比赛后重置联机相关的临时状态。
        ///
        /// 不重置的后果（实测）：进一局 → ESC → 退出比赛 → 回主菜单再点开始，
        /// 客机那边被 6 秒冷却挡住不跟随，主机这边卡在大厅界面动不了。
        /// 这些字段是"一局内"的状态，跨局必须清干净。
        /// </summary>
        /// <summary>
        /// 2.25.58：客机在「主机没了」时回主菜单。
        ///
        /// 判定和 2.25.46 的「返回主菜单」保持同一套：只要当前不在主菜单画面就退
        /// （比赛设置页的 gameState 也是 Menu，所以不能只看 gameState）。
        /// 走原版 UIManager.QuitMatch：停协程、换菜单音乐、PopAllMenus、推主菜单。
        /// </summary>
        /// <summary>2.25.59：外部（面板）也能调用 —— 主机/客机主动点「断开」时同样要回主菜单。</summary>
        internal void ReturnToMainMenu(string why)
        {
            ReturnClientToMainMenu(why);
        }

        private void ReturnClientToMainMenu(string why)
        {
            try
            {
                var gm = Singleton<GameManager>.Instance;
                var ui = Singleton<UIManager>.Instance;
                if (gm == null || ui == null)
                {
                    return;
                }
                var cur = ui.GetCurrentMenu();
                bool onMain = cur != null && cur.MenuID == UIMenuBase.MenuType.Main;
                if (gm.gameState == GameManager.GameState.Menu && onMain)
                {
                    ResetMatchState();
                    return;   // 本来就在主菜单
                }
                Log.LogInfo(
                    "[掉线] " + why + " → 本机回主菜单（局状态=" + gm.gameState.ToString() +
                    " 当前菜单=" + (cur != null ? cur.MenuID.ToString() : "无") + "）");
                // 主动断开时 Session.Stop 已清空角色，不能依赖联机状态判定。
                CloseMatchAwards(ui);
                ui.QuitMatch();
            }
            catch (System.Exception ex)
            {
                Log.LogWarning("[掉线] 回主菜单失败：" + ex.Message);
            }
        }

        internal static bool CloseMatchAwards(UIManager ui)
        {
            MatchAwardPatch.Cancel();
            var victory = ui.GetMenu(UIMenuBase.MenuType.MatchEnd) as UIMenuMatchEnd;
            var unlocked = ui.GetMenu(UIMenuBase.MenuType.Unlocked) as UIMenuUnlocked;
            bool overlay = ui.IsOverlayMenu(unlocked);
            if (victory && (ui.IsMenu(victory) || victory.gameObject.activeSelf || overlay))
            {
                var bar = victory.progressBar;
                bool button = unlocked && unlocked.continueButton.gameObject.activeInHierarchy && unlocked.continueButton.interactable;
                var gm = Singleton<GameManager>.Instance;
                Log.LogInfo($"[整场结算] 收尾 在栈={ui.IsMenu(victory)} 进度={bar && bar.gameObject.activeInHierarchy} 解锁={overlay} 可继续={button} 待展示={gm?.nextHatsToUnlock.Count + gm?.nextCharactersToUnlock.Count} 导航={ui.eventSystem?.sendNavigationEvents} 选中={ui.eventSystem?.currentSelectedGameObject?.name}");
                victory.StopAllCoroutines();
                if (bar && bar.gameObject.activeSelf)
                {
                    if (bar.progressPFX && bar.progressPFX.isPlaying)
                        Singleton<AudioManager>.Instance?.StopLooping(bar.progressRiserInstance);
                    bar.progressPFX?.Stop();
                    bar.gameObject.SetActive(false);
                }
            }
            if (!overlay) return false;
            unlocked.StopAllCoroutines();
            ui.RemoveOverlayMenu(unlocked);
            return true;
        }

        internal void ResetMatchState()
        {
            Patches.MatchLaunchGuardPatch.Reset();
            if (Session != null)
            {
                Session.RequiredMaps = null;
                Session.RequiredCharacters = 0;
            }
            // 作废正在跑的"跟随开局"协程 —— 否则它会等满 20 秒之后
            // 在菜单里突然把比赛开起来（实测：退出比赛、回主菜单、再进大厅时炸的）。
            Session?.EndPresentation();
            Sync?.ClearResults();
            if (Session?.Role == NetRole.Client) Session.LoadingRound = Session.PendingLevelPathStamp;
            _selfStartedLevelStamp = 0;
            _launchToken++;
            _lastLaunchTime = -999f;
            _lastHandledLevelPath = null;
            _lastHandledLevelStamp = 0;
            LastSeedUsed = 0;
            // ★ 2.25.49：**清掉组队队表。**
            // 不清的话，从组队局退回主菜单后，联机面板的名单还挂着「（红队）/（蓝队）」，
            // 而且下一局如果换回自由击杀，那些标记还会错挂到人头上。
            try
            {
                if (Session != null)
                {
                    Session.ClearTeams();
                    Log.LogInfo("[退出比赛] 已清空组队队表");
                }
            }
            catch (System.Exception ex)
            {
                Log.LogWarning("[退出比赛] 清空队表失败：" + ex.Message);
            }
            Log.LogInfo("[退出比赛] 已重置开局状态（冷却/关卡去重/种子）");
        }

        private float _lastLaunchTime = -999f;

        /// <summary>客机上次用过的关卡种子，用来判断"这是新一局的种子"。</summary>
        internal int LastSeedUsed;

        private string _lastHandledLevelPath;
        /// <summary>已处理过的关卡路径包序号（按序号去重，不按路径内容）。</summary>
        private int _lastHandledLevelStamp;

        /// <summary>
        /// 主机已经进了下一关，客机跟着走。
        /// 客机自己的"回合结束"逻辑依赖本地死亡判定，经常不触发，所以这里直接跟主机。
        /// </summary>
        /// <summary>客机自己开局时用掉的那条 LevelPath 序号（0 = 还没自己开过局）。</summary>
        private int _selfStartedLevelStamp;

        private System.Collections.IEnumerator FollowHostRound(string path, int levelStamp)
        {
            int generation = Session.Generation;
            int epoch = MatchLaunchGuardPatch.Epoch;
            // 让主动开局先认领序号。暂时不可用时保留本次跟随，直到被加载、退出或新序号取代。
            yield return new WaitForSecondsRealtime(AwardScenario.HoldFollow(levelStamp) ? 5f : 0.8f);
            GameManager gm;
            UIManager uiManager;
            string waiting = null;
            while (true)
            {
                if (generation != Session.Generation || epoch != MatchLaunchGuardPatch.Epoch ||
                    !Session.Connected || Sync.QuitPending || levelStamp != Session.PendingLevelPathStamp)
                {
                    Log.LogInfo($"[跟随] 取消过期请求 回合={levelStamp} 当前={Session.PendingLevelPathStamp}");
                    yield break;
                }
                if (levelStamp <= Session.LoadingRound)
                {
                    Log.LogInfo($"[跟随] 已由加载流程接管 回合={levelStamp} 加载={Session.LoadingRound}");
                    yield break;
                }
                gm = Singleton<GameManager>.Instance;
                uiManager = Singleton<UIManager>.Instance;
                string reason = !gm || !uiManager || !Singleton<LevelManager>.Instance ? "管理器未就绪" :
                    gm.gameState == GameManager.GameState.Loading || MatchLaunchGuardPatch.Starting ? "加载中" :
                    Time.realtimeSinceStartup - _lastLaunchTime < 6f ? "开赛保护" : null;
                if (reason == null) break;
                if (waiting != reason) Log.LogInfo($"[跟随] 等待 回合={levelStamp} 原因={reason}");
                waiting = reason;
                yield return null;
            }
            var victory = uiManager.GetMenu(UIMenuBase.MenuType.MatchEnd);
            bool wholeMatch = uiManager.IsMenu(victory);
            bool overlay = !AwardScenario.KeepOverlay(levelStamp) && CloseMatchAwards(uiManager);
            // 客机回合结束时玩家会被隐藏/清掉，直接 LoadNextRound 会加载出一张空地图。
            // 有玩家对象就走 rematch（会重新激活玩家），没有就走完整开局重建。
            bool hasLivePlayers = false;
            if (gm.players != null)
            {
                for (int i = 0; i < gm.players.Count; i++)
                {
                    if (gm.players[i] != null && gm.players[i].gameObject != null)
                    {
                        hasLivePlayers = true;
                        break;
                    }
                }
            }
            if (!hasLivePlayers)
            {
                Log.LogInfo("客机没有可用玩家，先清理再完整重建");
                gm.CleanUpPlayers();
                gm.CleanUpHealthBars();
                // 客机在获胜页先退出时，原版已销毁玩家，退出补丁也已把大厅槽改为可选。
                // 房主直接重开不会重发开赛指令，应按已收到的房间阵容恢复就绪槽。
                var lobby = uiManager.GetMenu(UIMenuBase.MenuType.Lobby) as UIMenuLobby;
                if (lobby && Session.MatchChars.Count > 0 &&
                    !Array.Exists(lobby.uiPlayers, u => u && u.readyState == UILobbyPlayer.ReadyState.Ready))
                {
                    var hostChar = Session.MatchChars.TryGetValue(0, out int id) ? (CharacterType)id : CharacterType.Sushi;
                    QuickMatch.Prepare(lobby, QuickMatch.MyChar, hostChar, refresh: true);
                }
                uiManager.StartCoroutine(uiManager.WaitForMatchStartThenClose(null, rematch: false));
                yield break;
            }
            if (wholeMatch || overlay)
            {
                if (uiManager.eventSystem) uiManager.eventSystem.sendNavigationEvents = false;
                Log.LogInfo($"[整场重开] 客机跟随 回合={levelStamp} 关闭解锁={overlay}");
                yield return uiManager.WaitForMatchStartThenClose(null, rematch: true);
                yield break;
            }
            Log.LogInfo("客机跟随主机进入下一回合（rematch）");
            yield return MatchLaunchGuardPatch.UntilQuit(FollowRematchRoutine(), epoch, generation);
        }

        private System.Collections.IEnumerator FollowRematchRoutine()
        {
            var gm = Singleton<GameManager>.Instance;
            if (gm != null)
            {
                // 主机主动跳图时，客机可能仍在上一回合的移动平台上。
                // 和原版 SkipToNextLevel 一样，先脱离平台、迁回常驻场景并清理旧对象。
                if (gm.gameState == GameManager.GameState.Playing)
                {
                    var scene = UnityEngine.SceneManagement.SceneManager.GetActiveScene();
                    foreach (var player in gm.players)
                        if (player != null && (player.transform.parent != null || player.gameObject.scene != scene))
                            Log.LogInfo($"[换图保护] 迁回玩家={player.playerID} 场景={player.gameObject.scene.name} 父级={player.transform.parent?.name}");
                    gm.CleanUpRound();
                }
                yield return gm.StartMatch(rematch: true);
            }
            else
            {
                yield break;
            }

            var ui = Singleton<UIManager>.Instance;
            if (ui == null)
            {
                yield break;
            }
            for (int i = 0; i < 4; i++)
            {
                var cur = ui.GetCurrentMenu() as UIMenuRoundEnd;
                if (cur == null)
                {
                    break;
                }
                try
                {
                    cur.StopReplay();
                }
                catch { }
                ui.PopMenu();
            }
            if (ui.eventSystem != null)
            {
                ui.eventSystem.sendNavigationEvents = true;
            }
            Log.LogInfo("[跟随] 客机 rematch 完成，结算界面已关闭");
        }

        private System.Collections.IEnumerator SendStartSignal(float delay)
        {
            yield return new WaitForSecondsRealtime(delay);
            Session.SendStartMatch();
            Log.LogInfo("已通知客机开赛");
        }

        /// <summary>等一小会儿，让主机的关卡顺序包先到（UDP 不保证顺序）。</summary>
        private System.Collections.IEnumerator DelayedLaunch(float delay)
        {
            yield return new WaitForSecondsRealtime(delay);
            Runtime.ScenarioCheck.SelectMode(Session);
            if (Runtime.ScenarioCheck.Late && Session.Role == NetRole.Host)
            {
                float until = Time.realtimeSinceStartup + 30f;
                while (SlotMap.PlayerCount != 3 && Time.realtimeSinceStartup < until) yield return null;
                if (SlotMap.PlayerCount != 3) { Log.LogError("[设置补入] 第三人未到"); yield break; }
                yield return new WaitForSecondsRealtime(0.7f);
            }
            if (ScenarioCheck.SeatTeam && Session.Role == NetRole.Host)
            {
                float until = Time.realtimeSinceStartup + 8f;
                while (!SeatScenario.TeamsReady(Session) && Time.realtimeSinceStartup < until) yield return null;
                if (!SeatScenario.TeamsReady(Session)) { Log.LogError("[同屏组队] 选队超时"); yield break; }
                QuickMatch.ApplyTeamsToLobby(Session);
            }
            if (Runtime.ScenarioCheck.Team && Session.Role == NetRole.Host)
            {
                float until = Time.realtimeSinceStartup + 8f;
                while (!Runtime.TeamScenario.Ready(Session))
                {
                    if (Time.realtimeSinceStartup > until)
                    {
                        Log.LogError("[组队演练] 等待选队超时");
                        yield break;
                    }
                    yield return null;
                }
                // 测试包含连续改队，等最后一次选择往返后再开赛。
                yield return new WaitForSecondsRealtime(0.5f);
                if (!Runtime.TeamScenario.Ready(Session))
                {
                    Log.LogError("[组队演练] 队表回退");
                    yield break;
                }
                Runtime.QuickMatch.ApplyTeamsToLobby(Session);
            }
            if (Session.Role == NetRole.Host && Patches.SilentTestPatch.Enabled &&
                System.IO.File.Exists(System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "bfo_verify_maps.flag")))
                Runtime.SharedMaps.VerifySelection(Session);
            LaunchMatch();
        }

        /// <summary>
        /// 走游戏自己的开局入口（长按 J 走的也是它）：
        /// 显示加载过渡 → StartMatch → 关菜单，比自己直接调 StartMatch 稳。
        /// </summary>
        private void LaunchMatch()
        {
            var ui = Singleton<UIManager>.Instance;
            if (ui == null)
            {
                Log.LogWarning("UIManager 还没起来，开不了赛");
                return;
            }

            // 先清掉已有玩家。
            //
            // QuickMatch.Prepare 为了构造两个槽已经 CreatePlayer 过一次，
            // 这里再 StartMatch 又会创建一组 —— 实测客机上出现 4 个角色
            // （日志：[0]ID=0 [1]ID=1 [2]ID=0 [3]ID=1，两组完全重复）。
            // 排队前先打扫，保证场上只有一套。
            var gm = Singleton<GameManager>.Instance;
            if (Patches.MatchLaunchGuardPatch.Busy(gm))
            {
                Log.LogInfo("[开局保护] 已在开局或比赛中，保留当前角色");
                return;
            }
            if (gm != null && gm.players != null && gm.players.Count > 0)
            {
                Log.LogInfo($"[快速开局] 开局前清理已有的 {gm.players.Count} 个角色，避免重复");
                gm.CleanUpPlayers();
                gm.CleanUpHealthBars();
            }

            // 记下"这一局我是拿哪一条 LevelPath 开的"。
            //
            // 开赛时主机也会下发一条本回合的 LevelPath，客机正是靠它决定加载哪张图。
            // 但同一条包随后还会被 OnLevelPathChanged 当成"主机进入下一关"再触发一次
            // FollowHostRound → StartMatch(rematch:true) —— 于是同一局里两个 StartMatch
            // 同时跑，StartRoundSequence 两份，每人 Go() 两次，Go 里各排一颗镖，
            // 客机开局手里就是两把（2.4.13 探针实测：t 同一帧两次 Go，pending 0→1→2）。
            // 记下这条序号，让 FollowHostRound 认出"这条包我已经用过了"。
            _selfStartedLevelStamp = Session != null ? Session.PendingLevelPathStamp : 0;
            Log.LogInfo($"[关卡同步] 客机自己开局，记下用掉的 LevelPath 序号={_selfStartedLevelStamp}");
            // 结算界面还开着的时候开局，GameManager.InitMatchScores() 会顺手
            // UIMenuRoundEnd.ResetScores() —— 那排胜利圆点被销毁重画，看起来就是
            // "结束结算页面时得分点全部清零"。分数本身没丢，只是重画了。
            // 先把结算界面收掉，再开局。
            try
            {
                for (int i = 0; i < 4; i++)
                {
                    var cur = ui.GetCurrentMenu() as UIMenuRoundEnd;
                    if (cur == null)
                    {
                        break;
                    }
                    try { cur.StopReplay(); } catch { }
                    ui.PopMenu();
                }
                if (ui.eventSystem != null)
                {
                    ui.eventSystem.sendNavigationEvents = true;
                }
            }
            catch (System.Exception exRoundEnd)
            {
                Log.LogWarning("[快速开局] 关结算界面失败：" + exRoundEnd.Message);
            }

            ui.StartCoroutine(ui.WaitForMatchStartThenClose(null, rematch: false));
        }

        private void OnDestroy()
        {
            Session?.Stop();
            Session?.Dispose();
            Friends?.Dispose();
        }

        /// <summary>
        /// 主机连上客户端后，自动把 lobby 里的 Bot 槽接管成远端玩家。
        /// 客户端同理（它的 Bot 槽代表主机玩家）。
        /// </summary>
        internal void AutoBindRemotePlayer()
        {
            var gm = Singleton<GameManager>.Instance;
            if (gm == null)
            {
                Log.LogWarning("GameManager 未就绪，稍后需要手动接管 Bot");
                return;
            }
            for (int i = 0; i < gm.players.Count; i++)
            {
                var p = gm.players[i];
                if (p == null || Session.IsLocal(p.playerID) || Session.HostCpu(p.playerID) || p.playerType != PlayerType.Bot)
                {
                    continue;
                }
                var source = RemoteInputSource.Attach(p);
                Sync.RegisterRemote(p.playerID, source);
                Log.LogInfo($"远端玩家已接管 Bot 槽 playerID={p.playerID}");
            }
        }
    }
}
