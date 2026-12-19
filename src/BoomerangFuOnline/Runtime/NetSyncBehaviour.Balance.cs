using System;
using System.Collections;
using System.Collections.Generic;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    public sealed partial class NetSyncBehaviour
    {
        private void HostAutoBalanceShield()
        {
            if (Session == null || !Session.Connected || Session.Role != NetRole.Host)
            {
                return;
            }
            var gm0 = Singleton<GameManager>.Instance;
            if (gm0 == null)
            {
                return;
            }
            // 换局（离开 Playing）就清「本回合已给」记录
            // ★ 2.20.5 诊断：把每一次"边界"和清空动作都打出来 ——
            //   5.4 第 2 条怀疑这个集合没被清（后面每局都不再给盾）；
            //   反过来，Paused 也算"离开 Playing"，会**中途清空**（可能就是"一次盾挡三次"）。
            if (gm0.gameState != _balanceLastState)
            {
                var prevState = _balanceLastState;
                _balanceLastState = gm0.gameState;
                bool cleared = false;
                if (gm0.gameState != GameManager.GameState.Playing)
                {
                    _balanceGiven.Clear();
                    cleared = true;
                }
                Plugin.Log.LogInfo(
                    $"[平衡诊断] 回合边界 {prevState} → {gm0.gameState} 清空_balanceGiven={cleared}");
            }
            if (Time.realtimeSinceStartup < _balanceNextAt)
            {
                return;
            }
            _balanceNextAt = Time.realtimeSinceStartup + 0.5f;
            try
            {
                if (gm0.gameState != GameManager.GameState.Playing)
                {
                    return;
                }
                var proxy = FindPlayer(gm0, Session.RemotePlayerId);
                if (proxy == null)
                {
                    return;
                }
                LogBalanceDiag(gm0, proxy);   // ★ 2.20.5 诊断：只写日志，不参与下面任何判定
            }
            catch { }
        }

        /// <summary>
        /// 2.20.5：5.4 第 1 条要求的五件套，外加判定链上的原始数值（第 3、6 条）。
        ///
        /// 只读不写：不修改代理、不修改比分、不修改 _balanceGiven。
        /// 判定链：autoBalance(设置) → IsALosingPlayer(比分差 ≥ 4) → powerupHistory.Count &lt; 3
        ///         → 本回合没给过 → 代理当前没有盾。
        /// 任何一条为 false，这一行就能看出是哪一条。
        /// </summary>
        private static void LogBalanceDiag(GameManager gm, Player proxy)
        {
            try
            {
                bool autoBalance = false;
                try
                {
                    autoBalance = Singleton<SettingsManager>.Instance.MatchSettings.autoBalance;
                }
                catch { }

                int score = -1;
                int maxScore = -1;
                try
                {
                    int key = Singleton<SettingsManager>.Instance.teamMatch ? proxy.team : proxy.playerID;
                    MatchScore ms;
                    if (gm.matchScores != null && gm.matchScores.TryGetValue(key, out ms))
                    {
                        score = ms.Total;
                    }
                    if (gm.matchScores != null)
                    {
                        foreach (var kv in gm.matchScores)
                        {
                            if (kv.Value.Total > maxScore)
                            {
                                maxScore = kv.Value.Total;
                            }
                        }
                    }
                }
                catch { }

                bool eligible = false;
                string err = string.Empty;
                try
                {
                    eligible = proxy.IsPlayerElligibleForAutobalanceShield();
                }
                catch (System.Exception ex)
                {
                    err = " eligible异常=" + ex.GetType().Name + ":" + ex.Message;
                }

                Plugin.Log.LogInfo(
                    $"[平衡诊断] state={gm.gameState} proxy#{proxy.playerID} actor={proxy.actorState} " +
                    $"shield={proxy.IsShielded} hits={proxy.shieldHitsLeft} " +
                    $"eligible={eligible}{err} autoBalance={autoBalance} " +
                    $"score={score}(max={maxScore}) given={_balanceGiven.Contains(proxy.playerID)} " +
                    $"hist={proxy.powerupHistory.Count} powerup={proxy.activePowerup}");
            }
            catch { }
        }



        private void ApplyLocalRetrievePose(int id)
        {
            try
            {
                if (Session.Role != NetRole.Client)
                {
                    return;
                }
                var gm = Singleton<GameManager>.Instance;
                if (gm == null || gm.gameState != GameManager.GameState.Playing)
                {
                    return;
                }
                var local = FindPlayer(gm, id);
                if (local == null || local.character == null)
                {
                    return;
                }
                var input = local.GetComponent<PlayerInput>();
                bool retrieving = WantRemoteRetrieve(local, input);
                if (retrieving)
                {
                    local.velocity = Vector2.zero;
                    local.character.anim.SetBool("IsRetrieving", true);
                    if (local.IsAiming)
                    {
                        local.IsAiming = false;
                        local.aimTimer = 0f;
                        local.aimPower = 0f;
                    }
                    _locals[id].Retrieving = true;
                }
                else if (_locals[id].Retrieving)
                {
                    local.character.anim.SetBool("IsRetrieving", false);
                    _locals[id].Retrieving = false;
                }
            }
            catch { }
        }

        private void LateUpdate()
        {
            if (SuspendLoop)
            {
                return;
            }
            if (Session == null || !Session.Connected)
            {
                return;
            }

            // 原版动作已处理完，本帧发出输入和结果，避免快照提前确认尚未读取的按键。
            for (int id = 0; id < Session.LocalCount; id++) SendLocalInputOnce(id);
            if (Session.Role == NetRole.Host) SendSnapshotIfDue();

            // ★ 2.16.5：客机本机的「召回姿势」—— 原版遥控/召回时人是站着不动、举手姿势，
            // 而我们的客机本机 retrieveCharge 恒为 0（本地没有镖），原版那套表现不会自己出。
            // 放在 LateUpdate 里写，才能压过 Player.Update 里每帧的 SetBool(IsRetrieving,false)。
            for (int id = 0; id < Session.LocalCount; id++) ApplyLocalRetrievePose(id);

            bool afterSync = ScenarioCheck.Late || ScenarioCheck.Water || ScenarioCheck.GoldLoss || ScenarioCheck.Golden || ScenarioCheck.Team || ScenarioCheck.HidePlay;
            if (!afterSync || Session.Role == NetRole.Host) ScenarioCheck.Tick(Session);
            if (Session.Role == NetRole.Host)
            {
                CorrectRemotePlayerPos();
                if (Application.isBatchMode) ObstacleSync.ApplyBeforeRender(Session);
                return;
            }
            if (Session.Role != NetRole.Client)
            {
                return;
            }
            ApplyRemoteInterpolated();

            // 自己也要向主机权威位置收敛（放在最后，覆盖本帧的本地积分结果）
            for (int id = 0; id < Session.LocalCount; id++) ConvergeSelfToAuthority(id);
            ApplyGoldenState();
            ApplyReviveProgress();
            ApplyHidePhase();
            if (afterSync) ScenarioCheck.Tick(Session);

            JumpTrailTick();
            FrameRateDiag();

            // 批处理没有常规相机回调，必须逐帧推进机关。离屏抓图也会触发
            // OnPreCull，ApplyBeforeRender 内部按帧去重。普通窗口仍保持原渲染时序。
            if (Application.isBatchMode) ObstacleSync.ApplyBeforeRender(Session);
        }

        private void Start()
        {
            // 渲染前最后一刻应用障碍物位置。这是整帧最后一个能改 Transform 的时机，
            // 挂在 LateUpdate 会被 Animator（它在 LateUpdate 之后求值）覆盖回去。
            Camera.onPreCull += OnPreCull;
        }

        private void OnDestroy()
        {
            Camera.onPreCull -= OnPreCull;
        }

        private void OnPreCull(Camera cam)
        {
            if (SuspendLoop)
            {
                return;
            }
            if (Session != null && Session.Connected)
            {
                ObstacleSync.ApplyBeforeRender(Session);
            }
        }

        // ───────────────────────── 快照回放（客机） ─────────────────────────

        /// <summary>复活摆位之后，这段时间内不要再用回放缓冲覆盖自己的位置。</summary>


        /// <summary>
        /// 代理的复活豁免：playerID → 豁免截止时间。
        ///
        /// 之前这一段只给了自己（_selfSnapIgnoreUntil），代理完全没享受 ——
        /// ApplyRespawnPos 的注释写着"代理也一样"，但代码里没有任何地方读它。
        /// 结果：主机下发复活点、客机把代理摆过去之后，下一帧回放缓冲里还是
        /// "落水前"的那几帧，又把代理拽回水花点 ——
        /// 看起来就是"复活到点之后又多跳一下"，紧接着还会再跳回复活点。
        /// </summary>
        private readonly Dictionary<int, float> _proxySnapIgnoreUntil = new Dictionary<int, float>();

        /// <summary>
        /// 复活后把可见性恢复回来。
        ///
        /// character.IsVisible 只有原生 SpawnIn 协程会把它设回 true。
        /// 客机代理如果本地命数已经判成 0，就不会走 RespawnPlayer → 没人恢复它，
        /// 于是人看不见、但尾气（独立粒子）和碰撞体还在 —— 就是"幽灵"。
        /// </summary>
        /// <summary>复活等待：playerID → 开始等主机复活点的时间（超时就按快照直接复活）。</summary>
        private readonly Dictionary<int, float> _reviveHoldUntil = new Dictionary<int, float>();

        /// <summary>上次按哪个胜利局数重建过结算圆点（-1 = 还没建过）。</summary>
        private int _lastScorePointGoal = -1;

        /// <summary>本体道具同步日志的计数（限流用）。</summary>
        private int _selfPowerLog;

        /// <summary>主机侧：每个玩家捡起道具的累计次数（随快照下发）。</summary>
        private static readonly Dictionary<int, byte> _powerupPickSeq = new Dictionary<int, byte>();
        /// <summary>客机侧：上次看到的代理拾取计数。</summary>
        private readonly Dictionary<int, byte> _lastProxyPick = new Dictionary<int, byte>();

        /// <summary>主机：某人又捡了一次道具（由 StartPowerup 的 Postfix 调）。</summary>
        internal static void BumpPowerupPick(int playerId)
        {
            _powerupPickSeq.TryGetValue(playerId, out byte cur);
            _powerupPickSeq[playerId] = (byte)(cur + 1);
        }

        /// <summary>主机：取某人当前拾取计数（没捡过就是 0）。</summary>
        internal static byte PowerupPickOf(int playerId)
        {
            return _powerupPickSeq.TryGetValue(playerId, out byte cur) ? cur : (byte)0;
        }

        /// <summary>代理头顶道具提示去抖：上次提示的掩码与时间。</summary>
        private readonly Dictionary<int, int> _lastShownPowerMask = new Dictionary<int, int>();
        private readonly Dictionary<int, float> _lastShownPowerAt = new Dictionary<int, float>();

        // ── 帧率探针（临时，查"主机冲刺时客机掉帧"）──
        private float _fpsNext = -1f;
        private float _fpsFrames;
        private float _fpsSpanStart = -1f;

        /// <summary>
        /// 客机每 2 秒报一次实际渲染帧率、timeScale 和"代理是否在冲刺"。
        /// 主机按 J 猛冲时客机掉帧，先要分清是"真的掉帧"还是"慢动作/时间缩放"。
        /// </summary>
        private void FrameRateDiag()
        {
            if (Session == null || Session.Role != NetRole.Client)
            {
                return;
            }
            float now = Time.realtimeSinceStartup;
            if (_fpsSpanStart < 0f)
            {
                _fpsSpanStart = now;
                _fpsNext = now + 2f;
                _fpsFrames = 0f;
                return;
            }
            _fpsFrames += 1f;
            if (now < _fpsNext)
            {
                return;
            }
            float span = now - _fpsSpanStart;
            string dashText = "-";
            try
            {
                foreach (var kv in _remoteSources)
                {
                    var t = kv.Value != null ? kv.Value.Target : null;
                    if (t != null && t.IsDashing)
                    {
                        dashText = "代理在冲刺";
                        break;
                    }
                }
            }
            catch { }
            Diag.Log(
                $"[帧率诊断] 客机 fps≈{(_fpsFrames / Mathf.Max(0.01f, span)):F1}" +
                $" timeScale={Time.timeScale:F2} 帧{dashText} 快照={Session.SnapshotSeq} 缓冲={_snaps.Count}" +
                $" 本机角色={LocalCharName()} 代理数={_remoteSources.Count}");
            _fpsSpanStart = now;
            _fpsNext = now + 2f;
            _fpsFrames = 0f;
        }

        /// <summary>位置回读探针的打印计数（临时诊断）。</summary>
        private int _posProbe;
    }
}
