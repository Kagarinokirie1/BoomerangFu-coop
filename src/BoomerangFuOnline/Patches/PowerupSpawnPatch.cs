using BoomerangFuOnline.Net;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 客机不自己刷技能书，完全按主机的播报来。
    ///
    /// 原生 LevelManager.Update 会定期调 AttemptToSpawnPowerup()，里面
    ///     FindSuitablePowerupSpawnPoint(out point)   // 20 次 Random + 一片物理检测
    /// 是**本地随机**的：两边"能不能找到空地""刷出几本"本来就可能不同。
    /// PowerupSync 又按索引对齐，数量一漂就整排错位 ——
    /// 表现就是"主机刷出一本书，客机那边没有"。
    ///
    /// 所以客机这边把这条路彻底关掉，改为在 PowerupSync 里按主机播报的数量补齐。
    /// </summary>
    [HarmonyPatch(typeof(LevelManager), "AttemptToSpawnPowerup")]
    internal static class ClientNoPowerupSpawnPatch
    {
        private static bool Prefix()
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
            {
                return true;   // 单机照旧
            }
            // 只有主机自己刷，客机按播报补齐
            return plugin.Session.Role == NetRole.Host;
        }
    }
}
