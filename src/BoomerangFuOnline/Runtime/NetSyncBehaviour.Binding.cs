using System;
using System.Collections;
using System.Collections.Generic;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    public sealed partial class NetSyncBehaviour
    {
        // ───────────────────────── 远端输入 ─────────────────────────

        /// <summary>
        /// 判断一个 Bot 对象是不是"可以用来当远端玩家"的那一份。
        ///
        /// 客机的 CleanUpPlayers 留下过同 playerID 的幽灵对象，停在待机区。
        /// 之前两个都会被接管、字典被后者覆盖，结果网络位置全写到幽灵身上，
        /// 真正该动的角色一动不动（日志里 [远端回放] 差 1400 就是这么来的）。
        /// </summary>
        private static bool IsUsableRemote(Player p)
        {
            if (p == null || p.gameObject == null)
            {
                return false;
            }
            if (!p.gameObject.activeInHierarchy)
            {
                return false;
            }
            var pos = p.transform.position;
            // 1000 一带是游戏停放"未启用对象"的区域，关卡坐标到不了这里
            if (pos.x > 900f || pos.y > 900f)
            {
                return false;
            }
            return true;
        }

        /// <summary>把局里还没接管的 Bot 改造成远端玩家（开局后也会生效）。</summary>
        private void EnsureRemoteBound()
        {
            var gm = Singleton<GameManager>.Instance;
            if (gm == null || gm.players == null)
            {
                return;
            }
            for (int i = 0; i < gm.players.Count; i++)
            {
                var p = gm.players[i];
                if (p == null || Session.IsLocal(p.playerID) || p.playerType != PlayerType.Bot ||
                    Session.HostCpu(p.playerID) || Session.Role == NetRole.Host && Session.SeatNumber(p.playerID) == 0)
                {
                    continue;
                }

                if (!IsUsableRemote(p))
                {
                    // 幽灵对象：位置在待机区或者根本没激活，不要接管
                    continue;
                }

                if (_remoteSources.TryGetValue(p.playerID, out var existing)
                    && existing != null && existing.Target == p
                    && IsUsableRemote(existing.Target))
                {
                    continue;
                }

                var source = RemoteInputSource.Attach(p);
                _remoteSources[p.playerID] = source;
                Plugin.Log.LogInfo(
                    $"接管 Bot 槽 playerID={p.playerID} 作为远端玩家（{p.name} @ {p.transform.position}）");
            }
        }

        private GameManager.GameState _lastGameState = GameManager.GameState.Menu;
        private float _nameTagDueAt = -1f;
        private bool _nameTagShown;

        /// <summary>
        /// 开局那一刻给场上每个玩家头顶显示自己的编号，约 2 秒。
        ///
        /// 原版只在 GameManager.SpawnPlayer 里给 Bot 类型显示一次（duration=0 = 常驻），
        /// 真人根本不显示。联机时"我是 P 几"是分辨对手的唯一标识，
        /// 所以两边都在进 Playing 的第一帧给所有人补一次，2 秒后自动消失（跟原版 Bot 的观感一致）。
        /// </summary>
        private void TickNameTags()
        {
            var gm = Singleton<GameManager>.Instance;
            if (gm == null || gm.players == null)
            {
                return;
            }
            var now = gm.gameState;
            bool inPlaying = now == GameManager.GameState.Playing;
            if (!inPlaying)
            {
                _hsDumped = false;   // 2.24.9：换局允许重新 dump 一次
            }
            if (!inPlaying)
            {
                // 离开对局就复位，下一次开局才会再显示一次
                _nameTagShown = false;
                _nameTagDueAt = -1f;
                _lastGameState = now;
                return;
            }
            if (_lastGameState != GameManager.GameState.Playing)
            {
                // 刚进 Playing：等 0.5 秒再显示。
                // 出生动画/GetReady 还没走完时 ShowAlert 会被 actorState 检查挡掉，
                // 这就是"有时候什么都不显示"的来历。
                _nameTagDueAt = Time.realtimeSinceStartup + 0.5f;
                _nameTagShown = false;
            }
            _lastGameState = now;

            if (_nameTagShown || _nameTagDueAt < 0f || Time.realtimeSinceStartup < _nameTagDueAt)
            {
                return;
            }
            _nameTagShown = true;

            bool hideSeekMode = false;
            try
            {
                var smTag = Singleton<SettingsManager>.Instance;
                hideSeekMode = smTag != null && smTag.matchType == SettingsManager.MatchType.HideAndSeek;
            }
            catch { }
            if (hideSeekMode)
            {
                Plugin.Log.LogInfo("[名牌] 捉迷藏：本局不显示玩家编号（避免躲藏者露馅）");
                return;
            }

            int shown = 0;
            for (int i = 0; i < gm.players.Count; i++)
            {
                var p = gm.players[i];
                if (p == null || p.alertBar == null || p.actorState != Actor.ActorState.Alive)
                {
                    continue;
                }
                try
                {
                    Patches.AlertBarNamePatch.ShowFor(p.alertBar, 2f);
                    shown++;
                }
                catch { }
            }
            Plugin.Log.LogInfo($"[名牌] 本局开局给 {shown} 个玩家显示编号（2 秒，只此一次）");
        }

        /// <summary>每个代理上一帧的 actorState（用来识别"落水/死亡 → 复活"那一刻）。</summary>
        private readonly Dictionary<int, Actor.ActorState> _proxyState =
            new Dictionary<int, Actor.ActorState>();

        private int _teleportLog;
        private int _lastMatchQuitSeq;

        /// <summary>客机：主机退出了比赛，这边也得回菜单（否则 gameState 会一直停在 Playing）。</summary>
        private bool ApplyMatchQuit()
        {
            if (!QuitPending) return false;
            var gm = Singleton<GameManager>.Instance;
            var ui = Singleton<UIManager>.Instance;
            if (!gm || !ui || !ui.GetMenu(UIMenuBase.MenuType.Main)) return true;
            int seq = Session.MatchQuitSeq;
            try
            {
                var cur = ui.GetCurrentMenu();
                Plugin.Log.LogInfo($"[退出比赛] 收到主机退出通知 序号={seq} 局状态={gm.gameState} 当前菜单={cur?.MenuID} 加载={Session.LoadingRound} 就绪={Session.LoadedRound}");
                if (gm.gameState == GameManager.GameState.Menu && cur && cur.MenuID == UIMenuBase.MenuType.Main)
                    Plugin.Instance.ResetMatchState();
                else
                    ui.QuitMatch();
                _lastMatchQuitSeq = seq;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("[退出比赛] 客机退出失败：" + ex.Message);
            }
            return true;
        }

        internal bool QuitPending => Session.Role == NetRole.Client && Session.MatchQuitSeq != _lastMatchQuitSeq;

        internal void ClearResults()
        {
            _victoryAwards = null;
            _matchEnded = false;
            _matchEndedAt = _matchEndForcedAt = 0f;
            _lastRoundEndSeq = Session?.RoundEndSeq ?? 0;
        }

        private int _lastRoundEndSeq;

        /// <summary>
        /// 客机：主机那边回合结束了，这边也得进结算界面。
        ///
        /// 为什么不能指望客机自己判出来：回合结束条件是 OpponentsLeftStandingNow() &lt;= 1，
        /// 而客机的代理（代表主机）在死亡期间会被快照从 Falling 拉回 Alive
        /// （"落水两条路径"那个老问题，第 6 章已定案不再动它），于是客机眼里始终
        /// "还有两个人站着"，哪怕主机三条命早打完了 —— 实测主机进了结算、客机还在场上。
        ///
        /// 判定权归主机：主机 EndRound 时发一条通知，客机照原样调一遍 EndRound
        /// （原生方法，结算界面/比分/时间缩放都由它自己做），不重写任何表现。
        ///
        /// 客机如果自己也判出来了（正常命数模式下的多数情况），收到通知时
        /// gameState 已经是 Menu，这里直接跳过，不会重复弹结算。
        /// </summary>
        private int _lastBoomSeq;
    }
}
