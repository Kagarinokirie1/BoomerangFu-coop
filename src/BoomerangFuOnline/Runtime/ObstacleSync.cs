using BoomerangFuOnline.Net;
using System.Collections.Generic;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    /// <summary>
    /// 活动障碍物同步（旋转滚筒、移动平台这类）。
    ///
    /// 两个坑都踩过了：
    ///   1) 只按 MovingObstacle 基类找，结果场景里另有 AutoRotate / PolygonRotation 等驱动件；
    ///   2) 两边收集到的**数量不一样**（实测主机 4 个、客机 3 个），按数组下标对齐必然错位。
    ///
    /// 所以这里用「层级路径」当唯一键（同一份关卡预制体，路径是稳定的），
    /// 主机按路径播报，客机按路径找回自己的那一个。
    /// </summary>
    internal static partial class ObstacleSync
    {
        private sealed class Entry
        {
            public string Key;
            public uint Id;
            public Motion Extra;
            public MonoBehaviour Comp;
            /// <summary>真正要同步的那个 Transform（通常是父级，整体旋转/移动的挂点）。</summary>
            public Transform SyncT;
            /// <summary>
            /// 是否需要同步位置。
            /// WobblyObstacle 这类只是"原地整体旋转"，位置是固定的 —— 同步位置反而会把
            /// 它从预制体摆好的地方拉走（实测：客机那边有一块木头直接跑离原位）。
            /// 只有真正会平移的（MovingFloor / MovingObstacle）才需要同步位置。
            /// </summary>
            public bool SyncPos;
            /// <summary>是否同步角度（带 IgnoreParentRotation 的物体不放角度）</summary>
            public bool SyncRot;
            public float LastZ;
            public float LastZTime;
            public bool HasLastZ;
            /// <summary>主机发来的目标位置/角度，每帧平滑追过去。</summary>
            public Vector3 TargetPos;
            public Quaternion ParentRot;
            public bool HasTarget;
        }

        private static Entry[] _cache;
        private static float _timer;
        private static int _lastSeq = -1;
        private static int _cacheLevel = -1;
        internal static void Reset()
        {
            _cache = null;
            _cacheLevel = -1;
            _lastSeq = -1;
            _timer = 0;
            WorldSync.Reset();
        }
        public static void Tick(OnlineSession session, float dt)
        {
            if (session == null || !session.Connected || !session.WorldReady)
            {
                _cache = null;
                return;
            }

            var gm = Singleton<GameManager>.Instance;
            if (gm == null)
            {
                _cache = null;
                return;
            }
            if (gm.gameState != GameManager.GameState.Playing &&
                gm.gameState != GameManager.GameState.Paused &&
                gm.gameState != GameManager.GameState.TransitionIn)
            {
                _cache = null;
                return;
            }

            int lvId = LevelId();
            if (_cache == null || lvId != _cacheLevel)
            {
                _cacheLevel = lvId;
                m_isClient = session.Role == NetRole.Client;
                _cache = Collect();
                if (_cache != null && _cache.Length > 0)
                {
                    Plugin.Log.LogInfo($"[障碍物] {session.Role} 收集到 {_cache.Length} 个:");
                    for (int k = 0; k < _cache.Length; k++)
                    {
                        DumpObject(_cache[k]);
                    }
                    if (session.Role == NetRole.Client)
                    {
                        // 禁掉这个物体上【所有】会自己动的组件。
                        // 只禁用收集到的那一个不够：同一个机关上常常还挂着
                        // AutoRotate / Animator / 别的驱动，它们照样每帧把位置拉回原位，
                        // 表现就是"一帧同步、一帧跳回"，来回闪。
                        for (int i = 0; i < _cache.Length; i++)
                        {
                            var go = _cache[i].Comp != null ? _cache[i].Comp.gameObject : null;
                            if (go == null)
                            {
                                continue;
                            }
                            var comps = go.GetComponents<MonoBehaviour>();
                            for (int c = 0; c < comps.Length; c++)
                            {
                                var mb = comps[c];
                                if (mb == null || mb == _cache[i].Comp)
                                {
                                    continue;
                                }
                                var tn = mb.GetType().Name;
                                if (tn.Contains("MovingObstacle") || tn.Contains("Rotating") ||
                                    tn == "AutoRotate" || tn == "PolygonRotation" ||
                                    tn.Contains("Spinner") || tn.Contains("Rotator") ||
                                    tn.Contains("WobblyObstacle") || tn.Contains("MovingFloor"))
                                {
                                    mb.enabled = false;
                                }
                            }
                            // Animator 在 LateUpdate 之后求值，会把位置再写一遍
                            var anim = go.GetComponent<Animator>();
                            if (anim != null && anim.enabled)
                            {
                                anim.enabled = false;
                            }

                            // 关键：InterpolatedTransform 每帧把位置写回"上一物理步记录的位置"。
                            // 之前在客机自己的角色上就栽过这个 —— 屏幕上动的是幻影、真身被钉住。
                            // 这里同一个坑：机关的 InterpolatedTransform 是开着的，
                            // 我写一次位置，它下一秒就写回去，于是画面一帧对一帧错、来回闪。
                            var it = go.GetComponent<InterpolatedTransform>();
                            if (it != null && it.enabled)
                            {
                                it.enabled = false;
                            }
                            var itu = go.GetComponent<InterpolatedTransformUpdater>();
                            if (itu != null && itu.enabled)
                            {
                                itu.enabled = false;
                            }

                            _cache[i].Comp.enabled = false;
                        }
                    }
                }
            }

            if (_cache == null || _cache.Length == 0)
            {
                return;
            }

            if (session.Role == NetRole.Host)
            {
                if (!NetworkClock.Due(ref _timer, dt, 1f / 60f)) return;
                int n = _cache.Length;
                if (_keys == null || _keys.Length < n * 2)
                {
                    _keys = new uint[Mathf.Max(n * 2, 64)];
                    _data = new float[Mathf.Max(n * 6, 192)];
                }
                for (int i = 0; i < n; i++)
                {
                    CollectState(_cache[i], _data, _keys, i);
                }
                foreach (var entry in _cache)
                    if (entry.Extra != null) entry.Extra.Collect(_keys, _data, n++);
                session.SendObstacleState(_keys, _data, n);
                return;
            }

            // 客机的应用放在 LateUpdate（ApplyLate），这里只做主机发送
            if (session.Role == NetRole.Client)
            {
                return;
            }
        }

        /// <summary>每帧只应用一次（onPreCull 可能被多个相机触发）</summary>
        private static int _lastAppliedFrame = -1;

        /// <summary>
        /// 客机：在渲染前的最后一刻应用。
        ///
        /// Update 里写会被机关的驱动覆盖，LateUpdate 里写还是被 Animator 覆盖
        /// （Animator 在 LateUpdate 之后求值）。所以挂到 Camera.onPreCull ——
        /// 那是整帧最后一个还能改 Transform 的时机，改完立刻渲染。
        /// </summary>
        public static void ApplyBeforeRender(OnlineSession session)
        {
            if (_lastAppliedFrame == Time.frameCount)
            {
                return;
            }
            _lastAppliedFrame = Time.frameCount;
            ApplyLate(session);
            Smooth();
            if (_cache != null && session != null && session.Role == NetRole.Client && session.WorldReady && session.Connected)
                foreach (var entry in _cache) entry.Extra?.Apply(session);
            DiagSpin();
            if (ScenarioCheck.TestSpawn) SpawnProbe.BeforeRender(session);
            if (ScenarioCheck.TestRoller) RollerScenario.BeforeRender();
        }

        public static void ApplyLate(OnlineSession session)
        {
            if (session == null || !session.Connected || session.Role != NetRole.Client)
            {
                return;
            }
            if (session.ObstacleSeq == _lastSeq || session.ObstacleCount <= 0)
            {
                return;
            }
            _lastSeq = session.ObstacleSeq;

            int applied = 0;
            if (_cache == null) return;
            foreach (var target in _cache)
            {
                if (target.Comp == null || !session.TryPose(target.Id, out var pose)) continue;
                target.TargetPos = new Vector3(pose.X, pose.Y, target.Comp.transform.localPosition.z);
                target.ParentRot = Quaternion.Euler(0f, 0f, pose.Angle);
                target.HasTarget = true;
                applied++;
            }

            if (_applyDiag++ % 120 == 0)
            {
                Plugin.Log.LogInfo($"[障碍物] 客机应用 {applied}/{_cache.Length} 个");
            }
        }

        /// <summary>
        /// 每帧把障碍物平滑推向目标位置。
        ///
        /// 光靠 60Hz 播报仍然是"每帧一个离散点"，快速旋转的部件看起来还是跳。
        /// 这里在两次播报之间补间，位置和角度都连续 —— 代价是引入约 1 帧延迟，
        /// 肉眼基本看不出来，但顺滑度差别很明显。
        /// </summary>
        public static void Smooth()
        {
            if (_cache == null || _cache.Length == 0)
            {
                return;
            }
            // 0.45 约等于 2~3 帧收敛；太小会拖影，太大等于直接跳
            const float k = 0.45f;
            for (int i = 0; i < _cache.Length; i++)
            {
                var e = _cache[i];
                if (e == null || e.Comp == null || !e.HasTarget)
                {
                    continue;
                }
                var t = e.SyncT != null ? e.SyncT : (e.Comp != null ? e.Comp.transform : null);
                if (t == null)
                {
                    continue;
                }
                // 只改这块木板自己的局部量，父级一概不碰
                var curLocal = t.localPosition;
                var nextLocal = Vector3.Lerp(curLocal, e.TargetPos, k);
                t.localPosition = new Vector3(nextLocal.x, nextLocal.y, curLocal.z);

                if (e.SyncRot)
                {
                    // 只做相位微调，绝不硬设。
                    //
                    // 硬设的后果是"某一帧突然跳到另一个朝向"；完全不设又会两边相位漂移。
                    // 这里每帧朝目标角度靠一小步，本地的自转仍然主导，
                    // 差值被慢慢吃掉，视觉上看不出任何跳变。
                    // 1.6.5 的写法：局部角度直接对齐（相位完全正确，代价是底座会翻）
                    var curEuler = t.localEulerAngles;
                    t.localEulerAngles = new Vector3(curEuler.x, curEuler.y, e.ParentRot.eulerAngles.z);
                }
            }
        }

        private static int _applyDiag;

        /// <summary>
        /// 探测 Spinner 那一层的角度变化，找出到底谁在改它。
        ///
        /// 每帧记录角度；如果单帧变化超过 15°（正常自转远不会这么猛），
        /// 就打印前后值和该物体上所有组件，说明有第三方在硬写角度。
        /// </summary>
        public static void DiagSpin()
        {
            if (_cache == null)
            {
                return;
            }
            float now = Time.realtimeSinceStartup;
            for (int i = 0; i < _cache.Length; i++)
            {
                var e = _cache[i];
                if (e == null || e.SyncT == null || e.SyncRot)
                {
                    continue;   // 只看不同步角度的（也就是当前这种情况）
                }
                float z = e.SyncT.localEulerAngles.z;
                if (!e.HasLastZ)
                {
                    e.LastZ = z;
                    e.HasLastZ = true;
                    e.LastZTime = now;
                    continue;
                }
                float dz = Mathf.Abs(Mathf.DeltaAngle(e.LastZ, z));
                if (dz > 15f && _spinDiag++ < 20)
                {
                    var sb = new System.Text.StringBuilder();
                    sb.Append($"[旋转诊断] {e.Key} 单帧跳 {dz:F1}° ({e.LastZ:F1}→{z:F1}) 组件:");
                    var comps = e.SyncT.GetComponents<Component>();
                    for (int c = 0; c < comps.Length; c++)
                    {
                        if (comps[c] == null) { continue; }
                        var beh = comps[c] as Behaviour;
                        sb.Append(" ").Append(comps[c].GetType().Name);
                        if (beh != null) { sb.Append(beh.enabled ? "(开)" : "(关)"); }
                    }
                    var par = e.SyncT.parent;
                    if (par != null)
                    {
                        sb.Append(" 父级=").Append(par.name).Append(" z=").Append(par.localEulerAngles.z.ToString("F1"));
                    }
                    Plugin.Log.LogInfo(sb.ToString());
                }
                e.LastZ = z;
                e.LastZTime = now;
            }
        }

        private static int _spinDiag;
    }
}
