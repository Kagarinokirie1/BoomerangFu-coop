using System;
using System.IO;

namespace BoomerangFuOnline
{
    /// <summary>
    /// 2.25.77 收口：**诊断日志总开关**。
    ///
    /// 排查期我们埋了一堆每帧/每几帧的诊断行（[持镖同步] 一次会话能到 3 万行，日志文件几百 MB，
    /// 既卡写盘又把真正有用的行埋掉）。正式版不该带这些，但删代码又会把下次排查的工具一起删掉。
    ///
    /// 折中：**代码全留，默认静音**。要排查时在游戏根目录放一个
    ///     BepInEx\config\bfo_verbose.flag
    /// 重启，所有 Diag.Log 立刻恢复（行为不变，只多日志）。
    ///
    /// 记一条规矩：以后新加的诊断行一律走 Diag.Log，不要直接 Plugin.Log.LogInfo ——
    /// 否则收口时又要满地找。
    /// </summary>
    internal static class Diag
    {
        /// <summary>true = 详细诊断日志全开（bfo_verbose.flag 存在时）。</summary>
        public static bool On { get; private set; }

        /// <summary>
        /// 2.25.108：**单项探针开关**（bfo_decoy_probe.flag）。
        /// 只开一项诊断时不碰 bfo_verbose.flag —— 否则 31 处高频日志一起开，
        /// 帧率本身被拖慢，反而干扰「分身一直跳」到底是表现问题还是性能问题的判读。
        /// </summary>
        public static bool Probe { get; private set; }

        public static void Load()
        {
            try
            {
                On = File.Exists(Path.Combine(BepInEx.Paths.ConfigPath, "bfo_verbose.flag"));
                Probe = File.Exists(Path.Combine(BepInEx.Paths.ConfigPath, "bfo_decoy_probe.flag"));
                if (On)
                {
                    Plugin.Log.LogWarning("[诊断] 详细日志已开启（记得排查完删掉 bfo_verbose.flag）");
                }
            }
            catch
            {
            }
        }

        public static void Log(string message)
        {
            if (On)
            {
                Plugin.Log.LogInfo(message);
            }
        }

        public static void Warn(string message)
        {
            if (On)
            {
                Plugin.Log.LogWarning(message);
            }
        }

        /// <summary>单项探针专用：Probe 或全量 On 任一成立就落盘（默认仍然静音）。</summary>
        public static void ProbeLog(string message)
        {
            if (Probe || On)
            {
                Plugin.Log.LogWarning(message);
            }
        }
    }
}
