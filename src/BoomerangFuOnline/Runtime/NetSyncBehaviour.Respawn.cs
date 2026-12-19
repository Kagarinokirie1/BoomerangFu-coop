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
        /// 复活时把本地那套"落水状态机"清干净。
        ///
        /// 这就是"两朵水花"的第二朵：主机通知把代理放倒（水花一），
        /// 网络随即把它改回 Alive，可 isFalling / fallTimer 还停在落水里 ——
        /// Actor.Update 继续累加，0.33 秒后又判一次落水 → 第二朵水花。
        /// 表现层我们一条都不改，只把这两个字段归零，让它别再自己判第二次。
        /// </summary>
        internal static void ResetFallState(Player p, string where)
        {
            if (p == null)
            {
                return;
            }
            try
            {
                var t = typeof(Actor);
                var fFalling = t.GetField("isFalling",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                var fTimer = t.GetField("fallTimer",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                bool wasFalling = false;
                if (fFalling != null)
                {
                    wasFalling = fFalling.GetValue(p) is bool b && b;
                    fFalling.SetValue(p, false);
                }
                if (fTimer != null)
                {
                    fTimer.SetValue(p, 0f);
                }
                if (wasFalling)
                {
                    Plugin.Log.LogInfo($"[落水去重] {where} 代理 #{p.playerID} 复活时本地仍在落水状态，已清零（避免第二次水花）");
                }
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[落水去重] 清落水状态失败：" + ex.Message);
            }
        }

        private static void EnsureVisible(Player p, string where)
        {
            if (p == null || p.character == null)
            {
                return;
            }
            if (!p.character.IsVisible)
            {
                p.character.IsVisible = true;
                Plugin.Log.LogInfo($"[可见性] {where} 代理 #{p.playerID} 复活后保持隐身，已恢复显示");
            }
        }

        // ── 跳跃探针（临时，定位"客机开局两个人都跳两下"）──
        private float _jtUntil;
        private float _jtNext;
        private float _jtLastSelfY;
        private float _jtLastProxyY;
        private int _jtSelfId;
        private int _jtProxyId;

        // 原生复活协程可在 Update 和 LateUpdate 之间完成，必须在 Init 返回前挡住旧快照。
        internal void ProtectSelfRespawn(int id)
        {
            _locals[id].IgnoreUntil = Time.realtimeSinceStartup + 0.4f;
            _locals[id].DashUntil = 0f;
        }

        private void ApplyRespawnPos()
        {
            if (Session.Role != NetRole.Client || !Session.WorldReady) return;
            var gm = Singleton<GameManager>.Instance;
            if (gm == null || gm.players == null) return;
            foreach (var player in gm.players)
            {
                if (player == null) continue;
                int slot = SlotMap.Unmirror(player.playerID);
                if (Session.IsRescue(slot) && Session.TakeRespawn(slot, out var rescuePos))
                {
                    ApplyTeamRescue(player, rescuePos);
                    continue;
                }
                // 位置消息常比用于插值的存活快照早到。保留坐标到代理准备复活，避免等到超时。
                if (player.actorState == Actor.ActorState.Dead &&
                    (Session.IsLocal(player.playerID) || !_reviveHoldUntil.ContainsKey(player.playerID))) continue;
                if (Session.TakeRespawn(slot, out var pos))
                    PlaceRespawn(player, pos);
            }
        }

        private void PlaceRespawn(Player p, Vector2 pos)
        {
            int localId = p.playerID;
            // 代理也一样：摆完复活点后，回放缓冲里的旧位置还会把它拽回水里
            // （日志实测：摆到 (-20,-18) 之后下一帧又被拉回 (30.25,-16.14)，再落一次水）。
            // 摆到复活点之后，回放缓冲里还残留着"落水前"的那几帧。
            // 如果立刻又按网络位置覆盖，角色会被拉回死亡点、再跳过来 ——
            // 看起来就是"以一个极高的速度从水里飞回出生点"。给一小段豁免时间。
            if (Session.IsLocal(localId)) ProtectSelfRespawn(localId);
            // 代理同样要豁免（这段注释里的意思以前只作用于本体，代理其实没被保护）
            _proxySnapIgnoreUntil[localId] = Time.realtimeSinceStartup + 0.4f;
            EnsureVisible(p, "摆复活点时");
            p.transform.position = new Vector3(pos.x, pos.y, p.transform.position.z);
            var rb = p.GetComponent<Rigidbody2D>();
            if (rb != null)
            {
                rb.position = pos;
                rb.velocity = Vector2.zero;
            }
            // InterpolatedTransform 记住旧位置会把它拽回去
            var interp = p.GetComponent<InterpolatedTransform>();
            if (interp != null)
            {
                interp.ForgetPreviousTransforms();
            }
            Physics2D.SyncTransforms();

            Plugin.Log.LogInfo(
                $"[复活同步] 客机把 #{localId} 摆到主机指定复活点 ({pos.x:F2},{pos.y:F2})");

            // 这台代理正好在"等复活点"的话，现在就是兑现的时刻：
            // 位置已经摆好了，再一次性复活 + 恢复显示 —— 整个过程只有这一次位置变化。
            if (_reviveHoldUntil.Remove(localId))
            {
                ResetFallState(p, "复活点到达时");
                p.actorState = Actor.ActorState.Alive;
                _proxyState[localId] = Actor.ActorState.Alive;
                EnsureVisible(p, "复活点到达时");

                // 位置已经由上面摆好了，这里补的是**重生表现**：
                // Init(respawn:true) 会播 Appear 动画、起 1.5 秒无敌闪烁、
                // 0.43 秒后落地震屏（GroundSlam + Camera3D.Shake）—— 就是主机视角那套。
                // 以前客机只改 actorState，所以"直接出现在地上、不跳、不闪"。
                // Init 不动位置（位置是我们先摆的），只会把镖数清 0 再排队补一颗，
                // 下一帧持镖同步会按主机的值写回去。
                try
                {
                    p.Init(0, resetPowerups: false, respawn: true);
                    Plugin.Log.LogInfo($"[复活同步] 代理 #{localId} 摆完复活点后走原生重生（出现动画 + 无敌闪烁）");
                }
                catch (System.Exception exR)
                {
                    Plugin.Log.LogWarning("[复活同步] 代理重生表现失败：" + exR.Message);
                }
            }
        }

        /// <summary>2.25.40：这个代理现在是不是在挥刀窗口里（事件计数触发的那 0.22 秒）。
        /// 窗口内冻结所有动画参数写入，否则原生挥刀会被每帧的 SetInteger/SetFloat 打断。
        /// </summary>
        private bool IsSwinging(int pid)
        {
            float until;
            if (_attackUntil.TryGetValue(pid, out until) && Time.realtimeSinceStartup < until)
            {
                return true;
            }
            bool extOn;
            _proxyAttacking.TryGetValue(pid, out extOn);
            return extOn;
        }

        /// <summary>
        /// 2.25.40：**整段重写 —— 客机代理的挥刀改成直接调用原生 `Player.Attack()`。**
        ///
        /// 依据是 2.25.39 的探针（主机侧真人 #0 + 主机侧代理 #1，四刀）：
        ///   · 挥刀让 animator 进状态 482703084（长 0.533s，短名 hash 736151007），
        ///     先进一个 0.083s 的过渡态 -1786103247，再落到挥刀态；
        ///   · 同一帧 meleeTrailRight 开始播（播=1，粒=4 起步，t 一路涨到 0.49）；
        ///   · rightDisc / leftDisc 的 localEulerAngles **全程不变**（右 0,145,0 / 左 0,215,0），
        ///     世界坐标的变化只是角色在走 —— 说明没有任何代码在转手，
        ///     "挥刀"就是「状态 + 刀光」这两件事，没有第三条路。
        /// 这两件事在主机上都由同一行代码带出来：`Actor.Attack()`（SetFloat AttackSpeed
        /// → SetTrigger AttackRight → SetMeleeDiscs 联动 → Player.Attack 里 meleeTrail.Play）。
        /// 客机上以前是手搓 SetTrigger / CrossFade / Play 粒子，搓了九版都不像，
        /// 那就别再拆开凑，直接把原版那一整行叫过来。
        ///
        /// 副作用必须当场收回，否则客机本地会多算一次碰撞和位移：
        ///   · `meleeCollider` 关掉 —— 击杀是主机权威，客机这边只负责好看；
        ///   · `isLunging` 清掉 + 速度清零 —— 位置由快照驱动，
        ///     不能让代理在客机本地先冲一下再被快照拉回（那正是 2.25.x 里"瞬移"那类症状）。
        /// 按主机记录的手别临时设置攻击次数，双持第一刀为 2，右手为 1。
        /// </summary>
        private void PlayProxyAttack(int localSlot, bool left)
        {
            var gm = Singleton<GameManager>.Instance;
            if (gm == null) { return; }
            var target = FindPlayer(gm, localSlot);
            if (target == null)
            {
                Plugin.Log.LogWarning($"[挥刀同步] 找不到本地槽 {localSlot} 的代理");
                return;
            }
            _attackUntil[localSlot] = Time.realtimeSinceStartup + 0.22f;
            if (target.character == null || target.character.anim == null)
            {
                Plugin.Log.LogWarning($"[挥刀同步] 代理 #{target.playerID} character/anim 为空");
                return;
            }
            int beforeAttacks = target.attacksLeft;
            try
            {
                target.attacksLeft = left ? 2 : 1;
                bool ok = target.Attack();

                var anim = target.character.anim;
                string next = anim.IsInTransition(0)
                    ? anim.GetNextAnimatorStateInfo(0).shortNameHash.ToString()
                    : "无";
                Plugin.Log.LogInfo(
                    $"[挥刀同步] 代理 #{target.playerID} 调 Attack()={ok}" +
                    $" 剩攻(前)={beforeAttacks} 手={target.HasDiscs}" +
                    $" 态={anim.GetCurrentAnimatorStateInfo(0).shortNameHash} 下态={next}" +
                    $" 左手={left} 左光={target.meleeTrailLeft && target.meleeTrailLeft.isPlaying} 右光={target.meleeTrailRight && target.meleeTrailRight.isPlaying}");
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[挥刀同步] 代理调 Attack() 失败：" + ex.Message);
            }
            finally
            {
                target.attacksLeft = beforeAttacks;
                target.isLunging = false;
                target.velocity = Vector2.zero;
                if (target.meleeCollider) target.meleeCollider.enabled = false;
            }
        }

        private int _sampleRound, _generation;
        private float _sampleOffset;
        private void IngestSnapshot()
        {
            var snap = Session.LatestSnapshot;
            if (snap == null)
            {
                return;
            }
            if (Session.SnapshotSeq == _lastSnapshotSeq)
            {
                return;
            }
            _lastSnapshotSeq = Session.SnapshotSeq;

            if (snap.PlayerCount <= 0)
            {
                return;
            }

            float now = Time.realtimeSinceStartup;
            float offset = now - snap.SentTime;
            if (_snaps.Count == 0 || Mathf.Abs(offset - _sampleOffset) > 0.5f)
            {
                _snaps.Clear();
                _sampleOffset = offset;
            }
            else _sampleOffset = Mathf.Lerp(_sampleOffset, offset, 0.025f);
            float sample = snap.SentTime + _sampleOffset;
            if (_snaps.Count > 0) sample = Mathf.Max(sample, _snaps[_snaps.Count - 1].RecvTime + 0.0001f);
            var entry = new SnapEntry
            {
                RecvTime = sample,
                Players = new PlayerState[SlotMap.MaxSlots],
                Count = Mathf.Min(snap.PlayerCount, SlotMap.MaxSlots),
            };
            Array.Copy(snap.Players, entry.Players, entry.Count);
            _snaps.Add(entry);

            for (int id = 0; id < Session.LocalCount; id++) ApplyPeerKnockback(entry, id);

            // 丢掉过旧的帧，至少保留两帧供插值
            float cutoff = Time.realtimeSinceStartup - MaxBufferAge;
            while (_snaps.Count > 2 && _snaps[0].RecvTime < cutoff)
            {
                _snaps.RemoveAt(0);
            }
        }

        // ─────────────────── 客机：向主机权威位置收敛 ───────────────────

        /// <summary>收敛阈值：差这么多才拉，小于它视为网络抖动</summary>
        private const float ConvergeDeadZone = 0.15f;

        /// <summary>收敛速度（格/秒）。越小平滑越慢；6 大约 0.17 秒走完 1 格。</summary>
        private const float ConvergeSpeed = 6f;

        /// <summary>
        /// 客机侧：自己的位置向"主机模拟出来的我"收敛。
        ///
        /// 这才是让两边位置真正一致的做法 —— 之前的软纠正是主机追客机（方向反了，
        /// 追不上、只能把残差藏在死区里）。现在权威唯一：主机的代理位置。
        /// 本地预测照常跑，只有偏差超过 ConvergeDeadZone 才收敛，所以手感损失很小。
        /// </summary>

        /// <summary>
        /// 2.23.4：取**最新一帧**快照里「主机视角的我」的位置与速度（不插值、不减 100ms 延迟）。
        ///</summary>


        /// <summary>冲刺只有 ~0.25 秒，用 100ms 前的插值位置当目标会把轨迹压扁成「原地跳一下、再被拽过去」。</summary>
        private bool LatestSelfState(out Vector3 pos, out Vector2 vel)
        {
            pos = Vector3.zero;
            vel = Vector2.zero;
            try
            {
                var snap = Session != null ? Session.LatestSnapshot : null;
                if (snap == null || snap.PlayerCount <= 0)
                {
                    return false;
                }
                int id = Session.Role == NetRole.Host ? 0 : SlotMap.MySlotInHostView;   // 主机 players 列表里代表我的那个槽
                for (int i = 0; i < snap.PlayerCount; i++)
                {
                    var st = snap.Players[i];
                    if (st.Id != id)
                    {
                        continue;
                    }
                    pos = new Vector3(st.X, st.Y, 0f);
                    vel = new Vector2(st.VX, st.VY);
                    return true;
                }
            }
            catch { }
            return false;
        }
    }
}
