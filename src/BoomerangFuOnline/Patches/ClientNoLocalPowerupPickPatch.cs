using BoomerangFuOnline.Net;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 客机不许在本地"捡起技能书"。
    ///
    /// 实测：主机捡了两本，主机视角第二本是分裂回旋镖（MultiDisc），
    /// 客机视角显示成缩圈（ShrinkingBounds），而且客机上缩圈**真的生效了**。
    ///
    /// 原因是两边**各自**判定拾取：客机角色和主机模拟里那个代理差了约 100ms 的位置，
    /// 两本并排的书就会各自捡到不同的一本；客机本地还老老实实跑了
    /// Player.StartPowerup()，于是 ShrinkingBounds 在客机本地真的把边界收缩了。
    ///
    /// 判定权在主机（和伤害判定一致）：客机本体的 activePowerup 改由快照下发
    /// （见 NetSyncBehaviour.ConvergeSelfToAuthority 里新增的那段）。
    /// 书被主机捡走后，PowerupSync 会按主机的列表把客机这本地副本清掉。
    /// </summary>
    [HarmonyPatch(typeof(Player), "CollectPowerup")]
    internal static class ClientNoLocalPowerupPickPatch
    {
        private static int _logged;

        private static bool Prefix(Player __instance, Powerup powerup)
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
            {
                return true;   // 单机照旧
            }
            if (plugin.Session.Role != NetRole.Client || __instance == null)
            {
                return true;
            }
            if (_logged < 8)
            {
                _logged++;
                Plugin.Log.LogInfo(
                    $"[道具接管] 客机不本地拾取技能书 #{__instance.playerID}" +
                    $"（书上写的是 {(powerup != null ? powerup.power.ToString() : "?")}，以主机下发为准）");
            }
            return false;
        }
    }
}
