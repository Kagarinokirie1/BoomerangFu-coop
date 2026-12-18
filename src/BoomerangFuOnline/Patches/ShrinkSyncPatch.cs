using BoomerangFuOnline.Net;
using BoomerangFuOnline.Runtime;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 缩圈由主机主导。
    ///
    /// 原版 GameManager 在 suddenDeath 时间到、或者道具 ShrinkingBounds 被捡时调
    ///     LevelManager.StartShrinkingLevelBoundary(targetPos, ...)
    /// 而 targetPos 来自 GetRandomPointInLevelBounds() —— 每台机器各自随机。
    /// 于是两边的圈往不同位置收，最后能站的地方都不一样（实测：主机这边还有地、客机那边已经掉下去）。
    ///
    /// 这里：主机触发时把中心点发下去；客机不自己开始缩圈，只执行主机下发的那个点。
    /// </summary>
    [HarmonyPatch(typeof(LevelManager), "StartShrinkingLevelBoundary")]
    internal static class ShrinkSyncPatch
    {
        private static bool Prefix(Vector3 targetPos)
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
            {
                return true;   // 单机照旧
            }

            if (plugin.Session.Role == NetRole.Host)
            {
                plugin.Session.SendShrink(targetPos.x, targetPos.y);
                Plugin.Log.LogInfo($"[缩圈同步] 主机开始缩圈，中心点已下发 ({targetPos.x:F2},{targetPos.y:F2})");
                return true;
            }

            // 客机：正在按主机下发的点执行（这一路要放行），其余一律拦掉。
            if (NetSyncBehaviour.ApplyingHostShrink)
            {
                return true;
            }
            Plugin.Log.LogInfo("[缩圈同步] 客机不自己开始缩圈，等主机下发中心点");
            return false;
        }
    }
}
