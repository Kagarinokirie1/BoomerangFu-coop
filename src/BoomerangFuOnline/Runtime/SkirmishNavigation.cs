using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 只供混战自动输入。用角色的实际半径探路，短时缓存拐点，不改角色或地图的位置。
    internal static class SkirmishNavigation
    {
        private const float Step = 1.25f;
        private const int Limit = 160;
        private static readonly Vector2[] Points = new Vector2[Limit];
        private static readonly int[] Parent = new int[Limit];
        private static readonly float[] Cost = new float[Limit];
        private static readonly System.Collections.Generic.HashSet<Vector2Int> Seen =
            new System.Collections.Generic.HashSet<Vector2Int>();
        private static readonly Vector2Int[] Directions = {
            Vector2Int.up, Vector2Int.right, Vector2Int.left, Vector2Int.down,
            new Vector2Int(1,1), new Vector2Int(-1,1), new Vector2Int(1,-1), new Vector2Int(-1,-1)
        };
        private static Vector2 _waypoint, _anchor;
        private static Player _target;
        private static float _since, _planAt, _checkAt, _lastProgress;
        private static int _escapes;

        internal static void Reset()
        {
            _target = null;
            _escapes = 0;
            _planAt = _since = _checkAt = _lastProgress = 0;
        }

        internal static void ClearPath(float t, int round)
        {
            if (_since > 0)
                Plugin.Log.LogInfo($"[混战绕障] 回合={round} 槽={SlotMap.MySlotInHostView} 恢复直路 耗时={t - _since:F2}");
            Reset();
        }

        internal static bool Direct(Player me, Vector2 from, Vector2 to)
        {
            Vector2 delta = to - from;
            float radius = Mathf.Max(0.1f, me.physicsColliderRadius * 0.92f);
            if (Physics2D.CircleCast(from, radius, delta.normalized, delta.magnitude, me.obstacleLayer)) return false;
            var lm = Singleton<LevelManager>.Instance;
            for (float d = 0.8f; d < delta.magnitude; d += 0.8f)
                if (lm.IsPointOnHazard(from + delta.normalized * d)) return false;
            return true;
        }

        internal static Vector2 Detour(Player me, Player target, float t, int round)
        {
            Vector2 from = me.transform.position;
            if (_since == 0)
            {
                _since = _lastProgress = t;
                _anchor = from;
                _checkAt = t + 1;
                Plugin.Log.LogInfo($"[混战绕障] 回合={round} 槽={SlotMap.MySlotInHostView} 开始={t:F2} 位置={from} 目标={(Vector2)target.transform.position}");
            }
            bool stuck = t >= _checkAt && Vector2.Distance(from, _anchor) < 0.65f;
            if (t >= _checkAt)
            {
                if (!stuck) _lastProgress = t;
                if (t - _lastProgress > 5f && !me.IsFrozen && !me.IsStunned)
                {
                    Plugin.Log.LogError($"[混战脱困] 回合={round} 槽={SlotMap.MySlotInHostView} 连续五秒未能绕开障碍 位置={from}");
                    _lastProgress = t;
                }
                _anchor = from;
                _checkAt = t + 1;
            }
            if (stuck || target != _target || t >= _planAt || Vector2.Distance(from, _waypoint) < 0.45f)
            {
                _target = target;
                _waypoint = Plan(me, from, target.transform.position, stuck);
                _planAt = t + (stuck ? 0.35f : 0.24f);
                if (stuck)
                {
                    _escapes++;
                    Plugin.Log.LogInfo($"[混战脱困] 回合={round} 槽={SlotMap.MySlotInHostView} 次数={_escapes} 位置={from} 拐点={_waypoint}");
                }
            }
            return (_waypoint - from).normalized;
        }

        // 向目标优先展开附近的可走格，找到直路后回溯到当前能走到的最远拐点。
        private static Vector2 Plan(Player me, Vector2 from, Vector2 goal, bool stuck)
        {
            var lm = Singleton<LevelManager>.Instance;
            Seen.Clear();
            Seen.Add(Vector2Int.zero);
            Points[0] = from;
            Cost[0] = 0;
            int count = 1, best = 0;
            float nearest = float.MaxValue;
            while (count < Limit)
            {
                int i = -1;
                float min = float.MaxValue;
                for (int j = 0; j < count; j++)
                    if (Cost[j] < min) { i = j; min = Cost[j]; }
                if (i < 0) break;
                Cost[i] = float.MaxValue;
                var point = Points[i];
                if (i > 0 && Direct(me, point, goal)) { best = i; break; }
                var index = Vector2Int.RoundToInt((point - from) / Step);
                foreach (var dir in Directions)
                {
                    var next = index + dir;
                    if (Seen.Contains(next)) continue;
                    Vector2 p = from + (Vector2)next * Step;
                    if (!lm.IsInBounds(p) || lm.IsPointOnHazard(p) || !Direct(me, point, p)) continue;
                    Seen.Add(next);
                    float distance = Vector2.Distance(p, goal);
                    if (distance < nearest) { nearest = distance; best = count; }
                    Points[count] = p;
                    Parent[count] = i;
                    Cost[count] = distance + 0.35f * Vector2.Distance(from, p);
                    if (++count == Limit) break;
                }
            }
            while (best > 0 && Parent[best] != 0 && !Direct(me, from, Points[best]))
                best = Parent[best];
            if (!stuck && best != 0) return Points[best];

            // 被物理推挤到紧贴墙面时，起点的圆形扫掠也可能命中墙，改查出口净空。
            for (int i = 0; i < Directions.Length; i++)
            {
                var dir = (Vector2)Directions[(i + _escapes) % Directions.Length];
                var p = from + dir.normalized * 2f;
                if (lm.IsInBounds(p) && !lm.IsPointOnHazard(p) &&
                    !Physics2D.Linecast(from, p, me.obstacleLayer) &&
                    !Physics2D.OverlapCircle(p, me.physicsColliderRadius, me.obstacleLayer)) return p;
            }
            return Points[best];
        }
    }
}
