using System;
using System.Collections;
using System.Collections.Generic;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    public sealed partial class NetSyncBehaviour
    {
        private int _lastInputSeq = -1;

        /// <summary>2.15.7 诊断：读冲刺剩余时间（Actor 上两个 protected 字段）。</summary>
        private static string DashTimerText(Actor a)
        {
            try
            {
                var fd = typeof(Actor).GetField("dashTimer",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                var fc = typeof(Actor).GetField("dashCooldownTimer",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                float t = fd != null ? (float)fd.GetValue(a) : -1f;
                float c = fc != null ? (float)fc.GetValue(a) : -1f;
                return t.ToString("F2") + "/" + c.ToString("F2");
            }
            catch { return "?"; }
        }

        private static float _holdDiagAt;

        private int _polledFrame = -1;

        internal void PrepareRemoteInput(Player player)
        {
            if (SuspendLoop || Session == null || !Session.Connected) return;
            // 第一位代理读取前收一次包，不在每个槽重复轮询或推进网络计时器。
            if (Session.Role == NetRole.Host && _polledFrame != Time.frameCount)
            {
                _polledFrame = Time.frameCount;
                Session.PumpQuick();
            }
            int slot = player.playerID;
            if (!Session.Connected || !_remoteSources.TryGetValue(slot, out var source) ||
                !source || source.Target != player || !source.isActiveAndEnabled) return;
            // 输入队列按序号去重，每个玩家只在原版真正读取时消费自己的帧。
            if (Session.TryGetPeerInput(slot, out var frame, out _))
            {
                source.Push(frame);
                if (ScenarioCheck.Seats && Session.Role == NetRole.Host &&
                    (frame.Move.sqrMagnitude > 0 || frame.Dash || frame.Attack || frame.Throw))
                    Plugin.Log.LogInfo($"[同屏动作] 槽={slot} 方向={frame.Move.x:F0} 冲刺={frame.Dash} 挥刀={frame.Attack} 松键={frame.Throw}");
                if (ScenarioCheck.AwardTest != "" && Session.Role == NetRole.Host && frame.Move.sqrMagnitude > 0.01f && !frame.Dash)
                    Plugin.Log.LogInfo($"[重开移动] 回合={Session.LoadedRound} 槽={slot}");
                if (frame.Attack || frame.Throw || frame.Dash) _actionFrame = Time.frameCount;
            }
            source.ApplyBeforeRead();
        }

        // ───────────────────────── 本地发送 ─────────────────────────

        /// <summary>客机侧箭头看门狗限流（2.7.1）。</summary>
        private static float _aimWatchAt;

        private sealed class LocalState
        {
            internal InputDispatch Dispatch;
            internal bool Attack, Dash, Throw, Retrieving;
            internal Vector2 DashMove;
            internal int Frame = -1;
            internal float Charge, IgnoreUntil, DashUntil, AlignUntil;
            internal InterpolatedTransform Interp;
        }

        private readonly LocalState[] _locals = Array.ConvertAll(new byte[SlotMap.MaxSlots], _ => new LocalState());
        private void ResetLocals()
        {
            for (int i = 0; i < _locals.Length; i++) _locals[i] = new LocalState();
        }

        internal void CaptureRelease(int id) => _locals[id].Throw = true;

        private bool WantRemoteRetrieve(Player local, PlayerInput input)
        {
            try
            {
                if (local == null || input == null || Session == null || !Session.Connected)
                {
                    return false;
                }
                if (local.IsAiming || !input.inputThrowHeld)
                {
                    return false;
                }
                if (!Singleton<SettingsManager>.Instance.MatchSettings.canRetrieveDiscs &&
                    !local.activePowerup.HasPowerup(PowerupType.ControlledDisc)) return false;
                if (local.thrownDiscs != null && local.thrownDiscs.Count > 0)
                {
                    return false;
                }
                for (int i = 0; i < Session.PeerDiscCount; i++)
                {
                    var st = Session.PeerDiscs[i];
                    if ((st.Visible & 1) != 0 && st.OwnerId == SlotMap.Unmirror(local.playerID))
                    {
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }



        internal void SendLocalInputOnce(int id)
        {
            // LateUpdate 在本地输入没有运行时兜底。定时器、投掷松键和历史队列一帧只推进一次。
            if (SuspendLoop || _locals[id].Frame == Time.frameCount) return;
            _locals[id].Frame = Time.frameCount;
            var gm0 = Singleton<GameManager>.Instance;
            if (gm0 != null)
            {
                var local0 = FindPlayer(gm0, id);
                var input0 = local0 != null ? local0.GetComponent<PlayerInput>() : null;
                if (input0 != null)
                {
                    if (input0.inputAttack) _locals[id].Attack = true;
                    // 2.13.8：瞬移吃掉的那次冲刺不要再锁存，否则主机的代理会自己冲一下
                    if (input0.inputDash && Time.realtimeSinceStartup >= Patches.ClientTeleportPatch.SuppressDashUntil[id])
                    {
                        _locals[id].Dash = true;
                        _locals[id].DashMove = input0.inputMove;
                    }
                    if (input0.inputThrow) _locals[id].Throw = true;

                    // （2.19.0 清理：按住 L 的位置/速度诊断已删除，问题已在 2.16.4/2.16.5 收口）


                    // ★ 2.9.10：接回飞镖那一刻要结束瞄准，否则人一直举着走不动。
                    //
                    // Player.Aim() 接回镖时只做 retrieveCharge = 0f + 作废按键，**没有 StopAiming**，
                    // 而 Actor.GetMoveSpeed() 里有 if (IsAiming) num = aimSpeed —— 速度被压成瞄准速度，
                    // 表现就是"镖回来了、人卡在原地只能慢慢挪"。原版是接回镖即解除召回动作、能正常走路。
                    // 这里检测 retrieveCharge 的下降沿（>0 → 0）来触发一次 StopAiming：
                    // 只清瞄准状态，不动按键（inputThrowIsBlocked 仍然保持，所以还是必须松手才能再扔）。
                    if (_locals[id].Charge > 0f && local0.retrieveCharge <= 0f)
                    {
                        try
                        {
                            local0.StopAiming();
                            if (_retrieveEndDiag++ < 10)
                            {
                                Plugin.Log.LogInfo(
                                    $"[瞄准同步] 接回飞镖 → StopAiming（解除召回动作，恢复走路）" +
                                    $" HasDiscs={local0.HasDiscs}");
                            }
                        }
                        catch { }
                    }
                    _locals[id].Charge = local0.retrieveCharge;

                }
            }

            SendLocalInput(id);
        }

        private void SendLocalInput(int id)
        {
            var gm = Singleton<GameManager>.Instance;
            if (gm == null)
            {
                return;
            }
            var local = FindPlayer(gm, id);
            if (local == null)
            {
                return;
            }
            var input = local.GetComponent<PlayerInput>();
            if (input == null)
            {
                return;
            }
            // 避免普通移动时每个输入包都反射读取控制器、遍历所有玩家并写盘。
            if (Diag.On && (input.inputMove.sqrMagnitude > 0.01f || _selfInputDiag++ % 120 == 0))
            {
                var rwc = local.GetComponent<RewiredController>();
                string rewiredId = "?";
                try
                {
                    var fld = typeof(RewiredController).GetField("rewiredPlayer",
                        System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance);
                    var rp = fld != null ? fld.GetValue(rwc) : null;
                    if (rp != null)
                    {
                        var idProp = rp.GetType().GetProperty("id");
                        rewiredId = idProp != null ? idProp.GetValue(rp)?.ToString() : "无id";
                    }

                    // ★ 2.9.3：按键明明按了、inputThrowHeld 却一直是 false —— 这条把 Rewired 的真实状态打出来。
                    // 原版 RewiredController.cs:47 是 playerInput.inputThrowHeld = rewiredPlayer.GetButton(4)，
                    // 所以要么 rewiredPlayer 是 null，要么它不是一个"在玩"的玩家，要么 GetButton(4) 真为 false。
                    string btn4 = "?";
                    if (rp != null)
                    {
                        var gb = rp.GetType().GetMethod("GetButton", new[] { typeof(int) });
                        if (gb != null)
                        {
                            btn4 = gb.Invoke(rp, new object[] { 4 })?.ToString() ?? "null";
                        }
                    }
                    string ready = "?";
                    string playerCount = "?";
                    try
                    {
                        ready = Rewired.ReInput.isReady ? "是" : "否";
                        playerCount = Rewired.ReInput.players.playerCount.ToString();
                    }
                    catch (System.Exception exRe)
                    {
                        playerCount = "读失败:" + exRe.GetType().Name;
                    }
                    Plugin.Log.LogInfo(
                        $"[按键诊断] ReInput.isReady={ready} 玩家数={playerCount} " +
                        $"rewiredPlayer={(rp == null ? "null" : "有")} GetButton(4)={btn4} " +
                        $"Unity焦点={UnityEngine.Application.isFocused} rwc.enabled={(rwc != null && rwc.enabled)}");
                }
                catch { }

                // 把所有玩家都列出来：playerID / 输入 / 是否 Bot / 位置。
                // 之前只看 FindPlayer(LocalPlayerId) 那一个，很可能拿到的是别的对象
                // （客机明明能走，却读出来 inputMove=0，说明读的对象不对）。
                var allSb = new System.Text.StringBuilder("[玩家全览] " + Session.Role);
                for (int pi = 0; pi < gm.players.Count; pi++)
                {
                    var pp = gm.players[pi];
                    if (pp == null)
                    {
                        continue;
                    }
                    var pin = pp.GetComponent<PlayerInput>();
                    allSb.Append($" | [{pi}]ID={pp.playerID} {pp.playerType}" +
                                 $" in={(pin != null ? pin.inputMove.ToString() : "无Input")}" +
                                 $" pos=({pp.transform.position.x:F1},{pp.transform.position.y:F1})" +
                                 $" 名字={pp.name}");
                }
                Diag.Log(allSb.ToString());

                Diag.Log(
                    $"[本机输入诊断] {Session.Role} #{local.playerID} " +
                    $"inputMove={input.inputMove} " +
                    $"Rewired={(rwc != null ? (rwc.enabled ? "启用" : "禁用") : "无")}" +
                    $"/({(rwc != null && rwc.isActiveAndEnabled ? "激活" : "未激活")}) " +
                    $"摇杆ID={rewiredId} " +
                    $"inputIsEnabled={input.inputIsEnabled} " +
                    $"组件enabled={input.enabled} 物体激活={input.gameObject.activeInHierarchy} " +
                    $"actorState={local.actorState} 局状态={(Singleton<GameManager>.Instance != null ? Singleton<GameManager>.Instance.gameState.ToString() : "?")} " +
                    $"RemoteSource={(local.GetComponent<RemoteInputSource>() != null ? "有" : "无")}");
            }

            // 只有原版已开始累计瞄准时间，才能在 IsAiming 置位之前提前通知房主。
            // 接镖后被原版阻断的长按必须等玩家松键，避免重复瞄准。
            bool reportThrowHeld = local.IsAiming || local.retrieveCharge > 0f ||
                input.inputThrowHeld && !input.inputThrowIsBlocked && local.aimTimer > 0f && local.HasDiscs > 0;
            _throwReportDiag++;
            if (_throwReportDiag % 20 == 0)
            {
                Diag.Log(
                    $"[瞄准诊断] 客机上报 ThrowHeld={reportThrowHeld} " +
                    $"(aim={local.IsAiming} raw={input.inputThrowHeld} retrieve={local.retrieveCharge:F2} " +
                    $"HasDiscs={local.HasDiscs} blocked={input.inputThrowIsBlocked} " +
                    $"input自身={(ReferenceEquals(input, local.playerInput) ? "同一个" : "不同对象")})");
            }

            var frame = new InputFrame
            {
                // 冲刺与按下瞬间的方向一同发送，不能被松杆帧覆盖。
                Move = _locals[id].Dash && Time.realtimeSinceStartup >= Patches.ClientTeleportPatch.SuppressDashUntil[id]
                    ? _locals[id].DashMove : input.inputMove,
                // 2.13.8：瞬移后的 0.3 秒内 dash 一律不上报（代理不该替这次瞬移再冲一下）
                Dash = Time.realtimeSinceStartup < Patches.ClientTeleportPatch.SuppressDashUntil[id]
                       ? false
                       : (input.inputDash || _locals[id].Dash),
                Attack = input.inputAttack || _locals[id].Attack,
                Throw = input.inputThrow || _locals[id].Throw,
                ThrowHeld = reportThrowHeld,
                Wave = input.inputWave,
                // 镖数上行：客机扔镖/捡镖/召回之后，主机上的代理要跟着变，
                // 否则主机永远看到"扔完还举着镖"（这就是 4.1 之后剩下的那条）。
                HasDisc = local.HasDiscs > 0,
                HasTwoDiscs = local.HasDiscs >= 2,
                // 护盾上行（2.4.96）：没有它，主机判定伤害时当客机没盾，一刀穿透打死
                HasShield = local.IsShielded,
                // 客机没有实物镖，只上报按键意图，实际蓄力由主机的原版逻辑计算。
                Retrieving = local.retrieveCharge > 0f || WantRemoteRetrieve(local, input),
            };
            if (_locals[id].Dispatch.Due(frame, Time.unscaledDeltaTime, InputInterval))
                Session.SendInput(frame, id);
            _locals[id].Dash = false;
            _locals[id].Attack = false;
            _locals[id].Throw = false;

            _sendDiag += 1;
            if (_sendDiag % 60 == 0)
            {
                Diag.Log(
                    $"[输入诊断] {Session.Role} 发出 Throw={input.inputThrow} " +
                    $"ThrowHeld={input.inputThrowHeld} 锁存={_locals[id].Throw}");
            }
        }

        private int _sendDiag;
        private int _throwReportDiag;

        private int _throwRespawnDiag;
        private float _lastDiscRespawnAt;
        private int _retrieveEndDiag;
    }
}
