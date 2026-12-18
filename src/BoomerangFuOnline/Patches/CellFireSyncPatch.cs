using BoomerangFuOnline.Net;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 主机铺火格子时，把坐标发给客机（2.9.17）。
    ///
    /// 火格子是 CellManager.RegisterCell(CellType.Fire, ...)，主机本地一格格铺：
    ///   · 火镖飞过的地面（Disc 的路径）
    ///   · 着火的人走路时脚下（Actor.cs:787）
    /// 客机以前完全没有这条下行，所以主机着火走路在客机视角是"干干净净走过来的"。
    /// 这里在主机侧拦一次，把坐标发下去；客机收到后自己 RegisterCell 一格。
    /// 只发 Fire，不发 Ice（Ice 已有自己的同步路径，另行处理）。
    /// </summary>
    [HarmonyPatch(typeof(CellManager), "RegisterCell")]
    internal static class CellFireSyncPatch
    {
        private static float _lastX = float.NaN;
        private static float _lastY = float.NaN;
        private static float _lastAt;

        private static void Postfix(CellManager.CellType cellType, UnityEngine.Vector2 worldPosition, float duration)
        {
            if (cellType != CellManager.CellType.Fire)
            {
                return;
            }
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || plugin.Session.Role != NetRole.Host)
            {
                return;
            }
            // 去重：同一格 0.3 格以内、0.05 秒以内不重复发（RegisterCell 会被多处调用）
            float now = UnityEngine.Time.realtimeSinceStartup;
            if (!float.IsNaN(_lastX)
                && now - _lastAt < 0.05f
                && UnityEngine.Vector2.Distance(new UnityEngine.Vector2(_lastX, _lastY), worldPosition) < 0.3f)
            {
                return;
            }
            _lastX = worldPosition.x;
            _lastY = worldPosition.y;
            _lastAt = now;
            plugin.Session.SendCellFire(worldPosition.x, worldPosition.y, duration);
        }
    }
}
