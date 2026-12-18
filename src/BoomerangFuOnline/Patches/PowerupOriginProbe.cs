using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 道具来源探针。
    ///
    /// 现象：联机时场上会冒出一个 power=None 的"金色飞镖"，
    /// 而单机人机打十几局从来不出 —— 怀疑是我们 mod 自己造出来的。
    ///
    /// 这里在 Powerup 启用时打一次调用堆栈，能直接看出是谁创建了它：
    ///   · 堆栈里出现 LevelManager.AttemptToSpawnPowerup → 游戏正常生成
    ///   · 堆栈里出现我们的类（DiscSync / ObstacleSync / PowerupSync） → mod 的锅
    /// </summary>
    [HarmonyPatch(typeof(Powerup), "OnEnable")]
    internal static class PowerupOriginProbe
    {
        private static int _count;

        private static void Postfix(Powerup __instance)
        {
            if (__instance == null || _count >= 8)
            {
                return;
            }
            _count++;

            var p = __instance.transform.position;
            var stack = System.Environment.StackTrace ?? "";
            var lines = stack.Split('\n');

            // 只留前 12 层，够看清来源
            var sb = new System.Text.StringBuilder();
            sb.Append($"[道具来源] 第{_count}个 位置=({p.x:F1},{p.y:F1}) ");
            sb.Append($"类型={__instance.power} 名={__instance.name}");
            sb.Append(" 调用链:");
            int kept = 0;
            for (int i = 0; i < lines.Length && kept < 12; i++)
            {
                var line = lines[i].Trim();
                if (line.Length == 0)
                {
                    continue;
                }
                if (line.Contains("PowerupOriginProbe") || line.Contains("HarmonyLib"))
                {
                    continue;
                }
                sb.Append(" | ").Append(line);
                kept++;
            }
            Plugin.Log.LogInfo(sb.ToString());
        }
    }
}
