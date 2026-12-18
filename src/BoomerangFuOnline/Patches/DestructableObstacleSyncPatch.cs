using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    // 破坏事件只由主机生成。客机使用事件指定的目标执行原版碎裂表现。
    [HarmonyPatch(typeof(DestructableObstacle), "Interact")]
    internal static class DestructableObstacleSyncPatch
    {
        private static bool Prefix()
        {
            var s = Plugin.Instance?.Session;
            return s == null || !s.Connected || s.Role != NetRole.Client || Runtime.WorldSync.ApplyingBreak;
        }

        private static void Postfix(DestructableObstacle __instance, Vector2 force)
        {
            try
            {
                var plugin = Plugin.Instance;
                if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
                {
                    return;
                }
                if (plugin.Session.Role != NetRole.Host)
                {
                    return;
                }
                if (__instance == null)
                {
                    return;
                }
                // TakeDamage 打碎之后会 SetActive(false)；还开着说明这一下没打碎（hitsLeft > 0）
                if (__instance.gameObject.activeSelf)
                {
                    return;
                }
                var pos = __instance.transform.position;
                // 2.25.119：带上层级路径 —— 客机优先按路径找，比「收紧到 0.35 的就近匹配」稳，
                // 也不会因为两端关卡不同（路径找不到）而静默错杀隔壁那个箱子。
                plugin.Session.SendObstacleBreak(new Vector2(pos.x, pos.y), force, WorldKey.Path(__instance.transform));
                Plugin.Log.LogInfo(
                    $"[障碍物同步] 主机打碎 {__instance.name} → 下发 ({pos.x:F2},{pos.y:F2}) 路径={WorldKey.Path(__instance.transform)}");
            }
            catch { }
        }
    }
}
