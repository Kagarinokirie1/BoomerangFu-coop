using System.Collections.Generic;
using System.Text;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    internal static partial class DiscSync
    {
        private static void AlignOwnDiscs(OnlineSession session, int id)
        {
            // 2.7.0 的 A/B 实验结论：把这里短路之后箭头照样两边都看不到 →
            // 「4.2 瞄准箭头」与 2.6.5 的纠偏无关，纠偏本身保留（4.8 靠它）。
            if (session == null || session.Role != NetRole.Client || session.PeerDiscCount <= 0)
            {
                return;
            }
            var local = FindPlayer(id);
            if (local == null || local.thrownDiscs == null)
            {
                return;
            }
            if (local.thrownDiscs.Count == 0)
            {
                return;
            }
            // 2.9.45：不再隐藏本地镖渲染。隐藏会让纠偏把镖拉回主人身上 → 原地回收 → 无限扔。

            _ownTargets.Clear();
            for (int i = 0; i < session.PeerDiscCount; i++)
            {
                var st = session.PeerDiscs[i];
                // ★ 2.25.21：st.OwnerId 是**主机视角**槽，RemotePlayerId 是**本端**槽，
                // 2 人时两者都是 1 所以碰巧相等；三开时 P3 自己的镖会对不上，
                // 于是"自己的镖"永远找不到宿主，纠偏失效。
                int myHostSlot = SlotMap.Unmirror(id);
                if (st.OwnerId != myHostSlot || (st.Visible & 1) == 0)
                {
                    continue;
                }
                _ownTargets.Add(new Vector3(st.X, st.Y, 0f));
            }
            if (_ownTargets.Count == 0)
            {
                return;
            }

            for (int idx = 0; idx < local.thrownDiscs.Count; idx++)
            {
                var d = local.thrownDiscs[idx];
                if (d == null)
                {
                    continue;
                }
                if (Vector2.Distance((Vector2)local.transform.position, (Vector2)d.transform.position) < 3f)
                {
                    if (_alignDiag < 20)
                    {
                        _alignDiag++;
                        Plugin.Log.LogInfo("[镖纠偏] 镖已进入回手范围（<3 格），本帧跳过纠偏");
                    }
                    continue;
                }
                bool retrievingNow = false;
                try
                {
                    retrievingNow = (local.retrieveCharge > 0f)
                                    || (d.movement == Projectile.Movement.Returning);
                }
                catch { }
                if (retrievingNow)
                {
                    continue;
                }
                if (Time.realtimeSinceStartup < _alignSkipUntil)
                {
                    continue;
                }
                // 就近配对：在这颗镖附近找主机上报的位置
                var cur = d.transform.position;
                var target = new Vector3(cur.x, cur.y, cur.z);
                float dist = float.MaxValue;
                for (int k = 0; k < _ownTargets.Count; k++)
                {
                    float dd = Vector2.Distance((Vector2)cur, (Vector2)_ownTargets[k]);
                    if (dd < dist)
                    {
                        dist = dd;
                        target = new Vector3(_ownTargets[k].x, _ownTargets[k].y, cur.z);
                    }
                }

                try
                {
                    int vid = d.GetInstanceID();
                    float nowT = Time.realtimeSinceStartup;
                    Vector3 prevPos;
                    float prevT;
                    if (_ownLastPos.TryGetValue(vid, out prevPos) && _ownLastTime.TryGetValue(vid, out prevT))
                    {
                        float dt = nowT - prevT;
                        if (dt > 0.004f && dt < 0.4f)
                        {
                            Vector3 hostVel = (target - prevPos) / dt;
                            // 只接受合理区间（镖速一般 20~130 格/秒），异常值丢弃
                            if (hostVel.magnitude > 1f && hostVel.magnitude < 260f)
                            {
                                d.velocity = Vector2.Lerp(d.velocity, new Vector2(hostVel.x, hostVel.y), 0.2f);
                            }
                        }
                    }
                    _ownLastPos[vid] = target;
                    _ownLastTime[vid] = nowT;
                }
                catch { }

                if (dist > 6f)
                {
                    d.transform.position = target;
                    _alignSkipUntil = Time.realtimeSinceStartup + 0.35f;
                    if (_alignDiag < 20)
                    {
                        _alignDiag++;
                        Plugin.Log.LogInfo($"[镖纠偏] 本地镖 #{idx} 偏差 {dist:F2} 格 → 真分叉，贴位（0.35 秒内不再纠）");
                    }
                    // 只处理最近的一颗就收手，避免一次贴多颗造成连锁闪动
                    return;
                }
                // 2.9.10：0.8 格以上的轻推（Lerp 0.08）整段去掉。
                // 这颗镖是纯本地模拟，每帧被推一点点就是"抖动/瞬移"的直接来源。
            }
        }

        /// <summary>在影子镖的层级里按名字关键字找一个粒子系统（找不到返回 null）。</summary>
        private static ParticleSystem FindPfx(GameObject go, string keyword)
        {
            if (go == null)
            {
                return null;
            }
            try
            {
                var all = go.GetComponentsInChildren<ParticleSystem>(true);
                for (int i = 0; i < all.Length; i++)
                {
                    if (all[i] != null && all[i].name.ToLowerInvariant().Contains(keyword))
                    {
                        return all[i];
                    }
                }
            }
            catch { }
            return null;
        }

        /// <summary>
        /// 主人是不是正在召回这颗镖（2.4.73）。
        ///
        /// 原版 Disc.Update 里召回光圈 retrievePFX 的开关条件就是
        ///     movement != Squished &amp;&amp; DiscOwner != null &amp;&amp; DiscOwner.retrieveCharge &gt; 0
        /// 影子镖没有 Disc，这段永远不跑 —— 所以客机看不到召回光圈。
        /// </summary>
        private static bool IsOwnerRetrieving(Disc d)
        {
            try
            {
                return d.DiscOwner != null && d.DiscOwner.retrieveCharge > 0f;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>Disc.isDrilling 是私有的，反射读一次缓存起来。</summary>
        private static bool IsDrilling(Disc d)
        {
            try
            {
                if (_drillField == null)
                {
                    _drillField = typeof(Disc).GetField(
                        "isDrilling",
                        System.Reflection.BindingFlags.Instance
                        | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Public);
                }
                if (_drillField != null && _drillField.GetValue(d) is bool b)
                {
                    return b;
                }
            }
            catch { }
            return false;
        }
        // 清空上一回合的投掷预测和场上镖序号。
        internal static void ResetRound()
        {
            _lastSeq = -1;
            System.Array.Clear(LocalThrowCount, 0, LocalThrowCount.Length);
            _sendTimer = 0;
        }

        /// <summary>代理通过 RespawnDisc 补到手上的次数（主机侧，仅诊断用）。</summary>
        internal static int ProxyRespawnCount;

        /// <summary>客机自己扔过多少次（用来和主机确认数对齐，见 ApplyHandsAuthority）。</summary>
        internal static readonly int[] LocalThrowCount = new int[SlotMap.MaxSlots];

        /// <summary>v8.2：代理的手上镖数由主机权威维护（RemoteInputSource 不再按客机上报覆盖）。</summary>
        internal static bool HostOwnsHands = true;

    }
}
