using System.Collections.Generic;
using System.Text;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    internal static partial class DiscSync
    {
        private static void TraceThrow(Disc d)
        {
            if (d == null)
            {
                return;
            }
            _throwTraces[d] = Time.realtimeSinceStartup;
            _throwTraceSteps[d] = 0;
        }

        private static void TickThrowTraces()
        {
            if (_throwTraces.Count == 0)
            {
                return;
            }
            var now = Time.realtimeSinceStartup;
            var done = new List<Disc>();
            foreach (var kv in _throwTraces)
            {
                var d = kv.Key;
                if (d == null)
                {
                    done.Add(kv.Key);
                    Plugin.Log.LogWarning("[投掷追踪] 镖已销毁");
                    continue;
                }
                float age = now - kv.Value;
                int steps = _throwTraceSteps.TryGetValue(d, out int s) ? s : 0;
                if (age >= steps * 0.2f && steps < 6)
                {
                    _throwTraceSteps[d] = steps + 1;
                    var t = d.transform;
                    Plugin.Log.LogInfo(
                        $"[投掷追踪] t={age:F2}s 位置=({t.position.x:F2},{t.position.y:F2}) " +
                        $"速度={d.velocity.magnitude:F2} 状态={d.movement} 主人={(d.DiscOwner != null ? d.DiscOwner.playerID.ToString() : "无")} " +
                        $"碰撞={((d.GetComponent<Collider2D>() != null) ? "有" : "无")} 层={d.gameObject.layer}");
                }
                if (age > 1.4f)
                {
                    done.Add(d);
                }
            }
            for (int i = 0; i < done.Count; i++)
            {
                _throwTraces.Remove(done[i]);
                _throwTraceSteps.Remove(done[i]);
            }
        }

        private static GameObject _retrievePfxTemplate;

        private static System.Reflection.FieldInfo _drillField;
        private static System.Reflection.FieldInfo _burnField;
        private static System.Reflection.FieldInfo _slimeField;

        /// <summary>
        /// 读 Disc 上的私有 bool 字段（isBurning / isSliming）。
        ///
        /// 这两个才是"这一帧要不要往地上铺火/铺冰"的真实判据（Disc.cs:692 / 704 里
        /// 还夹着离主人距离、速度 > 9、是否多镖等一堆条件）。客机靠影子镖自己推算永远会差一截
        /// （实测：主机身前是干净的，客机身前那段在烧），所以直接由主机下发。
        /// </summary>
        private static bool IsFlagOn(Disc d, ref System.Reflection.FieldInfo cache, string fieldName)
        {
            try
            {
                if (cache == null)
                {
                    cache = typeof(Disc).GetField(
                        fieldName,
                        System.Reflection.BindingFlags.Instance
                        | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Public);
                }
                if (cache != null && cache.GetValue(d) is bool b)
                {
                    return b;
                }
            }
            catch { }
            return false;
        }

        private static int _alignDiag;
        /// <summary>每颗本地镖上一次匹配到的主机位置/时刻（2.9.13 速度收敛用）。</summary>
        private static readonly System.Collections.Generic.Dictionary<int, Vector3> _ownLastPos =
            new System.Collections.Generic.Dictionary<int, Vector3>();
        private static readonly System.Collections.Generic.Dictionary<int, float> _ownLastTime =
            new System.Collections.Generic.Dictionary<int, float>();

        /// <summary>主机上报的"我方镖"位置缓存（2.9.12 就近配对用）。</summary>
        private static readonly System.Collections.Generic.List<Vector3> _ownTargets =
            new System.Collections.Generic.List<Vector3>(8);
        /// <summary>贴位后的免纠偏截止时刻（2.9.8）。</summary>
        private static float _alignSkipUntil;
        private static int _hostShadowDiag;
        private static int _shadowDiagSeq;

        /// <summary>
        /// 客机本机的真镖按主机下发的我方状态做位置纠偏（2.6.5）。
        ///
        /// 现状是本地预测 + 主机判定，但缺了标准做法里的第三件：回放纠偏。
        /// 于是同一颗镖两边各飞各的，越飞越偏 —— 表现就是
        ///   1) 客机看到镖穿过主机，主机那边却没判定（它用的是自己那份）；
        ///   2) 主机屏幕上凭空多出一颗客机的镖（也是它那份）。
        ///
        /// 这里让本地这颗往主机位置收敛：小偏差平滑拉，大偏差直接贴。
        /// 判定仍然只在主机那份上做，本地这颗依旧只负责表现。
        /// </summary>
        /// <summary>已隐藏渲染的本地镖（instanceID）。</summary>
        private static readonly System.Collections.Generic.HashSet<int> _hiddenLocalDiscs =
            new System.Collections.Generic.HashSet<int>();

        /// <summary>
        /// 客机：把自己那颗真镖的**渲染**关掉，画面上完全用主机下发的影子镖（2.9.28）。
        ///
        /// 本地真镖仍然保留 —— 输入、拾取、回收判定都还靠它（判定权仍在主机，
        /// 回收会通过 DiscRecycled 报给主机）。只是不再显示，避免"本地那份"和"主机那份"同屏。
        /// 之前分裂镖为什么没法对齐：两边各自分裂出一批迷你镖，位置天然不同；
        /// 现在客机看到的每一颗（含迷你镖）都来自主机的 DiscState。
        /// </summary>
        private static void HideLocalDiscRenderers(Player local)
        {
            if (local == null || local.thrownDiscs == null)
            {
                return;
            }
            for (int i = 0; i < local.thrownDiscs.Count; i++)
            {
                var d = local.thrownDiscs[i];
                if (d == null)
                {
                    continue;
                }
                int id = d.GetInstanceID();
                if (!_hiddenLocalDiscs.Add(id))
                {
                    continue;
                }
                try
                {
                    var rs = d.GetComponentsInChildren<Renderer>(true);
                    for (int k = 0; k < rs.Length; k++)
                    {
                        if (rs[k] != null)
                        {
                            rs[k].enabled = false;
                        }
                    }
                    Plugin.Log.LogInfo($"[镖同步] 隐藏本地镖渲染（改用主机下发的影子）owner={d.DiscOwner?.playerID}");
                }
                catch { }
            }
        }

        /// <summary>上一帧本地镖数量（2.9.39 用来检测"镖消失了"）。</summary>
        private static int _lastLocalDiscCount;
        private static float _lastLocalGoneAt;

        /// <summary>
        /// 客机：本地那颗镖消失的那一刻起，1.75 秒后手上补一颗（2.9.39）。
        ///
        /// 为什么用"数量变化"而不是 GetPickedUp：客机上那条路根本不触发
        /// （2.9.30~2.9.36 六次实测，[镖回收] 在客机 0 条），所以只能在最外层看数量。
        /// 延迟取原版值：Grenade.cs:77 respawnTime = 1.75f → parentDisc.Explode(1.75f)
        /// → DiscOwner.RespawnDisc(1.75f)，也就是"炸掉之后 1.75 秒手上恢复"。
        /// </summary>
        private static void CheckLocalDiscGone(Player local)
        {
            if (local == null || local.thrownDiscs == null)
            {
                return;
            }
            int now = local.thrownDiscs.Count;
            if (_lastLocalDiscCount > 0 && now < _lastLocalDiscCount)
            {
                if (Time.realtimeSinceStartup - _lastLocalGoneAt > 0.4f
                    && local.HasDiscs + local.pendingDiscs < 2
                    && local.actorState != Actor.ActorState.Dead)
                {
                    _lastLocalGoneAt = Time.realtimeSinceStartup;
                    try
                    {
                        local.RespawnDisc(1.75f);
                        Plugin.Log.LogInfo(
                            $"[镖同步] 客机镖消失（{_lastLocalDiscCount} → {now}）→ 1.75 秒后手上补一颗");
                    }
                    catch { }
                }
            }
            _lastLocalDiscCount = now;
        }
    }
}
