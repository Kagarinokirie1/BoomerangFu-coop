using System;
using System.Collections;
using System.Collections.Generic;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    public sealed partial class NetSyncBehaviour
    {
        private void ConvergeSelfToAuthority()
        {
            if (Session.Role != NetRole.Client)
            {
                return;
            }
            var gm = Singleton<GameManager>.Instance;
            if (gm == null || gm.players == null)
            {
                return;
            }
            var self = FindPlayer(gm, Session.LocalPlayerId);
            // 下坠期间仍需采样，原版有冲刺和瞬移自救窗口。
            if (self == null || self.actorState == Actor.ActorState.Dead)
            {
                return;
            }

            // ── 过渡期：先把自己摆到出生点，别停在对象池的占位坐标上 ──
            //
            // 跳过 MoveActor 之后，客机在 TransitionIn 阶段位置还是 (27.5,19.8) 这种
            // 关卡外的占位值，落水判定一帧就能把人判死（实测"开局就死"）。
            // 这里在拿到快照之前先自己找个合法点站着。
            var gmT = Singleton<GameManager>.Instance;
            if (gmT != null &&
                (gmT.gameState == GameManager.GameState.TransitionIn ||
                 gmT.gameState == GameManager.GameState.Loading))
            {
                var lmT = Singleton<LevelManager>.Instance;
                if (lmT != null && lmT.level != null && lmT.level.playerSpawnPoints != null &&
                    lmT.level.playerSpawnPoints.Count > 0)
                {
                    int baseIdx = Session.ResolveSpawnBase(lmT.level.playerSpawnPoints.Count);
                    int hostSlotT = SlotMap.Unmirror(self.playerID);
                    int nT = lmT.level.playerSpawnPoints.Count;
                    int idx = (baseIdx + hostSlotT) % nT;
                    if (idx < 0) { idx = 0; }
                    var spPoint = SpawnOrder.At(lmT.level.playerSpawnPoints, idx);
                    if (spPoint == null)
                    {
                        return;
                    }
                    var sp = spPoint.position;
                    if (Vector3.Distance(self.transform.position, sp) > 0.5f)
                    {
                        self.transform.position = new Vector3(sp.x, sp.y, self.transform.position.z);
                        var rbT = self.GetComponent<Rigidbody2D>();
                        if (rbT != null)
                        {
                            rbT.position = new Vector2(sp.x, sp.y);
                            rbT.velocity = Vector2.zero;
                        }
                        var itT = self.GetComponent<InterpolatedTransform>();
                        if (itT != null)
                        {
                            itT.ForgetPreviousTransforms();
                        }
                        Physics2D.SyncTransforms();
                        if (_transitionFix++ < 6)
                        {
                            Plugin.Log.LogInfo(
                                $"[开局摆位] 客机过渡期摆到出生点 #{idx} ({sp.x:F2},{sp.y:F2})");
                        }
                    }
                }
                return;   // 过渡期不做权威收敛
            }

            // ── 方案 1：自己的位置也完全由主机权威 + 插值驱动 ──
            //
            // 和远端代理走同一套：按 renderTime（当前 - 100ms）在相邻两帧之间插值。
            //   · 位置和主机绝对一致（同一份数据，撞完完全重合）
            //   · 过程连续（插值补间，不瞬移）
            //   · 不追最新（不追 30Hz 的离散点，所以不回拉）
            // 代价：自己的一切动作慢约 100ms —— 拿手感换一致性，这是硬性的。
            float renderTime = Time.realtimeSinceStartup - InterpDelay;
            if (!SampleRemote(SlotMap.Unmirror(Session.LocalPlayerId), renderTime,
                              out var authPos, out float authRotZ, out _, out int authPower, out _, out _, out byte authExt, out var frame))
            {
                return;
            }

            // 自救宽限期只有 0.33 秒。本体采用最新确认的下坠或脱险状态，避免等完插值再发按键，
            // 也避免已经冲回岸上时播放缓冲中的旧下坠帧。旁观者仍按时间线显示。
            var terrain = frame;
            if (TryGetLatestState(frame.Id, out var live) &&
                (live.ActorState == (byte)Actor.ActorState.Falling || frame.ActorState == (byte)Actor.ActorState.Falling ||
                 self.actorState == Actor.ActorState.Falling))
            {
                terrain = live;
                authPos = new Vector3(live.X, live.Y, 0f);
            }
            if (ApplyFall(self, terrain, authPos)) return;

            // 本体手里的道具也听主机。
            //
            // 以前只有代理的道具由快照驱动，客机本体是"自己捡到什么算什么"——
            // 两边各判一次拾取，差一个身位就会捡到不同的书
            // （实测：主机第二本是分裂镖，客机显示缩圈，而且缩圈在客机真的生效了）。
            // 现在本地拾取已经被 ClientNoLocalPowerupPickPatch 拦掉，这里把主机的值同步过来。
            if ((int)self.activePowerup != authPower)
            {
                var beforePower = self.activePowerup;
                self.activePowerup = (PowerupType)authPower;
                int addedBits = (int)self.activePowerup & ~(int)beforePower;
                if (_selfPowerLog++ < 30)
                {
                    Plugin.Log.LogInfo(
                        $"[道具同步] 本体 #{self.playerID} 道具 {beforePower}({(int)beforePower}) → " +
                        $"{(PowerupType)authPower}({authPower}) 新增位={(PowerupType)(addedBits & -addedBits)}");
                }

                // 头顶那条"你拿到了什么"的提示是 Powerup.GetCollected() 里调的，
                // 而客机本地拾取被 ClientNoLocalPowerupPickPatch 拦掉了（判权在主机），
                // 于是客机自己捡书时头顶什么也不显示。这里按"本次新增的那一位"补一次 ——
                // 和代理那边 4.12 的处理同一套：位掩码取最低位，只喂单一类型。
                if (addedBits != 0)
                {
                    var showType = (PowerupType)(addedBits & (-addedBits));
                    try
                    {
                        // 2.4.97：开局头两秒不弹（和代理同一套规则）。
                        // 每局开局本机手里就带着道具，之前会被当成"刚捡到"，屏幕上弹一次名字。
                        if (Time.realtimeSinceStartup - _matchStartAt < 3.5f)
                        {
                            Plugin.Log.LogInfo($"[道具同步] 本体 #{self.playerID} 开局自带 {showType}，不弹提示");
                        }
                        else
                        {
                            self.alertBar?.ShowPowerup(showType, 2f);
                            Plugin.Log.LogInfo($"[道具同步] 本体 #{self.playerID} 头顶显示 {showType}");
                        }
                    }
                    catch (System.Exception exShow)
                    {
                        Plugin.Log.LogWarning("[道具同步] 本体头顶提示失败：" + exShow.Message);
                    }
                }

            }
            ApplyReverseClock(self, frame);

            ApplyDisguise(self, frame.Disguise);
            bool tunnel = TunnelSync.Apply(self, frame);
            // 自己可在确认抵达时直接落地，延迟缓冲追上前不允许旧帧把人拉回。
            bool freshTeleport = TryGetLatestState(frame.Id, out var latest) &&
                latest.TeleportSeq != frame.TeleportSeq && latest.ActorState == (byte)Actor.ActorState.Alive;
            if (freshTeleport) authPos = new Vector3(latest.X, latest.Y, 0f);
            bool jumped = PlayTeleport(self, freshTeleport ? latest : frame, authPos) || freshTeleport;

            ApplyElements(self, frame);

            // 必须先关掉 InterpolatedTransform。
            //
            // 它每帧把 localPosition 写回"上一物理步记录的位置"，
            // 会把这里设的权威位置直接覆盖掉 —— 表现就是：
            //   日志里权威位置说 18.25，实际对象还在 28.0（出生点附近），
            //   生命值 UI 绑在真身身上，所以一直留在原地。
            // 代理身上早就禁用了它，自己的角色漏了。
            if (_selfInterp == null || _selfInterp.gameObject != self.gameObject)
            {
                _selfInterp = self.GetComponent<InterpolatedTransform>();
                if (_selfInterp != null && _selfInterp.enabled)
                {
                    _selfInterp.enabled = false;
                    var upd = self.GetComponent<InterpolatedTransformUpdater>();
                    if (upd != null)
                    {
                        upd.enabled = false;
                    }
                    Plugin.Log.LogInfo($"[权威位置] 已禁用客机自己的 InterpolatedTransform");
                }
            }

            if (Time.realtimeSinceStartup < _selfSnapIgnoreUntil)
            {
                // 刚复活摆位，先让本地状态稳住，别被 100ms 前的旧帧拉回水里
                return;
            }


            var authTarget = new Vector3(authPos.x, authPos.y, self.transform.position.z);
            bool predicted = !jumped && !tunnel && PredictWalk(self, ref authTarget);
            float selfDist = Vector2.Distance(
                new Vector2(self.transform.position.x, self.transform.position.y),
                new Vector2(authTarget.x, authTarget.y));
            var rbAuth = self.GetComponent<Rigidbody2D>();

            bool dashing = self.IsDashing || self.isLunging || (authExt & 24) != 0;
            if (dashing)
            {
                // 冲刺结束后再沿用 0.2 秒的实时目标，避免切回 100ms 插值时被往回拽一下
                _dashLeadUntil = Time.realtimeSinceStartup + 0.15f;
            }
            bool useLead = Time.realtimeSinceStartup < _dashLeadUntil;

            float leadDelay = dashing ? 0.05f : 0.03f;
            if (jumped || tunnel)
            {
                _dashLeadUntil = 0;
                self.transform.position = authTarget;
                if (rbAuth != null) { rbAuth.position = authPos; rbAuth.velocity = Vector2.zero; }
                Physics2D.SyncTransforms();
            }
            else if (useLead && SampleRemote(SlotMap.Unmirror(Session.LocalPlayerId),
                    Time.realtimeSinceStartup - leadDelay,
                    out var livePos, out _, out _, out _, out _, out _, out _, out var newer) && newer.WarpSeq == frame.WarpSeq && newer.TeleportSeq == frame.TeleportSeq)
            {
                var lead = new Vector3(livePos.x, livePos.y, self.transform.position.z);
                float k = 1f - Mathf.Exp(-(dashing ? 48f : 24f) * Time.unscaledDeltaTime);
                var eased = Vector3.Lerp(self.transform.position, lead, k);
                self.transform.position = Vector3.MoveTowards(self.transform.position, eased, 90f * Time.unscaledDeltaTime);
                Physics2D.SyncTransforms();
            }
            else if (dashing && selfDist > 0.2f)
            {
                self.transform.position = Vector3.Lerp(self.transform.position, authTarget, 0.6f);
                Physics2D.SyncTransforms();
            }
            else if (selfDist > 2f && selfDist <= 8f)
            {
                // 丢包后的中等误差分帧追赶，真实传送由位移序号单独处理。
                self.transform.position = Vector3.MoveTowards(self.transform.position, authTarget, 55f * Time.unscaledDeltaTime);
                Physics2D.SyncTransforms();
            }
            else if (selfDist > 8f)
            {
                self.transform.position = authTarget;
                if (rbAuth != null)
                {
                    rbAuth.position = new Vector2(authPos.x, authPos.y);
                    rbAuth.velocity = Vector2.zero;
                }
                Physics2D.SyncTransforms();
            }
            else if (selfDist > (predicted ? 0.03f : 0.35f))
            {
                // 小偏差：只轻推位置，绝不清速度（清速度就是"卡住"的直接来源）
                self.transform.position = Vector3.Lerp(self.transform.position, authTarget, predicted ? 1f - Mathf.Exp(-32f * Time.unscaledDeltaTime) : 0.12f);
                Physics2D.SyncTransforms();
            }
            self.transform.rotation = Quaternion.Euler(0f, 0f, authRotZ);

            // 生命值 UI 也重新绑定一次。
            //
            // HealthBar 靠 followTarget.position 跟随角色（HealthBar.cs:71），
            // 而客机身上那个 followTarget 指向的对象不对（旧对象/幽灵，停在出生点），
            // 所以生命值点一直留在原地不跟人走。
            RebindHealthBars(gm);

            if (_convergeDiag++ % 60 == 0)
            {
                Plugin.Log.LogInfo(
                    $"[权威位置] 客机自己 = ({authPos.x:F2},{authPos.y:F2}) 朝向={authRotZ:F0} " +
                    $"缓冲={_snaps.Count} 快照序号={Session.SnapshotSeq} " +
                    $"本地={self.transform.position.x:F2},{self.transform.position.y:F2}");
            }
        }
    }
}
