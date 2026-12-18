using System;
using System.Collections;
using System.Collections.Generic;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    public sealed partial class NetSyncBehaviour
    {
        /// <summary>客机：对端角色纯表现，按回放缓冲摆位置，不参与物理积分。</summary>
        private void ApplyRemoteInterpolated()
        {
            if (_snaps.Count == 0)
            {
                return;
            }

            float renderTime = Time.realtimeSinceStartup - InterpDelay;
            bool touched = false;

            foreach (var kv in _remoteSources)
            {
                var source = kv.Value;
                var target = source != null ? source.Target : null;
                if (target == null)
                {
                    continue;
                }
                // 死亡后立刻停止网络摆位，让游戏自己的死亡动画完整播完。
                //
                // 之前每帧都把代理摆到回放缓冲的位置/旋转上，等于在死亡动画期间一直
                // 往 transform 上写值 —— 死亡表现（倒地、变灰、特效）全被打断，
                // 所以客机视角看不到死亡动画。
                // ★ 2.25.13：每个代理按**自己的槽**采样。
                //
                // 以前这里对**所有**代理都用 PeerSlotInSnapshot（= 主机真人那个槽），
                // 2 人时场上只有一个代理，看不出问题；三开时两个代理拿到同一份位置，
                // 于是客机视角里两个远端角色叠在一起、三个窗口各摆各的假象。
                // 客机本地槽 → 主机快照槽：Unmirror（2 人时就是 1-x，行为不变）。
                int slotInSnapshot = SlotMap.Unmirror(kv.Key);
                // 先采样：复活判断需要知道"主机那边现在活没活、在哪"
                if (!SampleRemote(slotInSnapshot, renderTime, out var desired, out float rotZ, out byte flags, out int powerup, out int livesLeft, out byte actorState, out byte ext, out var frame))
                {
                    continue;
                }
                var wantActor = (Actor.ActorState)actorState;
                if (ApplyFall(target, frame, desired)) continue;
                // 死亡消息可能先于延迟回放抵达，清掉由死亡前存活帧产生的等待。
                if (wantActor == Actor.ActorState.Dead) _reviveHoldUntil.Remove(target.playerID);
                bool tunnel = TunnelSync.Apply(target, frame);
                bool attack = _lastAttackSeq.TryGetValue(frame.Id, out byte previous) && previous != frame.AttackSeq;
                _lastAttackSeq[frame.Id] = frame.AttackSeq;

                // ── 复活：位置和状态必须**同一帧**写，顺序是"先搬位置、再改状态" ──
                //
                // 之前是分离的：本地某处先把 actorState 改回 Alive，角色就在**死亡点**
                // 播了出现动画，然后下一帧才被网络位置搬到出生点 ——
                // 就是"死了之后在原地出现一下再瞬移"。
                if (target.actorState == Actor.ActorState.Dead && wantActor == Actor.ActorState.Alive)
                {
                    // 先别急着复活：主机 Init 之后会紧接着下发复活点，
                    // 等那个包到了再"摆位 + 复活 + 显示"一次性完成。
                    // 以前在这里先用快照位置（水面/死亡点）现身，等复活点包到了再被搬走 ——
                    // 就是"复活到复活点之后又多跳一下"。
                    // 等不到（包丢了）就 0.5 秒后按快照直接复活，不会卡死。
                    if (!_reviveHoldUntil.TryGetValue(target.playerID, out float holdUntil))
                    {
                        _reviveHoldUntil[target.playerID] = Time.realtimeSinceStartup + 0.5f;
                        Plugin.Log.LogInfo(
                            $"[复活等待] 代理 #{target.playerID} 看到复活，等主机复活点（最多 0.5 秒）");
                        continue;
                    }
                    if (Time.realtimeSinceStartup < holdUntil)
                    {
                        continue;
                    }
                    _reviveHoldUntil.Remove(target.playerID);

                    ResetFallState(target, "网络复活时（等复活点超时）");
                    target.transform.position = new Vector3(desired.x, desired.y, target.transform.position.z);
                    var rbR = target.GetComponent<Rigidbody2D>();
                    if (rbR != null)
                    {
                        rbR.position = new Vector2(desired.x, desired.y);
                        rbR.velocity = Vector2.zero;
                    }
                    var itR = target.GetComponent<InterpolatedTransform>();
                    if (itR != null)
                    {
                        itR.ForgetPreviousTransforms();
                    }
                    Physics2D.SyncTransforms();
                    _proxyState[target.playerID] = wantActor;
                    target.actorState = wantActor;
                    EnsureVisible(target, "网络复活时");
                    Plugin.Log.LogInfo(
                        $"[复活同步] 代理 #{target.playerID} 先搬位再复活 ({desired.x:F1},{desired.y:F1})");
                    continue;
                }

                // 落水（Falling）和死亡期间不要写位置：
                // 主机把代理推到"落水判定点（水面）"时 actorState 还是 Falling，
                // 这时写位置就会看到"一瞬间出现在水上"。
                if (target.actorState == Actor.ActorState.Dead ||
                    target.actorState == Actor.ActorState.Falling)
                {
                    _proxyState[target.playerID] = target.actorState;
                    continue;
                }

                // 同步"手里有没有镖"：HasDiscs 的 setter 会写 Animator 的 HasDiscs 参数，
                // 不设置的话代理永远显示举着镖。
                // 瞄准态：主机已经放下手了，代理还在举着，就直接调 StopAiming。
                // 这一步必须做 —— IsAiming 是边沿触发的，网络输入丢一帧就永远停在瞄准态。
                // 代理的 velocity 一直是非零（MoveActor 被跳过了，但字段没清），
                // Actor 每帧用它算 MoveSpeed，所以动画永远在跑。
                // 直接清零速度，让它自己算出 0。
                try
                {
                    target.velocity = Vector2.zero;
                }
                catch { }

                // 解冻和出刀可能落在同一张快照。先解除冻结，避免 Attack 被解释成凿冰。
                ApplyElements(target, frame);
                if (attack && !tunnel && wantActor == Actor.ActorState.Alive && !target.IsFrozen)
                    PlayProxyAttack(target.playerID, (ext & 32) != 0);
                ApplyProxyEffects(target, slotInSnapshot, flags, powerup, ext, livesLeft, actorState);
                // IsAttacking 的原版 setter 也会打开近战碰撞，代理只回放动画。
                if (target.meleeCollider && target.meleeCollider.enabled) target.meleeCollider.enabled = false;
                ApplyShieldFlash(target, ext);
                ApplyReverseClock(target, frame);
                bool wantAiming = (flags & (1 << 2)) != 0;
                if (wantAiming)
                {
                    target.Aim();
                }
                else if (target.IsAiming)
                {
                    target.StopAiming();
                }

                // 2.7.1：客机侧箭头到底亮没亮，必须看得到。
                // 之前只在"期望状态变化的那一帧"打一行"箭头=找到"，那一帧 aimTimer 还是 0，
                // 看着像正常其实全是隐藏 —— 4.2 就是被这行日志骗过一轮。
                if (wantAiming && Time.realtimeSinceStartup >= _aimWatchAt)
                {
                    _aimWatchAt = Time.realtimeSinceStartup + 0.5f;
                    string arrowState = "?";
                    try
                    {
                        var fArrow = typeof(Actor).GetField(
                            "aimAssistant",
                            System.Reflection.BindingFlags.Instance
                            | System.Reflection.BindingFlags.NonPublic
                            | System.Reflection.BindingFlags.Public);
                        var arrow = fArrow != null ? fArrow.GetValue(target) as GameObject : null;
                        arrowState = arrow == null ? "null" : (arrow.activeSelf ? "显示" : "隐藏");
                    }
                    catch { }
                    Diag.Log(
                        $"[瞄准诊断] 代理 #{target.playerID} 跟随主机瞄准 " +
                        $"aimTimer={target.aimTimer:F2} IsAiming={target.IsAiming} " +
                        $"箭头={arrowState} HasDiscs={target.HasDiscs}");
                }

                ApplyProxyEquipment(target, slotInSnapshot, flags, frame.Disguise);

                // 位置突变（复活回出生点 / 传送门）直接瞬移。
                //
                // 代理的位置是按 100ms 前的两帧插值出来的：突变会变成"从落水点滑到出生点"，
                // 看起来像被高速倒带。真人那一侧已经有复活豁免，代理这边只能靠"跳"来区分 ——
                // 正常移动 100ms 最多一格，超过 2.5 格必然不是正常移动。
                // 阈值 1.2 格：正常移动 100ms 最多走一格左右，超过就不是"走"过去的。
                // 之前给 2.5 太大，复活/落水那种位移会被这中间的一格一格吃掉，
                // 于是还是逐帧滑过去（实测"主机落水客机视角滑移"没修好就是这个）。
                float jumpDist = Vector2.Distance(
                    new Vector2(target.transform.position.x, target.transform.position.y),
                    new Vector2(desired.x, desired.y));
                // 从落水/死亡恢复到活着：位置必然从原地跳到出生点，直接硬贴，不插值
                _proxyState.TryGetValue(target.playerID, out var prevState);
                bool justRevived =
                    prevState == Actor.ActorState.Dead || prevState == Actor.ActorState.Falling;
                _proxyState[target.playerID] = target.actorState;
                if (justRevived)
                {
                    // 新回合/复活：手里那份道具是"出生自带的"，下一次同步不要弹提示
                    _proxyPowerInit.Remove(target.playerID);
                }
                bool teleport = PlayTeleport(target, frame, desired) || justRevived || jumpDist > 1.2f;
                // 刚摆过复活点：这段时间内不许回放缓冲再碰位置。
                //
                // 缓冲里此刻还是"落水前"的帧，一写就把代理拽回水花点，
                // 于是"复活到点 → 又跳一下 → 再滑回来"。状态、镖、道具照常同步，
                // 只是不写坐标。
                bool posExempt = _proxySnapIgnoreUntil.TryGetValue(target.playerID, out float exemptUntil)
                                 && Time.realtimeSinceStartup < exemptUntil;
                if (!posExempt && teleport && _teleportLog++ < 60)
                {
                    Plugin.Log.LogInfo(
                        $"[瞬移同步] 代理 #{target.playerID} 位移 {jumpDist:F2} 格，直接跳位" +
                        $"（{target.transform.position.x:F1},{target.transform.position.y:F1}）→" +
                        $"（{desired.x:F1},{desired.y:F1}）" +
                        $" 快照序={Session.SnapshotSeq} 复活序={Session.RespawnSeq}" +
                        $" 本地状态={target.actorState} 主机状态={wantActor}");
                }

                if (!posExempt)
                {
                    var rb = target.GetComponent<Rigidbody2D>();
                    if (rb != null)
                    {
                        rb.useFullKinematicContacts = true;
                        rb.position = new Vector2(desired.x, desired.y);
                        rb.velocity = Vector2.zero;
                    }
                    target.transform.position = new Vector3(desired.x, desired.y, target.transform.position.z);
                    if (teleport)
                    {
                        var itT = target.GetComponent<InterpolatedTransform>();
                        if (itT != null)
                        {
                            itT.ForgetPreviousTransforms();
                        }
                    }
                    target.transform.rotation = Quaternion.Euler(0f, 0f, rotZ);
                    touched = true;

                    // ★ 2.25.60：代理弹跳诊断（0.25 秒一条，每代理最多 30 条）。
                    try
                    {
                        int pidJ2 = target.playerID;
                        float dueJ2;
                        if (!_proxyJumpLogAt.TryGetValue(pidJ2, out dueJ2)
                            || Time.realtimeSinceStartup >= dueJ2)
                        {
                            _proxyJumpLogAt[pidJ2] = Time.realtimeSinceStartup + 0.25f;
                            int nJ2;
                            _proxyJumpLogCount.TryGetValue(pidJ2, out nJ2);
                            if (nJ2 < 30)
                            {
                                _proxyJumpLogCount[pidJ2] = nJ2 + 1;
                                var rbJ2 = target.GetComponent<Rigidbody2D>();
                                var animJ2 = target.character != null ? target.character.anim : null;
                                var sbJ2 = new System.Text.StringBuilder("[代理弹跳诊断] #");
                                sbJ2.Append(pidJ2);
                                sbJ2.Append(" 快照y=").Append(desired.y.ToString("F2"));
                                sbJ2.Append(" 写入y=").Append(target.transform.position.y.ToString("F2"));
                                sbJ2.Append(" rbY=").Append(rbJ2 != null ? rbJ2.position.y.ToString("F2") : "?");
                                sbJ2.Append(" rbVY=").Append(rbJ2 != null ? rbJ2.velocity.y.ToString("F2") : "?");
                                sbJ2.Append(" 速度Y=").Append(target.velocity.y.ToString("F2"));
                                sbJ2.Append(" 状态=").Append(target.actorState);
                                sbJ2.Append(" 出生中=").Append(target.isSpawningIn ? 1 : 0);
                                sbJ2.Append(" 动画落=").Append(animJ2 != null && animJ2.GetBool("IsFalling") ? 1 : 0);
                                Plugin.Log.LogInfo(sbJ2.ToString());
                            }
                        }
                    }
                    catch { }

                    try
                    {
                        // ★ 2.25.57：**每帧不再分配数组** —— 按槽缓存，槽换人/角色换对象时才重取。
                        IgnoreParentRotation[] ips;
                        if (!_ignoreRotCache.TryGetValue(target.playerID, out ips)
                            || ips == null || ips.Length == 0 || ips[0] == null)
                        {
                            ips = target.GetComponentsInChildren<IgnoreParentRotation>(true);
                            _ignoreRotCache[target.playerID] = ips;
                        }
                        for (int kIp = 0; kIp < ips.Length; kIp++)
                        {
                            if (ips[kIp] != null)
                            {
                                ips[kIp].transform.rotation = Quaternion.identity;
                            }
                        }
                    }
                    catch { }

                    // 回读探针：写完立刻读回来，看"写进去的位置"是不是当场就被别的东西改掉。
                    // 位置每帧都写，所以只看前 80 帧就够判断了。
                    if (_posProbe++ < 80)
                    {
                        var itProbe = target.GetComponent<InterpolatedTransform>();
                        Plugin.Log.LogInfo(
                            $"[位置回读] 代理 #{target.playerID} 写完 transform=" +
                            $"({target.transform.position.x:F2},{target.transform.position.y:F2}) " +
                            $"rb=({(rb != null ? rb.position.x : 0f):F2},{(rb != null ? rb.position.y : 0f):F2}) " +
                            $"期望=({desired.x:F2},{desired.y:F2}) " +
                            $"插值器={(itProbe != null && itProbe.enabled ? "开着!" : "关")} " +
                            $"rb类型={(rb != null ? rb.bodyType.ToString() : "无")}");
                    }
                }

                // 代理身上的瞄准箭头：跟着主机的 IsAiming 走，而不是一律关掉。
                // 之前一律关掉是因为它由 local 的 inputThrowHeld 驱动、网络到不了，
                // 会一直举着；现在 IsAiming 已经同步了，箭头就能正常显示/收起。
                // 只在"期望状态变化"时打印 —— 之前是每 1.5 秒一次，
                // 而主机瞄准往往只持续一两秒，全被采样间隔错过了。
                if (wantAiming != _lastWantAiming)
                {
                    _lastWantAiming = wantAiming;
                    var found = target.transform.Find("Appearance/AimAssistant");
                    Diag.Log(
                        $"[瞄准诊断] 代理 #{target.playerID} wantAiming={wantAiming} " +
                        $"(flags={flags}) 本地IsAiming={target.IsAiming} " +
                        $"箭头={(found != null ? "找到" : "找不到")}");
                }
                // 召回动作：逐帧跟随主机的 retrieveCharge。
                // 游戏里这两件事由同一个条件驱动（Player.cs:1262）：
                //     retrievePFX.SetActive(true);
                //     character.anim.SetBool("IsRetrieving", true);
                // 不同步的话客机只看到主机站着，没有"吸气召回"的动作和手上光圈。
                bool wantRetrieve = (flags & (1 << 4)) != 0;
                if (_lastRetrieve != wantRetrieve)
                {
                    _lastRetrieve = wantRetrieve;
                    Plugin.Log.LogInfo($"[召回同步] 代理 #{target.playerID} 召回={(wantRetrieve ? "开始" : "结束")}");
                }

                // 直接把 retrieveCharge 写进去，交给游戏自己的 Player.Update 处理。
                //
                // Player.cs:1262 的条件就是 retrieveCharge > 0，满足时会同时干三件事：
                //     retrievePFX.SetActive(true);
                //     character.anim.SetBool("IsRetrieving", true);
                //     震动/特效
                // 代理的 retrieveCharge 一直是 0，所以我手动 SetActive/SetBool 那套
                // 始终只是"半个动作"——箭头出来了、手臂动画不出来。
                try
                {
                    target.retrieveCharge = wantRetrieve ? Mathf.Max(1, (int)frame.RetrieveTicks) / 160f : 0f;
                }
                catch { }
                // 其余全部交给游戏自己的 Player.Update：retrievePFX 的开关、粒子、
                // 手臂动画（IsRetrieving）都由 retrieveCharge > 0 那一个条件驱动。
                //
                // 之前我手动 SetBool + SetActive + 改粒子 rate，结果是：
                //   - 光圈比主机浓很多（我把 rateOverTime 从 0 强行改成 12）
                //   - 箭头在召回时多出来（把召回也算进了举手条件）
                // 现在只写 retrieveCharge 一个值，别的都不碰。
            }

            if (touched)
            {
                // 游戏关掉了 Physics2D.autoSyncTransforms，不手动同步的话
                // 碰撞体还停在旧位置，打人自然打不中
                Physics2D.SyncTransforms();
            }
        }

        // ───────────────────────── 位置纠正（主机） ─────────────────────────
    }
}
