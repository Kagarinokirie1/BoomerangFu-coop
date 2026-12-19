using System;
using System.Collections;
using System.Collections.Generic;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    public sealed partial class NetSyncBehaviour
    {
        private void HostRoundEndWatch()
        {
            if (Session == null || Session.Role != NetRole.Host || !Session.Connected)
            {
                return;
            }
            var gm = Singleton<GameManager>.Instance;
            if (gm == null)
            {
                return;
            }
            var st = gm.gameState;
            if (st == GameManager.GameState.Playing)
            {
                // 新回合一开打就复位：下一回合结束还要再发一次
                _roundEndSent = false;
            }
            else if (_lastRoundState == GameManager.GameState.Playing &&
                     (st == GameManager.GameState.Menu || st == GameManager.GameState.TransitionOut))
            {
                NotifyRoundEndOnce("轮询:" + st);
            }
            _lastRoundState = st;
        }

        /// <summary>一回合只发一次（补丁和轮询可能同时到，别让客机结算两次）。</summary>
        internal void NotifyRoundEndOnce(string from, Player goldenWinner = null)
        {
            try
            {
                if (_roundEndSent)
                {
                    return;
                }
                if (Session == null || Session.Role != NetRole.Host || !Session.Connected)
                {
                    return;
                }
                _roundEndSent = true;
                // 先排入本回合的最终比分，避免菜单渲染后又收到扣分前后的旧表。
                var settings = Singleton<SettingsManager>.Instance;
                bool teams = settings && settings.teamMatch && settings.matchType == SettingsManager.MatchType.DeathMatch;
                // 生存模式的最后一分在 EndRound 前才计入，也必须可靠下发。
                try { SendScoresTick(true); }
                catch (Exception ex) { Plugin.Log.LogWarning("[结算比分] 发送失败：" + ex.Message); }
                int slot = goldenWinner ? goldenWinner.playerID : -1;
                bool won = goldenWinner && Singleton<GameManager>.Instance.matchWinners.Contains(slot);
                byte winningTeams = 0;
                if (teams)
                {
                    foreach (int team in Singleton<GameManager>.Instance.matchWinners)
                        if (team == 1 || team == 2) winningTeams |= (byte)(1 << (team - 1));
                }
                Session.SendRoundEnd(slot, won, winningTeams, HideWinnerMask(Singleton<GameManager>.Instance),
                    Patches.RoundEndScorePointsPatch.ReadRows());
                Plugin.Log.LogInfo($"[回合结束] 已通知客机一起进结算（来源={from}）");
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[回合结束] 通知客机失败：" + ex.Message);
            }
        }
        private int _roundEndIdleDiag;

        private void ApplyRoundEnd()
        {
            if (_matchEnded || !Session.WorldReady) return;
            if (Session.Role != NetRole.Client)
            {
                return;
            }
            if (Session.RoundEndSeq == _lastRoundEndSeq)
            {
                // 收到检查但序号没变：主机没发，或包丢了（诊断用，只在序号>0时打一次）
                if (Session.RoundEndSeq > 0 && _roundEndIdleDiag++ < 3)
                {
                    Plugin.Log.LogInfo(
                        $"[回合结束] 本次检查无新事件（本地已处理序号={_lastRoundEndSeq} 对端序号={Session.RoundEndSeq}）");
                }
                return;
            }
            _lastRoundEndSeq = Session.RoundEndSeq;
            // 按序到达的比分应先写入，再让原版计算排名、执行负分保护和打开界面。
            ApplyScores();

            var gm = Singleton<GameManager>.Instance;
            if (gm == null)
            {
                return;
            }
            if (Singleton<SettingsManager>.Instance.matchType == SettingsManager.MatchType.HideAndSeek)
                RestoreHideWinners(gm);
            if (gm.gameState == GameManager.GameState.Menu)
            {
                Plugin.Log.LogInfo("[回合结束] 收到主机结算通知，客机已经在结算/菜单里，跳过");
                return;
            }

            if (Singleton<SettingsManager>.Instance.teamMatch)
            {
                // 组队胜者是计分行号。并列时保留两队，交由游戏决定加赛。
                gm.matchWinners.Clear();
                for (int team = 1; team <= 2; team++)
                    if ((Session.WinningTeams & (1 << (team - 1))) != 0) gm.matchWinners.Add(team);
            }
            if (Session.GoldenWinner >= 0 && PlayGoldenVictory(gm)) return;

            // 先把"这局在打"记下来，方便日志核对两边状态。
            int standing = -1;
            try
            {
                standing = gm.OpponentsLeftStandingNow();
            }
            catch { }
            Plugin.Log.LogInfo(
                $"[回合结束] 收到主机结算通知，客机跟着进结算（局状态={gm.gameState} 本地站立={standing}）");

            // 直接通过游戏的 GIFRecorder 读取 Moments.Recorder，保留本回合的最后一段画面。
            try
            {
                gm.PauseRecording();
                Plugin.Log.LogInfo($"[回放诊断] 客机暂停录制，缓存帧数={gm.gifRecorder?.recorder?.m_Frames?.Count ?? 0}");
            }
            catch (System.Exception exP)
            {
                Plugin.Log.LogWarning("[回放诊断] 暂停录制失败：" + exP.Message);
            }

            try
            {
                var m = typeof(GameManager).GetMethod(
                    "EndRound",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                if (m == null)
                {
                    Plugin.Log.LogWarning("[回合结束] 找不到 GameManager.EndRound，客机没法进结算");
                    return;
                }
                ApplyingRoundEnd = true;
                try { m.Invoke(gm, new object[] { true }); }
                finally { ApplyingRoundEnd = false; }
                Plugin.Log.LogInfo("[回合结束] 客机已执行 EndRound");
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[回合结束] 客机执行 EndRound 失败：" +
                    (ex.InnerException != null ? ex.InnerException.Message : ex.Message));
            }
        }

        internal static bool ApplyingRoundEnd;
        private int _lastScoreSeq;
        private int _scoreMissDiag;
        private float _scoreTimer;
        private readonly OnlineSession.ScoreEntry[] _scoreBuf = new OnlineSession.ScoreEntry[8];

        /// <summary>
        /// 主机：把比分播下去（4Hz，变化不大但要保证回合结算前一定到过）。
        ///
        /// 不做这条的话，客机的 matchScores 永远是 0 —— 它本地不做击杀判定，
        /// 结算界面那排胜利圆点一个都不会亮。
        /// </summary>
        private void SendScoresTick(bool final = false)
        {
            _scoreTimer -= Time.unscaledDeltaTime;
            if (!final && (_scoreTimer > 0f || _sealedScoreRound == Session.LoadedRound &&
                _sealedScoreGeneration == Session.Generation))
            {
                return;
            }
            _scoreTimer = 0.25f;

            var gm = Singleton<GameManager>.Instance;
            if (gm == null || gm.matchScores == null)
            {
                return;
            }
            if (!Session.WorldReady || gm.gameState == GameManager.GameState.Loading ||
                (!final && gm.gameState == GameManager.GameState.Menu)) return;
            byte crowns = CrownSync.HostMask(gm);
            int n = 0;
            foreach (var kv in gm.matchScores)
            {
                if (n >= _scoreBuf.Length)
                {
                    break;
                }
                _scoreBuf[n] = new OnlineSession.ScoreEntry
                {
                    Id = (byte)kv.Key,
                    Points = kv.Value.Points,
                    Suicides = kv.Value.Suicides,
                    TeamKills = kv.Value.TeamKills,
                    Total = kv.Value.Total,
                };
                // EndRound 前缀执行时原版尚未 PreventNegativeScores。只修正发送副本，
                // 遵循原版先抵消误伤、再抵消自杀的顺序，不改房主计分。
                if (final && Singleton<SettingsManager>.Instance.matchType == SettingsManager.MatchType.GoldenDisc)
                    _scoreBuf[n].Total = kv.Value.Points - kv.Value.Suicides - kv.Value.TeamKills;
                else if (final) _scoreBuf[n].FinalizeKills();
                n++;
            }
            if (n > 0)
            {
                Session.SendScores(_scoreBuf, n, crowns, final);
                if (final)
                {
                    _sealedScoreRound = Session.LoadedRound;
                    _sealedScoreGeneration = Session.Generation;
                    Plugin.Log.LogInfo($"[结算比分] 回合={Session.LoadedRound} 已排入可靠队列 行数={n}");
                }
            }
            if (final) return;
            // ★ 2.25.50：主机侧也重算一次王冠（客机那边 2.25.24 已有）。
            CrownSync.Apply(gm, crowns, false);
            TickGoldenCircleWatchHost(gm);
        }

        private int _sealedScoreRound = -1, _sealedScoreGeneration = -1;

        // ★ 2.25.55：主机侧金镖圈每秒极差采样（与客机侧同一套判据，独立字典避免串号）。
        private readonly Dictionary<int, float> _goldHostBucket = new Dictionary<int, float>();
        private readonly Dictionary<int, float> _goldHostMin = new Dictionary<int, float>();
        private readonly Dictionary<int, float> _goldHostMax = new Dictionary<int, float>();
        private readonly Dictionary<int, int> _goldHostDown = new Dictionary<int, int>();
        private readonly Dictionary<int, int> _goldHostLines = new Dictionary<int, int>();
        private readonly Dictionary<int, float> _goldHostPrev = new Dictionary<int, float>();
    }
}
