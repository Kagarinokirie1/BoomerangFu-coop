using System;
using System.Collections;
using System.Collections.Generic;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    public sealed partial class NetSyncBehaviour
    {
        /// <summary>
        /// 主机侧：代理由本机模拟驱动，客机 10Hz 上报的位置只用来纠偏。
        /// 绝不每帧硬贴、绝不清 velocity —— 那会把冲刺和击退抹掉。
        /// </summary>
        private void CorrectRemotePlayerPos()
        {
            if (!Session.HasRemotePlayerPos)
            {
                return;
            }
            if (Session.ClientPosSeq == _lastClientPosSeq)
            {
                return; // 没收到新的上报，别重复拉扯
            }
            _lastClientPosSeq = Session.ClientPosSeq;

            bool touched = false;

            foreach (var kv in _remoteSources)
            {
                var source = kv.Value;
                var target = source != null ? source.Target : null;
                if (target == null)
                {
                    continue;
                }
                // ★ 2.25.23：**每个代理只用自己那一槽上报的位置。**
                // 以前全场共用一个 reported（恒为槽 1 的值），三开时会把 P3 的代理
                // 往 P2 的位置上拽 —— 误差超过 8 格还会直接瞬移过去。
                int posSlot = kv.Key;
                if (posSlot < 0 || posSlot >= SlotMap.MaxSlots || !Session.PeerHasPosBySlot[posSlot])
                {
                    continue;
                }
                var reported = Session.PeerPosBySlot[posSlot];

                var current = (Vector2)target.transform.position;
                float dist = Vector2.Distance(current, reported);

                _errSum += dist;
                _errCount++;

                // 误差离谱时直接瞬移：代理被判定扔到关卡外（实测 30 以上）时，
                // 靠每次 25% 的 lerp 根本追不回来，人已经掉下去死了。
                if (dist > 8f)
                {
                    var rbHard = target.GetComponent<Rigidbody2D>();
                    if (rbHard != null)
                    {
                        rbHard.useFullKinematicContacts = true;
                        rbHard.position = reported;
                        rbHard.velocity = Vector2.zero;
                    }
                    target.transform.position = new Vector3(reported.x, reported.y, target.transform.position.z);
                    _correctCount++;
                    touched = true;
                    continue;
                }

                // 代理正被撞飞 / 正在冲刺时，别纠正。
                // 否则"主机把客机撞开 → 软纠正又把代理慢慢拽回原位"，
                // 表现就是你把人撞飞了，他自己飘回原地。
                // 用 Actor.velocity 判断（rb.velocity 恒为 0，拿它判断等于永远不跳过）
                // 两重判断，任一成立都不纠正：
                //   1) Actor.velocity 够大（被撞 / 冲刺）
                //   2) 代理本帧位移明显（比 velocity 可靠，速度归零了也抓得住）
                // 之前只靠 velocity 且阈值 2.4，实测撞完只有 1.2~2.3，永远不触发。
                var nowT = Time.realtimeSinceStartup;
                float movedThisFrame = Vector2.Distance(target.transform.position, _lastProxyPos);
                _lastProxyPos = target.transform.position;
                if (movedThisFrame > 0.18f)
                {
                    _knockWindowUntil = nowT + 0.45f;
                }
                if (target.velocity.magnitude > 0.8f || nowT < _knockWindowUntil)
                {
                    continue;
                }

                // 诊断：被撞开后又"慢慢拉回"到底是 velocity 没变、还是纠正幅度太大
                if (_pullDiag++ % 30 == 0 && dist > 0.05f)
                {
                    Plugin.Log.LogInfo(
                        $"[拉回诊断] 代理 #{target.playerID} dist={dist:F2} " +
                        $"velocity={target.velocity.magnitude:F2} 上报=({reported.x:F2},{reported.y:F2})");
                }

                // 主机侧不再"追客机"。
                //
                // 之前是主机把代理往客机上报的位置拉，方向反了 ——
                // 两个模拟各自积分，目标一直在动，永远追不上，残差只能靠放宽死区藏起来。
                // 现在改成：代理模拟出来的就是权威位置，只有偏差大到离谱（>3，基本等于
                // 掉台阶/传送）才硬拉一次。真正的收敛交给客机侧做（ConvergeSelfToAuthority）。
                if (dist <= 3f)
                {
                    continue;
                }

                // 大偏差也只匀速推过去，不硬贴（硬贴 = 瞬移）
                var hardTarget = new Vector3(reported.x, reported.y, target.transform.position.z);
                var hardMoved = Vector3.MoveTowards(
                    target.transform.position, hardTarget, ConvergeSpeed * 2f * Time.deltaTime);
                target.transform.position = hardMoved;
                var rbH = target.GetComponent<Rigidbody2D>();
                if (rbH != null)
                {
                    rbH.position = new Vector2(hardMoved.x, hardMoved.y);
                }
                touched = true;
                _correctCount++;
                touched = true;
            }

            if (touched)
            {
                Physics2D.SyncTransforms();
            }
        }

        // ───────────────────────── 死亡同步 ─────────────────────────

        /// <summary>
        /// 死亡同步：
        /// - 主机是判定权威，遍历所有玩家（含代理），新死亡都下发
        /// - 客机只上报自己，对端的死活由主机判，客机不去猜
        /// - 收到对端的死亡通知后放倒的人不再回声上报，避免"一杀全倒"
        /// </summary>
        private void CheckDeaths()
        {
            var gm = Singleton<GameManager>.Instance;
            if (gm == null || gm.players == null)
            {
                return;
            }

            if (Session.Role == NetRole.Client)
            {
                var self = FindPlayer(gm, Session.LocalPlayerId);
                if (self != null)
                {
                    TrackAndReportDeath(self.playerID, self);
                }
                return;
            }

            for (int i = 0; i < gm.players.Count; i++)
            {
                var p = gm.players[i];
                if (p == null)
                {
                    continue;
                }
                TrackAndReportDeath(p.playerID, p);
            }
        }

        private void TrackAndReportDeath(int playerId, Player player)
        {
            bool dead = player.actorState == Actor.ActorState.Dead;
            _wasDead.TryGetValue(playerId, out bool was);
            if (was == dead)
            {
                return;
            }
            _wasDead[playerId] = dead;

            if (!dead)
            {
                // 复活了，解除回声抑制，下一局还能正常上报
                _suppressedDeath.Remove(playerId);
                return;
            }

            if (_suppressedDeath.Contains(playerId))
            {
                Plugin.Log.LogInfo($"玩家 {playerId} 是收到对端判定才倒的，不回声");
                return;
            }

            // 把真实死因发过去：melee 死亡才有"切成两半"的动画，硬编码 0(disc) 的话
            // 客机收到的是另一种死法，表现和主机不一致。
            int deathType = 0;
            if (Patches.DeathDiagPatch.LastDeathType.TryGetValue(playerId, out var recorded))
            {
                deathType = recorded;
            }
            Plugin.Log.LogInfo($"玩家 {playerId} 死亡，通知对端（deathType={deathType}）");
            // ★ 2.25.23：客机上报的是"我死了"，槽号必须是**自己在主机视角的槽**。
            // 以前发的是本地槽（客机恒 0），主机拿 Mirror(0)=1 去映射 —— 三开时
            // P3 倒下会把槽 1（P2）放倒。
            byte diedSlot = Session.Role == NetRole.Host
                ? (byte)playerId
                : (byte)SlotMap.MySlotInHostView;
            ReportDeath(player, diedSlot, deathType);
        }

        private static readonly System.Reflection.FieldInfo KillerField =
            HarmonyLib.AccessTools.Field(typeof(Actor), "killerType");

        private void ReportDeath(Player victim, byte diedSlot, int deathType)
        {
            byte killer = byte.MaxValue, kind = 0;
            if (Session.Role == NetRole.Host && victim.killer is Player attacker)
            {
                killer = (byte)attacker.playerID;
                if (KillerField != null) kind = (byte)(Actor.KillerType)KillerField.GetValue(victim);
            }
            Session.SendPlayerDied(diedSlot, deathType, killer, kind);
        }

        /// <summary>对端说某人死了，把人放倒。</summary>
        public void HandleRemoteDeath(int remoteId, int deathType, byte killer, byte kind)
        {
            var gm = Singleton<GameManager>.Instance;
            if (gm == null)
            {
                return;
            }

            // 客机预测位置和火格仅用于显示，不能结束主机的自救或灭火窗口。
            if (Session.Role == NetRole.Host &&
                (deathType == (int)Actor.DeathType.fall || deathType == (int)Actor.DeathType.fire)) return;

            // ★ 2.25.23：主机玩家列表就是主机视角，**不需要 Mirror**；
            // 客机才需要（主机槽 → 本端槽）。
            int localId = Session.Role == NetRole.Host ? remoteId : SlotMap.Mirror(remoteId);
            var p = FindPlayer(gm, localId);
            if (p == null || p.actorState == Actor.ActorState.Dead)
            {
                return;
            }

            // 去重：本地刚死过（或者刚被这台机器放倒过）就不要再来一次。
            //
            // 客机代理现在两边都在跑：本地 Actor.FixedUpdate 会判落水 → Die，
            // 主机也会判它落水 → 发 PlayerDied → 又来一次 Die。
            // 两次之间如果夹了一次"状态被快照改回 Alive"，上面那道
            // actorState == Dead 的闸就失效了 —— 表现就是"连续落水两下"。
            if (Patches.DeathDiagPatch.LastDeathTime.TryGetValue(localId, out var lastDeathAt) &&
                Time.realtimeSinceStartup - lastDeathAt < 2f)
            {
                Plugin.Log.LogInfo(
                    $"[死亡同步] 本地槽 {localId} {Time.realtimeSinceStartup - lastDeathAt:F2} 秒内刚死过，忽略重复通知");
                return;
            }

            Plugin.Log.LogInfo($"对端报告槽 {remoteId} 死亡 → 本地槽 {localId} 放倒");
            _suppressedDeath.Add(localId);
            _wasDead[localId] = true;

            // Die() 开头会检查 gameState，客机经常处在别的状态被整段挡掉。
            // 临时把状态摆成 Playing，让死亡表现（动画/特效/判定）完整跑一遍。
            Player attacker = null;
            if (Session.Role == NetRole.Client && killer < SlotMap.PlayerCount && kind <= (byte)Actor.KillerType.Telefrag)
            {
                attacker = FindPlayer(gm, SlotMap.Mirror(killer));
                if (attacker != null)
                {
                    p.SetKiller(attacker, (Actor.KillerType)kind, 1f);
                    Plugin.Log.LogInfo($"[击杀归属] 主机槽={killer} 目标={remoteId} 类型={(Actor.KillerType)kind} 本地攻击者={attacker.playerID}");
                }
            }
            var prevState = gm.gameState;
            gm.gameState = GameManager.GameState.Playing;

            // 落水死亡要先真的进入落水状态，落水动画才播得出来。
            //
            // 实测症状："每局第一次落水有动画，后面几次没有"。
            // 第一次是本地落水判定先把 actorState 设成 Falling，通知到达时 Die 走落水表现；
            // 后面几次本地判定没先跑（复活时我们清了 isFalling/fallTimer），
            // 通知到达时 actorState 还是 Alive → Die 走"原地倒下"，看不见落水动画。
            // 切片/死亡动画要求角色是可见的。
            // 实测：代理死亡那一帧 character.IsVisible=False（上一轮复活没恢复可见、
            // 或者死亡流程自己把它藏了），于是主机视角"人没了、切片也看不见"。
            EnsureVisible(p, "收到死亡通知时");

            if (deathType == (int)Actor.DeathType.fall &&
                p.actorState != Actor.ActorState.Falling)
            {
                try
                {
                    BeginFall(p);
                    Plugin.Log.LogInfo($"[死亡同步] 槽 {localId} 先进入落水状态再放倒（补落水动画）");
                }
                catch (System.Exception exF)
                {
                    Plugin.Log.LogWarning("[死亡同步] 补落水状态失败：" + exF.Message);
                }
            }

            // "切成两半"不是 Die() 里的效果，是镖命中时调 Character.Slice() 的结果
            // （Actor.cs:1664）。客机的镖是影子、没有碰撞，永远走不到那里，
            // 所以这里手动补一次 —— 而且必须在 Die() 之前，Slice 里要求 actorState == Alive。
            if (p.character != null &&
                (deathType == (int)Actor.DeathType.melee || deathType == (int)Actor.DeathType.disc))
            {
                try
                {
                    var dir = attacker != null
                        ? (attacker.transform.position - p.transform.position).normalized
                        : Vector3.up;
                    if (dir.sqrMagnitude < 0.01f)
                    {
                        dir = Vector3.up;
                    }
                    p.character.Slice(dir);
                    Plugin.Log.LogInfo($"[死亡同步] 为槽 {localId} 补了切片表现（deathType={deathType}）");
                }
                catch (System.Exception ex)
                {
                    Plugin.Log.LogWarning("[死亡同步] Slice 失败：" + ex.Message);
                }
            }

            // 标记"这是主机通知的死亡"：ClientNoLocalBurnDeathPatch 靠它放行，
            // 而客机自己踩火烧到点那一路会被拦掉（判定归主机）。
            ApplyingRemoteDeath = true;
            try
            {
                p.Die((Actor.DeathType)deathType);
                // 通知可早于本地计时结束。Die 已播放落入水面或云雾的表现，停止剩余计时。
                if (deathType == (int)Actor.DeathType.fall) ResetFallState(p, "主机确认掉落");
            }
            finally
            {
                ApplyingRemoteDeath = false;
            }
            // Actor.Die 已按挂点播放一次 FireBurst。焦黑材质和姿势属于原版燃烧计时尾段，
            // 客机不会本地烧到期，收到可靠死亡时补齐。
            if (deathType == (int)Actor.DeathType.fire && p.character != null)
            {
                p.character.IsBurnt = true;
                if (!p.character.IsSliced && p.character.anim && !p.character.anim.GetBool("IsFalling"))
                {
                    p.character.anim.SetBool("IsBurnt", true);
                }
            }

            gm.gameState = prevState;
            // 客机先检测到的环境死亡由主机补发给其他客机，击杀归属只读主机。
            if (Session.Role == NetRole.Host) ReportDeath(p, (byte)remoteId, deathType);

            if (p.actorState != Actor.ActorState.Dead)
            {
                Plugin.Log.LogInfo($"Die 仍未生效，强制设为死亡（原状态 {p.actorState}）");
                p.actorState = Actor.ActorState.Dead;
            }
        }
    }
}
