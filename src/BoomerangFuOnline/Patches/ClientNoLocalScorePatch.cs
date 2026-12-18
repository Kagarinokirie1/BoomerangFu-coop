using BoomerangFuOnline.Net;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 客机不本地记分（2.4.85）。
    ///
    /// 现象：主机一次自杀都没有，客机的结算行上却多出一个骷髅头（自杀标记），
    /// 而且两边点数对不上。
    ///
    /// 根因：除了主机每 4Hz 发下来的 Scores 包，客机本地也在跑记分逻辑 ——
    /// 代理死亡时本地 Player.Die → GameManager.AddPlayerSuicide/AddPlayerKill，
    /// 于是客机的 matchScores 里被本地多加了一笔，和主机下发的值来回打架。
    ///
    /// 判定权在主机：分数的唯一来源就是 Scores 包（NetSyncBehaviour.ApplyScores）。
    /// </summary>
    [HarmonyPatch(typeof(GameManager), "AddPlayerSuicide")]
    internal static class ClientNoLocalSuicidePatch
    {
        private static int _logged;

        private static bool Prefix()
        {
            if (!AuthorityUtil.IsClientSide)
            {
                return true;
            }
            if (_logged < 5)
            {
                _logged++;
                Plugin.Log.LogInfo("[比分同步] 客机本地不记自杀（分数只听主机的 Scores 包）");
            }
            return false;
        }
    }

    [HarmonyPatch(typeof(GameManager), "AddPlayerKill")]
    internal static class ClientNoLocalKillPatch
    {
        private static int _logged;

        private static bool Prefix()
        {
            if (!AuthorityUtil.IsClientSide)
            {
                return true;
            }
            if (_logged < 5)
            {
                _logged++;
                Plugin.Log.LogInfo("[比分同步] 客机本地不记击杀（分数只听主机的 Scores 包）");
            }
            return false;
        }
    }
}
