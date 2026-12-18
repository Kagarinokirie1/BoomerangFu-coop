using System;
using System.Collections;
using System.Collections.Generic;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    public sealed partial class NetSyncBehaviour
    {
        /// <summary>主机：每秒汇总一次每个「拿着金镖的人」脚下圈的 fill 极差（含主机自己）。</summary>
        private void TickGoldenCircleWatchHost(GameManager gm)
        {
            try
            {
                var smH = Singleton<SettingsManager>.Instance;
                if (gm == null || smH == null)
                {
                    return;
                }
                if (smH.matchType != SettingsManager.MatchType.GoldenDisc || gm.players == null)
                {
                    return;
                }
                const System.Reflection.BindingFlags FH = System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
                for (int i = 0; i < gm.players.Count; i++)
                {
                    var ph = gm.players[i];
                    if (ph == null || ph.HasGoldenDisc == Player.HoldingGoldenDisc.No)
                    {
                        continue;
                    }
                    int pidH = ph.playerID;
                    UnityEngine.UI.Image imgH;
                    if (!_goldenClockCache.TryGetValue(pidH, out imgH) || imgH == null)
                    {
                        var fH = typeof(Player).GetField("goldenTimeUIClock", FH);
                        imgH = fH != null ? fH.GetValue(ph) as UnityEngine.UI.Image : null;
                        _goldenClockCache[pidH] = imgH;
                    }
                    if (imgH == null)
                    {
                        continue;
                    }
                    float fillH = imgH.fillAmount;
                    float bucketH;
                    if (!_goldHostBucket.TryGetValue(pidH, out bucketH) || bucketH <= 0f)
                    {
                        _goldHostBucket[pidH] = 1f;
                        _goldHostMin[pidH] = fillH;
                        _goldHostMax[pidH] = fillH;
                        _goldHostDown[pidH] = 0;
                    }
                    else
                    {
                        _goldHostBucket[pidH] = bucketH - 0.25f;
                        if (fillH < _goldHostMin[pidH]) { _goldHostMin[pidH] = fillH; }
                        if (fillH > _goldHostMax[pidH]) { _goldHostMax[pidH] = fillH; }
                        float prevH;
                        if (_goldHostPrev.TryGetValue(pidH, out prevH) && fillH < prevH - 0.002f)
                        {
                            int dnH;
                            _goldHostDown.TryGetValue(pidH, out dnH);
                            _goldHostDown[pidH] = dnH + 1;
                        }
                        if (_goldHostBucket[pidH] <= 0f)
                        {
                            int lnH;
                            _goldHostLines.TryGetValue(pidH, out lnH);
                            if (lnH < 25)
                            {
                                _goldHostLines[pidH] = lnH + 1;
                                var sbH = new System.Text.StringBuilder("[金镖圈秒采样-主机] #");
                                sbH.Append(pidH);
                                sbH.Append(" 填min=").Append(_goldHostMin[pidH].ToString("F3"));
                                sbH.Append(" max=").Append(_goldHostMax[pidH].ToString("F3"));
                                sbH.Append(" 倒退=").Append(_goldHostDown[pidH]);
                                sbH.Append(" 蓄时=").Append(ph.goldenHoldTime.ToString("F2"));
                                sbH.Append(" 目标=").Append(gm.goldenGoalScore.ToString("F2"));
                                Plugin.Log.LogInfo(sbH.ToString());
                            }
                        }
                    }
                    _goldHostPrev[pidH] = fillH;
                }
            }
            catch { }
        }

        /// <summary>
        /// 2.25.69：调 `StartPowerup` 但**不污染 `powerupHistory`**。
        ///
        /// 我们为了画「颠倒」的脚下计时圈，会在客机上补调一次
        /// `StartPowerup(PowerupType.ReverseInputs)`（本体与代理各一处）。
        /// 而 `StartPowerup` 内部会 `powerupHistory.Add(...)` 并按 3 个上限顶掉最早的 ——
        /// 客机的掩码下一帧会被快照抄回主机值，但 `powerupHistory` 的顺序就留歪了。
        /// 顺序歪了会直接影响「下一次拾取顶掉谁」，进而影响镖上挂的道具位、显现成「镖消失」。
        /// 这里只借用它的副作用（计时圈/UI），历史原样还回去。
        /// </summary>
        private static void StartPowerupKeepHistory(Player pl, PowerupType type)
        {
            if (pl == null)
            {
                return;
            }
            System.Collections.Generic.List<PowerupType> backup = null;
            try
            {
                if (pl.powerupHistory != null)
                {
                    backup = new System.Collections.Generic.List<PowerupType>(pl.powerupHistory);
                }
            }
            catch { }
            try
            {
                pl.StartPowerup(type);
            }
            catch { }
            try
            {
                if (backup != null && pl.powerupHistory != null)
                {
                    pl.powerupHistory.Clear();
                    pl.powerupHistory.AddRange(backup);
                }
            }
            catch { }
        }

        private int _dashSyncDiag;



        // ★ 2.25.52：金镖计时圈「抽搐」的第二步取证 —— 直接采样那个圈的运行时状态。
        // 2.25.51 已经证明 Player.HasGoldenDisc 只翻转了两次（不是状态在抖），
        // 那就只剩两种可能：圈的 Canvas 被反复开关，或 fillAmount 在来回跳。
        private readonly Dictionary<int, float> _goldenUiSampleAt = new Dictionary<int, float>();
        private readonly Dictionary<int, int> _goldenUiSampleCount = new Dictionary<int, int>();

        private readonly Dictionary<int, UnityEngine.UI.Image> _goldenClockCache = new Dictionary<int, UnityEngine.UI.Image>();
        private readonly Dictionary<int, float> _goldenFillPrev = new Dictionary<int, float>();
        private readonly Dictionary<int, float> _goldenHoldPrev = new Dictionary<int, float>();
        private readonly Dictionary<int, int> _goldenJitterCount = new Dictionary<int, int>();
        private readonly Dictionary<int, int> _goldenJitterLogged = new Dictionary<int, int>();

        // ★ 2.25.55：每秒汇总一次（最小值 / 最大值 / 倒退次数）。
        // 逐帧检测没抓到任何倒退、4Hz 采样又看着平滑，说明抖动可能只出现在
        // 某个特定时段（接近目标分、被撞、换手之后）。这里把整秒的极差记下来，
        // 抖动再快也躲不过 min/max 的差距。
        private readonly Dictionary<int, float> _goldenSecBucket = new Dictionary<int, float>();
        private readonly Dictionary<int, float> _goldenSecMin = new Dictionary<int, float>();
        private readonly Dictionary<int, float> _goldenSecMax = new Dictionary<int, float>();
        private readonly Dictionary<int, int> _goldenSecDown = new Dictionary<int, int>();
        private readonly Dictionary<int, int> _goldenSecLines = new Dictionary<int, int>();

        /// <summary>客机：抄主机的比分（id 要做镜像，那是主机视角的槽位）。</summary>
        private void ApplyScores()
        {
            if (!Session.WorldReady || Session.ScoreSeq == _lastScoreSeq || Session.PeerScoreCount <= 0)
            {
                return;
            }
            var gm = Singleton<GameManager>.Instance;
            if (gm == null || gm.matchScores == null || gm.players == null || gm.players.Count == 0 ||
                gm.gameState == GameManager.GameState.Loading) return;
            _lastScoreSeq = Session.ScoreSeq;
            for (int i = 0; i < Session.PeerScoreCount; i++)
            {
                var e = Session.PeerScores[i];
                bool teamRows = false;
                try
                {
                    var smRows = Singleton<SettingsManager>.Instance;
                    teamRows = smRows != null && smRows.teamMatch;
                }
                catch
                {
                    teamRows = false;
                }

                int localId = -1;
                if (teamRows)
                {
                    localId = e.Id;   // 1=红队 2=蓝队，和主机 matchScores 的键一致
                }
                else
                {
                    for (int k = 0; k < gm.players.Count; k++)
                    {
                        var pp = gm.players[k];
                        if (pp == null)
                        {
                            continue;
                        }
                        if (SlotMap.Unmirror(pp.playerID) == e.Id)
                        {
                            localId = pp.playerID;
                            break;
                        }
                    }
                }
                if (localId < 0)
                {
                    if (_scoreMissDiag++ < 8)
                    {
                        Plugin.Log.LogWarning(
                            $"[分数同步] 主机槽 {e.Id}（{e.Points}分）找不到对应本地玩家，" +
                            $"本端 localSlot={Session.LocalPlayerId} 我的槽={SlotMap.MySlotInHostView} " +
                            $"人数={SlotMap.PlayerCount}");
                    }
                    continue;
                }
                if (!gm.matchScores.TryGetValue(localId, out var ms) || ms == null)
                {
                    ms = new MatchScore();
                    gm.matchScores[localId] = ms;
                    Plugin.Log.LogWarning(
                        teamRows
                            ? $"[分数同步] 本地没有队伍行 {localId}，补建"
                            : $"[分数同步] 本地没有槽 {localId} 的分数行，补建");
                }
                if (ms.Points != e.Points || ms.Suicides != e.Suicides ||
                    ms.TeamKills != e.TeamKills || ms.Total != e.Total)
                {
                    ms.Points = e.Points;
                    ms.Suicides = e.Suicides;
                    ms.TeamKills = e.TeamKills;
                    ms.Total = e.Total;
                }
            }

            CrownSync.Apply(gm, Session.CrownSlots, true);
        }
    }
}
