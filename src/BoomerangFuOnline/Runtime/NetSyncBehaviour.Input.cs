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

        /// <summary>
        /// 把对端输入喂给代理。
        ///
        /// 必须按包序号去重：以前每帧都 Push 最后一帧输入，代理消费完把 Throw 清零、
        /// 下一帧又被推回 true，于是"扔飞镖"每帧重触发 —— 客机看到主机永远举着镖。
        /// </summary>
        private void PumpRemoteInput()
        {
            // ★ 2.25.9：**按代理自己的槽位取输入**。
            //
            // 以前是把唯一那份 `Session.RemoteInput` 推给**所有**代理 —— 只有一个客机时没问题，
            // 第二个客机连上后会变成「两个代理吃同一份输入」（一起动、一起扔镖）。
            // 现在每个代理按 `Target.playerID`（= 主机视角槽）取自己那一份，并按槽去重。
            foreach (var kv in _remoteSources)
            {
                var source = kv.Value;
                if (source == null || source.Target == null)
                {
                    continue;
                }
                int slot = source.Target.playerID;
                InputFrame frame;
                int seq;
                if (!Session.TryGetPeerInput(slot, out frame, out seq))
                {
                    continue;
                }
                int last;
                if (_lastInputSeqBySlot.TryGetValue(slot, out last) && last == seq)
                {
                    continue;   // 这一槽没有新帧
                }
                _lastInputSeqBySlot[slot] = seq;
                source.Push(frame);
            }
        }

        private readonly Dictionary<int, int> _lastInputSeqBySlot = new Dictionary<int, int>();

        // ───────────────────────── 本地发送 ─────────────────────────

        /// <summary>客机侧箭头看门狗限流（2.7.1）。</summary>
        private static float _aimWatchAt;

        private float _inputSendTimer;
        private bool _attackLatch;
        private bool _dashLatch;
        private Vector2 _dashMove;
        private bool _throwLatch;

        /// <summary>
        /// 输入上行。两边都发（主机也发，客机那边的 Bot 才会挥刀）。
        /// 注意：客户端只在这里发一次，别在角色分支里再发一遍。
        /// </summary>
        /// <summary>
        /// 2.14.5：客机「按住召回键」→ 告诉主机召回。
        /// 条件是：没在瞄准（原版召回也要求 aimTimer==0）、本机手上已经没有本地镖、
        /// 而且主机下发的列表里确实存在属于本机槽的镖。
        /// </summary>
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
                    if ((st.Visible & 1) != 0 && st.OwnerId == (Session.Role == NetRole.Host ? 0 : SlotMap.MySlotInHostView))
                    {
                        return true;
                    }
                }
            }
            catch { }
            return false;
        }

        private void SendLocalInputOnce()
        {
            // 每帧都看一眼，把瞬时按键锁存住，40Hz 发送也不会漏
            var gm0 = Singleton<GameManager>.Instance;
            if (gm0 != null)
            {
                var local0 = FindPlayer(gm0, Session.LocalPlayerId);
                var input0 = local0 != null ? local0.GetComponent<PlayerInput>() : null;
                if (input0 != null)
                {
                    if (input0.inputAttack) _attackLatch = true;
                    // 2.13.8：瞬移吃掉的那次冲刺不要再锁存，否则主机的代理会自己冲一下
                    if (input0.inputDash && Time.realtimeSinceStartup >= Patches.ClientTeleportPatch.SuppressDashUntil)
                    {
                        _dashLatch = true;
                        _dashMove = input0.inputMove;
                    }
                    if (input0.inputThrow) _throwLatch = true;

                    // （2.19.0 清理：按住 L 的位置/速度诊断已删除，问题已在 2.16.4/2.16.5 收口）


                    // ★ 2.9.10：接回飞镖那一刻要结束瞄准，否则人一直举着走不动。
                    //
                    // Player.Aim() 接回镖时只做 retrieveCharge = 0f + 作废按键，**没有 StopAiming**，
                    // 而 Actor.GetMoveSpeed() 里有 if (IsAiming) num = aimSpeed —— 速度被压成瞄准速度，
                    // 表现就是"镖回来了、人卡在原地只能慢慢挪"。原版是接回镖即解除召回动作、能正常走路。
                    // 这里检测 retrieveCharge 的下降沿（>0 → 0）来触发一次 StopAiming：
                    // 只清瞄准状态，不动按键（inputThrowIsBlocked 仍然保持，所以还是必须松手才能再扔）。
                    if (_lastRetrieveCharge > 0f && local0.retrieveCharge <= 0f)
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
                    _lastRetrieveCharge = local0.retrieveCharge;

                }
            }

            if (!NetworkClock.Due(ref _inputSendTimer, Time.unscaledDeltaTime, InputInterval)) return;
            SendLocalInput();
        }

        private void SendLocalInput()
        {
            var gm = Singleton<GameManager>.Instance;
            if (gm == null)
            {
                return;
            }
            var local = FindPlayer(gm, Session.LocalPlayerId);
            if (local == null)
            {
                return;
            }
            var input = local.GetComponent<PlayerInput>();
            if (input == null)
            {
                return;
            }
            // 有输入就立刻打，不等到 3 秒一次（之前的采样间隔把按键时刻全错过了）
            bool hasInput = input.inputMove.sqrMagnitude > 0.01f;
            if (hasInput || _selfInputDiag++ % 120 == 0)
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

            bool reportThrowHeld = local.IsAiming || local.retrieveCharge > 0f;
            _throwReportDiag++;
            if (_throwReportDiag % 20 == 0)
            {
                Diag.Log(
                    $"[瞄准诊断] 客机上报 ThrowHeld={reportThrowHeld} " +
                    $"(aim={local.IsAiming} raw={input.inputThrowHeld} retrieve={local.retrieveCharge:F2} " +
                    $"HasDiscs={local.HasDiscs} blocked={input.inputThrowIsBlocked} " +
                    $"input自身={(ReferenceEquals(input, local.playerInput) ? "同一个" : "不同对象")})");
            }

            Session.SendInput(new InputFrame
            {
                // 冲刺与按下瞬间的方向一同发送，不能被松杆帧覆盖。
                Move = _dashLatch && Time.realtimeSinceStartup >= Patches.ClientTeleportPatch.SuppressDashUntil
                    ? _dashMove : input.inputMove,
                // 2.13.8：瞬移后的 0.3 秒内 dash 一律不上报（代理不该替这次瞬移再冲一下）
                Dash = Time.realtimeSinceStartup < Patches.ClientTeleportPatch.SuppressDashUntil
                       ? false
                       : (input.inputDash || _dashLatch),
                Attack = input.inputAttack || _attackLatch,
                Throw = input.inputThrow || _throwLatch,
                // 2.6.9：不用原始按键状态，改用"本机此刻是不是在瞄准"。
                //
                // 原版 Player.StopAiming 里有一句：
                //     if (playerInput.inputThrowHeld) { inputThrowIsBlocked = true; inputThrowHeld = false; }
                // 于是"按住不放跨过一次发射/召回"之后，这个键就被作废了，
                // 客机上报的 ThrowHeld 一直是 false —— 主机上的代理永远进不了瞄准，箭头也就不出现。
                // 用 IsAiming 上报可以绕开这套作废逻辑：本机真的在瞄，代理就跟着瞄。
                // ★ 2.8.9：召回（客机上是一个独立的 L 键）也算"按住瞄准"。
                //
                // 客机按 L 召回时，inputThrowHeld 和 IsAiming 都是 false —— 于是上报出去
                // ThrowHeld=False，主机上的代理永远进不了瞄准，姿势/箭头全都没有，松键也扔不出去。
                // 主机日志证据：代理 #1 IsAiming=False aimTimer=0.00 箭头=隐藏 上报ThrowHeld=False（连续 5 秒）
                // ★ 2.9.0：这里必须用上面已经取到的 input 组件，不能用 local.playerInput。
                //
                // Player.playerInput 是缓存的引用，角色重建/重开后可能指向旧对象 ——
                // 客机日志里 [瞄准诊断] 客机本机 inputThrowHeld → True（读的是 GetComponent 的那个），
                // 主机收到的却一直是 上报ThrowHeld=False（读的是 local.playerInput 那个）。
                // 两个对象不是同一个，这就是"召回没姿势、松键扔不出去"一直修不掉的原因。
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
            });
            _dashLatch = false;
            _attackLatch = false;
            _throwLatch = false;

            _sendDiag += 1;
            if (_sendDiag % 60 == 0)
            {
                Diag.Log(
                    $"[输入诊断] {Session.Role} 发出 Throw={input.inputThrow} " +
                    $"ThrowHeld={input.inputThrowHeld} 锁存={_throwLatch}");
            }
        }

        private int _sendDiag;
        private int _throwReportDiag;
        private float _lastRetrieveCharge;
        private int _throwRespawnDiag;
        private float _lastDiscRespawnAt;
        private int _retrieveEndDiag;
    }
}
