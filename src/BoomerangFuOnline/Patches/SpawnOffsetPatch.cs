using BoomerangFuOnline.Net;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 出生点偏移不再干预，只在这里打一行"金镖生成条件"的诊断。
    ///
    /// 地图上的镖（含金镖）由 LevelManager 在关卡初始化时生成：
    ///     int num = Math.Min(level.discSpawnPoints.Count, GameManager.players.Count);
    ///     for (i &lt; num) discPrefab.Spawn(discSpawnPoints[i].position);
    /// 两边各自执行。客机一个都没有，说明它那边的两个 Count 里有一个是 0。
    /// </summary>
    [HarmonyPatch(typeof(LevelManager), "InitNewLevel")]
    internal static class SpawnOffsetPatch
    {
        private static void Prefix(ref int spawnPointOffset)
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
            {
                return;
            }

            var lm = Singleton<LevelManager>.Instance;
            var gm = Singleton<GameManager>.Instance;
            int spawnPts = -1;
            try
            {
                if (lm != null && lm.level != null)
                {
                    spawnPts = lm.level.discSpawnPoints != null ? lm.level.discSpawnPoints.Count : -1;
                }
            }
            catch { }

            int players = gm != null && gm.players != null ? gm.players.Count : -1;
            Plugin.Log.LogInfo(
                $"[金镖诊断] {plugin.Session.Role} 地图镖点={spawnPts} 玩家数={players} " +
                $"→ 应生成 {System.Math.Min(spawnPts < 0 ? 0 : spawnPts, players < 0 ? 0 : players)} 个");
        }
    }
}
