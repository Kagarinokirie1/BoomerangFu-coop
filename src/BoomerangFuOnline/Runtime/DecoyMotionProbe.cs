using System.Collections.Generic;
using System.Text;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    /// <summary>
    /// 2.25.109：伪装分身「到底谁在动」探针（交接文档十二期 §3.4 第 1 步）。
    ///
    /// 2.25.108 第一轮结论（B=Host / C=Client，本地双开）：
    ///   · 差=0.000 全程成立 —— 我们写完之后**没有任何别的脚本再写根 transform**
    ///     （Animator root motion / FixedUpdate / LateUpdate 全部排除）；
    ///   · 10 Hz 采样下根轨迹是平滑曲线（主机侧 1 秒极差最大 13.8，也是平滑大范围移动，不是瞬时跳变）；
    ///   · 树节点极差那几行恒为 0.000 —— 那是探针自己的 bug：每秒打印前先 Rebuild 把窗口清零了。
    /// 所以第二轮做三件事：① 修 Rebuild 时机（子物体极差才是真的）；② 加 180 Hz 帧间抖动统计
    /// （「跳」若在帧级，10 Hz 根本看不见）；③ 加本机分身普查（同名多实例 = 两个可视分身互相打架）。
    ///
    /// 开关：BepInEx\config\bfo_decoy_probe.flag（独立于 bfo_verbose.flag）。只读，不改任何行为。
    /// </summary>
    internal static class DecoyMotionProbe
    {
        public static bool Enabled { get; private set; }

        private const float RootInterval = 0.1f;
        private const float TreeInterval = 1f;
        private const int RootLineCap = 900;
        private const int TreeLineCap = 200;
        private const int MaxNodes = 48;
        private const int MaxDepth = 4;
        private const int TreeTopN = 8;
        private const float MoveEpsilon = 0.002f;

        private sealed class Range
        {
            public float Min;
            public float Max;
            public bool Any;

            public void Add(float v)
            {
                if (!Any)
                {
                    Min = v;
                    Max = v;
                    Any = true;
                    return;
                }
                if (v < Min)
                {
                    Min = v;
                }
                if (v > Max)
                {
                    Max = v;
                }
            }

            public float Span { get { return Any ? Max - Min : 0f; } }

            public void Reset()
            {
                Any = false;
                Min = 0f;
                Max = 0f;
            }
        }

        private sealed class Node
        {
            public Transform T;
            public string Path;
            public int Depth;
            public bool It;
            public bool Itu;
            public bool Anim;
            public bool AnimOn;
            public bool Rb;
            public bool RbSim;
            public readonly Range Ly = new Range();
            public float PrevLy;
            public bool HasPrev;
            public readonly Range Step = new Range();
            public int Flips;
            public int BigSteps;
            public float Sign = 1f;
        }

        private static readonly List<Node> _nodes = new List<Node>(MaxNodes);
        private static readonly List<Node> _tmp = new List<Node>(MaxNodes);
        private static readonly Range _rHost = new Range();
        private static readonly Range _rWrite = new Range();
        private static readonly Range _rLeft = new Range();
        private static readonly Range _rRootX = new Range();

        private static readonly Range _rRootStep = new Range();
        private static int _rootBigSteps;
        private static int _rootFlips;
        private static int _rootStillFrames;   // 2.25.110：|Δ|≤0.005 的帧数（修前 ~120/s，修后应≈0
        private static float _rootPrevY;
        private static bool _rootHasPrev;
        private static float _rootSign = 1f;
        private static int _frames;

        private static float _rootAt;
        private static float _treeAt;
        private static int _rootLines;
        private static int _treeLines;
        private static float _lastWroteY;
        private static bool _lastWrote;
        private static bool _built;
        private static float _noLocalAt;
        private static int _noLocalLines;

        private static float _hostAt;
        private static int _hostLines;
        private static int _hostSamples;
        private static readonly Range _rHostY = new Range();
        private static readonly List<int> _hostSlots = new List<int>(8);
        private static int _hostDuplicates;

        public static void Load()
        {
            try
            {
                Enabled = System.IO.File.Exists(System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "bfo_decoy_probe.flag"));
                if (Enabled)
                {
                    Plugin.Log.LogWarning("[分身动诊断] 已开启 v2（bfo_decoy_probe.flag）：10Hz 根部 + 180Hz 帧间 + 1Hz 全层级");
                }
            }
            catch
            {
            }
        }

        /// <summary>客机每帧：local 是本机真分身，hostY 是主机下发的权威 y，leftY 是本帧开头的残留 y。</summary>
        public static void ClientSample(Decoy local, float hostY, float leftY, float wroteY, bool wrote, int bufCount)
        {
            if (!Enabled || local == null)
            {
                return;
            }
            try
            {
                float now = Time.realtimeSinceStartup;
                var pos = local.transform.position;
                _rHost.Add(hostY);
                _rLeft.Add(leftY);
                _rRootX.Add(pos.x);
                if (wrote)
                {
                    _rWrite.Add(wroteY);
                }

                _frames++;
                if (_rootHasPrev)
                {
                    float d = pos.y - _rootPrevY;
                    float ad = Mathf.Abs(d);
                    _rRootStep.Add(ad);
                    if (ad <= 0.005f)
                    {
                        _rootStillFrames++;
                    }
                    if (ad > 0.05f)
                    {
                        _rootBigSteps++;
                        float s = d > 0f ? 1f : -1f;
                        if (s != _rootSign)
                        {
                            _rootFlips++;
                            _rootSign = s;
                        }
                    }
                }
                _rootPrevY = pos.y;
                _rootHasPrev = true;

                if (!_built)
                {
                    RebuildNodes(local);
                }
                SampleNodes();

                if (now - _rootAt >= RootInterval && _rootLines < RootLineCap)
                {
                    _rootAt = now;
                    _rootLines++;
                    var ai = local.GetComponent<DecoyAI>();
                    float diff = _lastWrote ? leftY - _lastWroteY : 0f;
                    Diag.ProbeLog(string.Format(
                        "[分身动诊断] #{0} t={1:F1} 写入y={2:F3} 留y={3:F3} 差={4} 权威y={5:F3} 根=({6:F2},{7:F2}) 帧Δ={8} 状态={9} AI={10} 演员={11} 出界={12} 样本={13}",
                        _rootLines, now, wroteY, leftY,
                        diff.ToString("+0.000;-0.000;0.000"),
                        hostY, pos.x, pos.y,
                        _rRootStep.Any ? _rRootStep.Max.ToString("0.000") : "0.000",
                        local.actorState, ai != null && ai.enabled ? 1 : 0, local.enabled ? 1 : 0,
                        local.isOutOfBounds ? 1 : 0, bufCount));
                }

                if (now - _treeAt >= TreeInterval && _treeLines < TreeLineCap)
                {
                    _treeAt = now;
                    _treeLines++;
                    PrintTree(now);
                    ResetWindow();
                    _built = false;
                }

                if (wrote)
                {
                    _lastWroteY = wroteY;
                    _lastWrote = true;
                }
            }
            catch
            {
            }
        }

        /// <summary>主机每帧（60Hz 下发时调用，内部 1 秒一行）。</summary>
        public static void HostSample(byte slot, float y, bool alive, int decoyCount)
        {
            if (!Enabled)
            {
                return;
            }
            try
            {
                _rHostY.Add(y);
                _hostSamples++;
                if (!_hostSlots.Contains(slot))
                {
                    _hostSlots.Add(slot);
                }
                else
                {
                    _hostDuplicates++;
                }
                float now = Time.realtimeSinceStartup;
                if (now - _hostAt < TreeInterval || _hostLines >= TreeLineCap)
                {
                    return;
                }
                _hostAt = now;
                _hostLines++;
                Diag.ProbeLog(string.Format(
                    "[分身动诊断] 主机 槽={0} 存活={1} y={2:F3} 1秒极差={3:F3} 样本={4} 分身数={5} 本秒同槽={6}",
                    slot, alive ? 1 : 0, y, _rHostY.Span, _hostSamples, decoyCount, _hostDuplicates));
                _rHostY.Reset();
                _hostSamples = 0;
                _hostSlots.Clear();
                _hostDuplicates = 0;
            }
            catch
            {
            }
        }

        /// <summary>主机说本槽有分身，但本机场上找不到（「客机没有分身」那一类）。</summary>
        public static void NoLocal(byte slot, float hostY)
        {
            if (!Enabled)
            {
                return;
            }
            try
            {
                float now = Time.realtimeSinceStartup;
                if (now - _noLocalAt < TreeInterval)
                {
                    return;
                }
                _noLocalAt = now;
                if (_noLocalLines++ < 30)
                {
                    Diag.ProbeLog(string.Format("[分身动诊断] 本机无分身 槽={0} 权威y={1:F3}", slot, hostY));
                }
            }
            catch
            {
            }
        }

        private static void ResetWindow()
        {
            _rHost.Reset();
            _rWrite.Reset();
            _rLeft.Reset();
            _rRootX.Reset();
            _rRootStep.Reset();
            _rootBigSteps = 0;
            _rootFlips = 0;
            _rootStillFrames = 0;
            _rootHasPrev = false;
            _rootSign = 1f;
            _frames = 0;
            for (int i = 0; i < _nodes.Count; i++)
            {
                var n = _nodes[i];
                n.Ly.Reset();
                n.Step.Reset();
                n.Flips = 0;
                n.BigSteps = 0;
                n.HasPrev = false;
                n.Sign = 1f;
            }
        }

        private static void RebuildNodes(Decoy local)
        {
            _nodes.Clear();
            Collect(local.transform, "", 0);
            _built = true;
        }

        private static void Collect(Transform t, string path, int depth)
        {
            if (t == null || _nodes.Count >= MaxNodes || depth > MaxDepth)
            {
                return;
            }
            var n = new Node();
            n.T = t;
            n.Path = path.Length == 0 ? t.name : path + "/" + t.name;
            n.Depth = depth;
            var it = t.GetComponent<InterpolatedTransform>();
            n.It = it != null && it.enabled;
            var itu = t.GetComponent<InterpolatedTransformUpdater>();
            n.Itu = itu != null && itu.enabled;
            var anim = t.GetComponent<Animator>();
            if (anim != null)
            {
                n.Anim = true;
                n.AnimOn = anim.enabled;
            }
            var rb = t.GetComponent<Rigidbody2D>();
            if (rb != null)
            {
                n.Rb = true;
                n.RbSim = rb.simulated;
            }
            _nodes.Add(n);
            for (int i = 0; i < t.childCount; i++)
            {
                Collect(t.GetChild(i), n.Path, depth + 1);
            }
        }

        private static void SampleNodes()
        {
            for (int i = 0; i < _nodes.Count; i++)
            {
                var n = _nodes[i];
                if (n.T == null)
                {
                    continue;
                }
                float ly = n.T.localPosition.y;
                n.Ly.Add(ly);
                if (n.HasPrev)
                {
                    float d = ly - n.PrevLy;
                    float ad = Mathf.Abs(d);
                    n.Step.Add(ad);
                    if (ad > 0.05f)
                    {
                        n.BigSteps++;
                        float s = d > 0f ? 1f : -1f;
                        if (s != n.Sign)
                        {
                            n.Flips++;
                            n.Sign = s;
                        }
                    }
                }
                n.PrevLy = ly;
                n.HasPrev = true;
            }
        }

        private static void PrintTree(float now)
        {
            var gm = Singleton<GameManager>.Instance;
            int localDecoys = 0;
            var ids = new StringBuilder(64);
            if (gm != null && gm.activeDecoys != null)
            {
                for (int i = 0; i < gm.activeDecoys.Count; i++)
                {
                    var d = gm.activeDecoys[i];
                    if (d == null)
                    {
                        continue;
                    }
                    if (d.owner != null && d.owner.playerID == 0)
                    {
                        localDecoys++;
                        if (ids.Length > 0)
                        {
                            ids.Append(",");
                        }
                        ids.Append(d.GetInstanceID());
                    }
                }
            }

            Diag.ProbeLog(string.Format(
                "[分身动诊断] 1秒极差 权威={0:F3} 写入={1:F3} 留={2:F3} 根x={3:F3} 帧数={4} 帧间Δ最大={5:F3} Δ>0.05帧={6} 静止帧={11} 反转={7} 本机分身={8}[{9}] 场上={10}",
                _rHost.Span, _rWrite.Span, _rLeft.Span, _rRootX.Span,
                _frames, _rRootStep.Max, _rootBigSteps, _rootFlips,
                localDecoys, ids.Length == 0 ? "无" : ids.ToString(),
                gm != null && gm.activeDecoys != null ? gm.activeDecoys.Count : -1,
                _rootStillFrames));

            _tmp.Clear();
            for (int i = 0; i < _nodes.Count; i++)
            {
                _tmp.Add(_nodes[i]);
            }
            _tmp.Sort((a, b) => b.Ly.Span.CompareTo(a.Ly.Span));

            var sb = new StringBuilder(360);
            sb.Append("[分身动诊断] 节点位移前").Append(TreeTopN).Append("（节点=").Append(_nodes.Count).Append("）：");
            int shown = 0;
            for (int i = 0; i < _tmp.Count && shown < TreeTopN; i++)
            {
                var n = _tmp[i];
                if (n.Ly.Span < MoveEpsilon && shown > 0)
                {
                    continue;
                }
                if (shown > 0)
                {
                    sb.Append("；");
                }
                sb.Append(n.Path).Append(" ly=").Append(n.T != null ? n.T.localPosition.y.ToString("F3") : "无");
                sb.Append(" 极差=").Append(n.Ly.Span.ToString("F3"));
                sb.Append(" 帧Δ=").Append(n.Step.Max.ToString("F3"));
                sb.Append(" 反转=").Append(n.Flips);
                sb.Append(" IT=").Append(n.It ? 1 : 0).Append(" ITU=").Append(n.Itu ? 1 : 0);
                sb.Append(" Anim=").Append(n.Anim ? (n.AnimOn ? 1 : 0) : 0).Append(" RB=").Append(n.Rb ? (n.RbSim ? 1 : 0) : 0);
                shown++;
            }
            if (shown == 0)
            {
                sb.Append("全部静止");
            }
            Diag.ProbeLog(sb.ToString());

            for (int i = 0; i < _nodes.Count; i++)
            {
                var n = _nodes[i];
                if (!n.Anim || n.T == null)
                {
                    continue;
                }
                var anim = n.T.GetComponent<Animator>();
                if (anim == null)
                {
                    continue;
                }
                AnimatorStateInfo st = anim.GetCurrentAnimatorStateInfo(0);
                Diag.ProbeLog(string.Format(
                    "[分身动诊断] 动画 {0} 启用={1} rootmotion={2} 层0=({3}) k={4:F2} 速度={5:F2} bodyY={6:F3}",
                    n.Path, anim.enabled ? 1 : 0, anim.applyRootMotion ? 1 : 0,
                    st.shortNameHash, st.normalizedTime, st.speed, anim.bodyPosition.y));
            }
        }
    }
}
