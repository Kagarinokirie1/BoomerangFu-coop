using BoomerangFuOnline.Net;
using BoomerangFuOnline.Runtime;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 主机每拾取一次道具，就把该玩家的"拾取计数" +1（随快照下发）。
    ///
    /// 光靠 Powerup 位掩码没法表达"同一个道具又生效了一次"：
    /// 连续捡两个"颠颠倒倒"时掩码不变，客机那个脚下计时圈就一直停在第一次的剩余时间上。
    /// </summary>
    [HarmonyPatch(typeof(Player), "StartPowerup")]
    internal static class PowerupPickCounterPatch
    {
        private static int _logCount;

        private static void Postfix(Player __instance)
        {
            if (__instance == null)
            {
                return;
            }
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || plugin.Session.Role != NetRole.Host)
            {
                return;
            }
            NetSyncBehaviour.BumpPowerupPick(__instance.playerID);

            if (_logCount++ < 40)
            {
                var sb = new System.Text.StringBuilder("[道具取证] 主机 #");
                sb.Append(__instance.playerID);
                sb.Append(" 掩码=").Append((int)__instance.activePowerup);
                sb.Append(" 历史=").Append(__instance.powerupHistory.Count).Append('[');
                for (int i = 0; i < __instance.powerupHistory.Count; i++)
                {
                    if (i > 0) { sb.Append(','); }
                    sb.Append(__instance.powerupHistory[i]);
                }
                sb.Append("] 手=").Append(__instance.HasDiscs);
                sb.Append(" 排队=").Append(__instance.pendingDiscs);
                Plugin.Log.LogInfo(sb.ToString());
            }
        }
    }
}
