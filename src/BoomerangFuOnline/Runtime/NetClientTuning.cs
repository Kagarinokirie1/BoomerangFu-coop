using System;
using System.IO;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    internal static class NetClientTuning
    {
        /// <summary>100 / 80 / 60 ms 三档，索引越大越激进。</summary>
        private static readonly float[] Tiers = { 0.10f, 0.08f, 0.06f };

        private static readonly string ConfigPath = Path.Combine(
            BepInEx.Paths.ConfigPath, "bfo_client_tuning.cfg");

        /// <summary>true = 按实测抖动自动选档；false = 用手动档（面板上的三个按钮）。</summary>
        public static bool Auto = true;

        /// <summary>当前生效的档位索引（0=100 1=80 2=60）；自动模式下由 Tick 维护。</summary>
        public static int TierIndex { get; private set; }

        // ★ 施密特触发（进入/离开阈值不对称）+ 停留时间。
        //
        // 第一版只做了「连续 2 次采样」的滞回，自测立刻翻车：
        // Tick 是每帧调的，而抖动是 100 ms 才更新一次 → 「连续 2 帧」= 33 ms，等于没有滞回，
        // 抖动在 12~16 ms 之间游走时档位就在 60/80 之间来回跳（日志里 5 秒跳一次，双向）。
        // 现在改成：进入某档要「抖到足够低」，离开要「抖到足够高」，且两次切换至少隔 3 秒。
        // 判据用**抖动峰值**（窗口最大 RTT 跳变），不是均值：缓冲要盖住最坏那一次。
        // 阈值按「机型+链路」留了余量：进入低档比退出更严（Enter < Leave）。
        // ★ 2.25.89：**默认不再用 100 ms。**
        //
        // 100 是早期为了掩盖插值不足留的保守值（见 docs\设计-客机平滑与预测.md 那阵子），
        // 后来抖动/追帧问题修掉了，但档位一直没回头收敛。实测数据（异地 61 ms / 抖动 11.5 / 峰值 19.3）
        // 根本不需要 100 —— 它等于凭空多给对手 100 ms 的钝感。
        // 现在：正常只用 80 / 60 两档；只有网络真的烂（峰值 ≥45 ms 或丢包 ≥10%）才**应急**退到 100。
        private const float Enter60 = 10f;    // 峰值 < 10 ms 才敢用 60 ms
        private const float Leave60 = 16f;    // 峰值 ≥ 16 ms 就从 60 降走
        private const float Enter80 = 30f;    // 峰值 < 30 ms 用 80 ms
        private const float EmergencyPeak = 45f;   // 峰值 ≥ 45 ms → 应急回 100
        // 20%（不是 10%）：2.25.89 自测抓到的坑 —— 突发丢包时 5 秒窗口的丢包率能瞬间跳到 12%，
        // 10% 的门槛会让档位在 80↔100 之间来回跳（和自动档第一版那个毛病一样）。
        private const float EmergencyLoss = 20f;   // 丢包 ≥ 20% → 应急回 100
        private const float DwellSeconds = 3f;

        private static int _candidateTier = -1;
        private static float _stableSeconds;
        private static float _sinceSwitch;
        private static float _target = 0.10f;

        public static float CurrentMs => NetSyncBehaviour.InterpDelay * 1000f;

        /// <summary>2.25.81：面板要显示「自动档凭什么选这一档」—— 判据是**峰值**不是均值。</summary>
        public static float LastPeakMs { get; private set; } = -1f;
        /// <summary>目标档（毫秒）。自动模式下由峰值决定，手动模式下等于当前档。</summary>
        public static float TargetMs => _target * 1000f;

        public static void Load()
        {
            try
            {
                if (!File.Exists(ConfigPath))
                {
                    TierIndex = 0;
                    _target = Tiers[0];
                    NetSyncBehaviour.InterpDelay = Tiers[0];
                    return;
                }
                bool restoreAuto = false;
                int manualTier = 0;
                foreach (var raw in File.ReadAllLines(ConfigPath))
                {
                    var line = raw.Trim();
                    if (line.Length == 0 || line.StartsWith("#"))
                    {
                        continue;
                    }
                    var eq = line.IndexOf('=');
                    if (eq <= 0)
                    {
                        continue;
                    }
                    var k = line.Substring(0, eq).Trim().ToLowerInvariant();
                    var v = line.Substring(eq + 1).Trim();
                    if (k == "auto")
                    {
                        restoreAuto = v == "1" || v.ToLowerInvariant() == "true";
                    }
                    else if (k == "interp")
                    {
                        if (float.TryParse(v, System.Globalization.NumberStyles.Float,
                                System.Globalization.CultureInfo.InvariantCulture, out float saved))
                        {
                            // Save 写入秒，保留早期手填整数毫秒的配置。
                            manualTier = NearestTier(saved > 1f ? saved / 1000f : saved);
                        }
                    }
                }
                Auto = restoreAuto;
                // 自动档从保守值起步，档号和实际目标必须一致，避免稳定后仍停在 100 毫秒。
                TierIndex = Auto ? 0 : manualTier;
                NetSyncBehaviour.InterpDelay = _target = Tiers[TierIndex];
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("[回放] 读配置失败：" + ex.Message);
            }
        }

        public static void Save()
        {
            try
            {
                var text = "# Boomerang Fu Online 客户端手感配置（自动生成，可手改）\n"
                           + "# auto=1 按实测抖动自动选档；auto=0 用 interp 指定的档位\n"
                           + "auto=" + (Auto ? "1" : "0") + "\n"
                           + "interp=" + Tiers[TierIndex].ToString("0.00",
                               System.Globalization.CultureInfo.InvariantCulture) + "\n";
                File.WriteAllText(ConfigPath, text);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("[回放] 写配置失败：" + ex.Message);
            }
        }

        /// <summary>施密特触发：当前档 + 抖动峰值 → 想去的档（不能来回跳）。</summary>
        private static int Decide(float peak, float loss)
        {
            bool emergency = peak >= EmergencyPeak || loss >= EmergencyLoss;
            if (emergency)
            {
                return 0;   // 只有这里会用到 100（应急）
            }
            if (TierIndex == 0)
            {
                // 从应急态回来：先落到 80，稳一会儿再由 80 决定要不要继续降
                return 1;
            }
            if (TierIndex == 2)
            {
                return peak >= Leave60 ? 1 : 2;
            }
            // 现在 80：峰值够小就继续降到 60
            return peak < Enter60 ? 2 : 1;
        }

        private static int NearestTier(float seconds)
        {
            int best = 0;
            float bestDiff = float.MaxValue;
            for (int i = 0; i < Tiers.Length; i++)
            {
                var d = Mathf.Abs(Tiers[i] - seconds);
                if (d < bestDiff)
                {
                    bestDiff = d;
                    best = i;
                }
            }
            return best;
        }

        /// <summary>手动设档（面板按钮）。会自动把 Auto 关掉并落盘。</summary>
        public static void SetManual(int tier)
        {
            if (tier < 0 || tier >= Tiers.Length)
            {
                return;
            }
            Auto = false;
            TierIndex = tier;
            _target = Tiers[tier];
            _stableSeconds = 0f;
            _sinceSwitch = 0f;
            _candidateTier = -1;
            Save();
            Plugin.Log.LogInfo(string.Format("[回放] 手动档 → {0:0}ms（已落盘）", _target * 1000f));
        }

        public static void SetAuto(bool on)
        {
            Auto = on;
            _stableSeconds = 0f;
            _sinceSwitch = 0f;
            _candidateTier = -1;
            Save();
            Plugin.Log.LogInfo("[回放] 自动档 = " + (on ? "开" : "关"));
        }

        /// <summary>按实测抖动决定目标档，然后平滑趋近。每帧调一次。</summary>
        public static void Tick(OnlineSession session)
        {
            float dt = Time.unscaledDeltaTime;

            _sinceSwitch += dt;
            if (Auto && session != null && session.Connected && session.RttMs > 0f)
            {
                // 峰值优先；第一窗口还没结算时退回均值（此时数值偏小，但 dwell 会兜住）
                float peak = session.JitterPeakMs >= 0f ? session.JitterPeakMs : session.JitterMs;
                LastPeakMs = peak;
                int want = Decide(peak, session.LossPercent);

                if (want == _candidateTier)
                {
                    _stableSeconds += dt;
                }
                else
                {
                    _candidateTier = want;
                    _stableSeconds = 0f;
                }

                // 想去的档要保持 3 秒，且距上次切换也满 3 秒，才真的换
                if (want != TierIndex && _stableSeconds >= DwellSeconds && _sinceSwitch >= DwellSeconds)
                {
                    int from = TierIndex;
                    TierIndex = want;
                    _target = Tiers[want];
                    _sinceSwitch = 0f;
                    _stableSeconds = 0f;
                    _candidateTier = -1;
                    Plugin.Log.LogInfo(string.Format(
                        "[回放] 自动切档 {0:0}ms → {1:0}ms（峰值={2:0.0}ms 抖动={3:0.0}ms rtt={4:0}ms loss={5:0.0}%）",
                        Tiers[from] * 1000f, _target * 1000f, peak, session.JitterMs,
                        session.RttMs, session.LossPercent));
                    Save();
                }
            }
            else if (!Auto)
            {
                _target = Tiers[TierIndex];
            }

            // 平滑趋近（指数，不瞬跳）
            float cur = NetSyncBehaviour.InterpDelay;
            float step = Mathf.Clamp01(dt * 2f);
            float next = cur + (_target - cur) * step;
            if (Mathf.Abs(next - _target) < 0.0005f)
            {
                next = _target;
            }
            NetSyncBehaviour.InterpDelay = next;
        }
    }
}
