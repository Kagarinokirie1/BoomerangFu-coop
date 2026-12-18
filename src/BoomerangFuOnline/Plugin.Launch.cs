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
                bool onMain = cur == null || cur.MenuID == UIMenuBase.MenuType.Main;
                if (gm.gameState == GameManager.GameState.Menu && onMain)
                {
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
            var victory = ui.GetMenu(UIMenuBase.MenuType.MatchEnd) as UIMenuMatchEnd;
            if (victory && ui.IsMenu(victory)) victory.StopAllCoroutines();
            var unlocked = ui.GetMenu(UIMenuBase.MenuType.Unlocked);
            if (!unlocked || !ui.IsOverlayMenu(unlocked)) return false;
            ui.RemoveOverlayMenu(unlocked);
            return true;
        }

        internal void ResetMatchState()
        {
            Patches.MatchLaunchGuardPatch.Reset();
            if (Session != null) Session.RequiredMaps = null;
            // 作废正在跑的"跟随开局"协程 —— 否则它会等满 20 秒之后
            // 在菜单里突然把比赛开起来（实测：退出比赛、回主菜单、再进大厅时炸的）。
            Session?.EndPresentation();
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
            // 先等一拍，让"客机自己开局"那条路把流水账记完。
            //
            // 实测时序：LevelPath 包先到（回调里记录 stamp），0.2 秒后客机才自己开局。
            // 判据如果读在延迟之前，读到的永远是"还没开局"的旧值，等于没拦 ——
            // 第一版就是这么失败的（日志：[关卡同步] 到达 stamp=1 用掉=0，然后才记下 1）。
            int generation = Session.Generation;
            yield return new WaitForSecondsRealtime(0.8f);
            if (Session.Generation != generation || !Session.Connected ||
                levelStamp != Session.PendingLevelPathStamp || levelStamp <= Session.LoadingRound) yield break;

            // ── 这条 LevelPath 是"开赛时下发本回合关卡"那条，还是真的"主机进入下一关"？ ──
            //
            // 搞错的代价很大：再走一遍 StartMatch(rematch:true) 会让两个 StartRoundSequence
            // 同时活着 —— 同一帧每人 Go() 两次（开局两把镖），每人 GetReady() 两次
            // （落地表现播两遍：进入跳一下、随后又跳一下）。
            //
            // 两个条件任一成立就当成开赛那条：
            //   1) 序号就是客机自己开局用掉的那条；
            //   2) 离最近一次"开赛指令"还不到 6 秒 —— 这个窗口里的 LevelPath 只能是开赛那条，
            //      真正的下一回合至少要打完一局之后才可能发。
            // 都不成立才往下走 rematch，所以换关跟随不会被吃掉。
            float sinceStart = Time.realtimeSinceStartup - _lastLaunchTime;
            bool sameAsSelfStart = levelStamp != 0 && levelStamp == _selfStartedLevelStamp;
            bool justStartedMatch = sinceStart >= 0f && sinceStart < 6f;
            if (sameAsSelfStart || justStartedMatch)
            {
                Log.LogInfo(
                    $"[跟随] 跳过 rematch：这条关卡信息属于本局开赛" +
                    $"（stamp={levelStamp} 客机开局用掉={_selfStartedLevelStamp} 距开赛信号={sinceStart:F1}s）");
                yield break;
            }
            var gm = Singleton<GameManager>.Instance;
            var lm = Singleton<LevelManager>.Instance;
            if (gm == null || lm == null)
            {
                yield break;
            }
            // 注意：这里**不能**因为"当前场景已经是主机那张图"就跳过跟随。
            //
            // 关卡池只有一两张图时（实测：跳过教学关后只剩 1 张），
            // 主机点"继续"后的"下一关"还是同一张 —— 一旦按 currentScene == path 判定
            // "无需跟随"，客机就既不 rematch、也不收结算界面，永远停在上回合的结算画面上。
            // 地图相同不等于回合不用推进，所以这里直接往下走。
            if (gm.gameState == GameManager.GameState.Loading)
            {
                Log.LogInfo("客机正在加载，跳过这次跟随");
                yield break;
            }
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
            var uiManager = Singleton<UIManager>.Instance;
            if (!hasLivePlayers || gm.players == null || gm.players.Count == 0)
            {
                Log.LogInfo("客机没有可用玩家，先清理再完整重建");
                if (uiManager != null)
                {
                    gm.CleanUpPlayers();
                    gm.CleanUpHealthBars();
                    uiManager.StartCoroutine(uiManager.WaitForMatchStartThenClose(null, rematch: false));
                }
                yield break;
            }
            // 整场重开沿用原版入口。原来的逐回合跟随只弹 RoundEnd，会把 MatchEnd 留在新地图上。
            var victory = uiManager?.GetMenu(UIMenuBase.MenuType.MatchEnd) as UIMenuMatchEnd;
            if (victory && uiManager.IsMenu(victory))
            {
                // 解锁页是独立覆盖层，PopAllMenus 不会清它。停止上一场还没播完的颁奖，
                // 避免延迟追上时旧协程又调用 ExitMatch 卸掉刚开始的新地图。
                bool overlay = CloseMatchAwards(uiManager);
                if (uiManager.eventSystem) uiManager.eventSystem.sendNavigationEvents = false;
                Log.LogInfo($"[整场重开] 客机跟随 回合={levelStamp} 关闭解锁={overlay}");
                yield return uiManager.WaitForMatchStartThenClose(null, rematch: true);
                yield break;
            }
            Log.LogInfo("客机跟随主机进入下一回合（rematch）");
            StartCoroutine(FollowRematchRoutine());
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
                if (p == null || p.playerType != PlayerType.Bot)
                {
                    continue;
                }
                var source = RemoteInputSource.Attach(p);
                Sync.RegisterRemote(p.playerID, source);
                Log.LogInfo($"远端玩家已接管 Bot 槽 playerID={p.playerID}");
                return;
            }
            Log.LogWarning("局里没有 Bot 槽，请在主菜单加一个 Bot 后再开局");
        }
    }
}
