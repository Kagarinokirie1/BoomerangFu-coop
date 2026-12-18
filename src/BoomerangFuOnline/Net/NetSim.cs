using System;
using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace BoomerangFuOnline.Net
{
    internal static class NetSim
    {
        public static int LatencyMs { get; private set; }
        public static int JitterMs { get; private set; }
        public static int LossPercent { get; private set; }
        /// <summary>2.25.83：**突发丢包长度**。真实公网丢包是成串的，孤立丢包占比很低。</summary>
        public static int BurstLength { get; private set; } = 1;
        /// <summary>2.25.83：**双向**（发送侧也按同样概率丢）。事件包只在真丢时才丢，单向注入常常撞不到。</summary>
        public static bool BothDirections { get; private set; }
        public static int MaxFps { get; private set; }
        public static bool Enabled => LatencyMs > 0 || JitterMs > 0 || LossPercent > 0;

        private static readonly System.Random Rnd = new System.Random(20251211);

        // 仅断流专项主动设置，跨线程读取单调时钟。重建 UDP 端口不会提前结束模拟。
        private static long _resumeAt;
        internal static bool Offline
        {
            get
            {
                long until = System.Threading.Interlocked.Read(ref _resumeAt);
                return until != 0 && until > System.Diagnostics.Stopwatch.GetTimestamp();
            }
        }
        internal static void InterruptForTest(int seconds) => System.Threading.Interlocked.Exchange(ref _resumeAt,
            System.Diagnostics.Stopwatch.GetTimestamp() + (long)seconds * System.Diagnostics.Stopwatch.Frequency);

        /// <summary>启动时读一次开关文件。读不到就是关。</summary>
        public static void Load()
        {
            LatencyMs = 0;
            JitterMs = 0;
            LossPercent = 0;
            try
            {
                var path = Path.Combine(BepInEx.Paths.ConfigPath, "bfo_netsim.flag");
                if (!File.Exists(path))
                {
                    return;
                }
                var text = File.ReadAllText(path);
                var pos = new List<int>();
                foreach (var raw in text.Split(new[] { ' ', '	', ',', ';', '\r', '\n' }, StringSplitOptions.RemoveEmptyEntries))
                {
                    var t = raw.Trim();
                    if (t.Length == 0)
                    {
                        continue;
                    }
                    var eq = t.IndexOf('=');
                    if (eq > 0)
                    {
                        var k = t.Substring(0, eq).Trim().ToLowerInvariant();
                        int v;
                        if (!int.TryParse(t.Substring(eq + 1).Trim(), out v))
                        {
                            continue;
                        }
                        if (k == "latency" || k == "lat")
                        {
                            LatencyMs = v;
                        }
                        else if (k == "jitter" || k == "jit")
                        {
                            JitterMs = v;
                        }
                        else if (k == "loss")
                        {
                            LossPercent = v;
                        }
                        else if (k == "burst")
                        {
                            BurstLength = v;
                        }
                        else if (k == "both")
                        {
                            BothDirections = v != 0;
                        }
                        else if (k == "fps")
                        {
                            MaxFps = v;
                        }
                    }
                    else
                    {
                        int v;
                        if (int.TryParse(t, out v))
                        {
                            pos.Add(v);
                        }
                    }
                }
                if (pos.Count >= 1)
                {
                    LatencyMs = pos[0];
                }
                if (pos.Count >= 2)
                {
                    JitterMs = pos[1];
                }
                if (pos.Count >= 3)
                {
                    LossPercent = pos[2];
                }
                if (LatencyMs < 0)
                {
                    LatencyMs = 0;
                }
                if (JitterMs < 0)
                {
                    JitterMs = 0;
                }
                if (LossPercent < 0)
                {
                    LossPercent = 0;
                }
                if (LossPercent > 90)
                {
                    LossPercent = 90;
                }
                if (MaxFps > 0)
                {
                    Application.targetFrameRate = MaxFps;   // 模拟较低帧率
                }
                if (BurstLength < 1)
                {
                    BurstLength = 1;
                }
                if (Enabled)
                {
                    Plugin.Log.LogWarning(string.Format(
                        "[网络模拟] 已开启 单向延迟={0}ms 抖动={1}ms 丢包={2}% 突发={3} 双向={4} 帧率上限={5}（删掉 bfo_netsim.flag 重启即关）",
                        LatencyMs, JitterMs, LossPercent, BurstLength, BothDirections ? 1 : 0, MaxFps));
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("[网络模拟] 读开关失败：" + ex.Message);
            }
        }

        /// <summary>这个包要晚多久进队列（毫秒）。抖动只会往后加，不会提前。</summary>
        public static int DelayMs()
        {
            if (JitterMs <= 0)
            {
                return LatencyMs;
            }
            return LatencyMs + Rnd.Next(JitterMs + 1);
        }

        private static int _burstLeft;
        private static readonly object _dropLock = new object();

        /// <summary>
        /// 这个包要不要当丢包扔掉。
        ///
        /// 2.25.83：改成**突发模型** —— 命中一次就连续丢 BurstLength 个包。
        /// 真实公网（尤其过了 frp 隧道）几乎不会孤立地丢一个，都是连着丢一串；
        /// 而「扔镖事件包」这种东西只要丢一个就整回合废掉，所以突发才是能复现的形态。
        /// </summary>
        public static bool ShouldDrop()
        {
            if (LossPercent <= 0)
            {
                return false;
            }
            lock (_dropLock)
            {
                if (_burstLeft > 0)
                {
                    _burstLeft--;
                    return true;
                }
                if (Rnd.Next(100) < LossPercent)
                {
                    _burstLeft = BurstLength - 1;
                    return true;
                }
                return false;
            }
        }
    }
}
