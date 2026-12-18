using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    [HarmonyPatch(typeof(Grenade), "Explode")]
    internal static class DiscBoomPatch
    {
        private static void Postfix(Grenade __instance)
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
            {
                return;
            }
            if (plugin.Session.Role != NetRole.Host || __instance == null)
            {
                return;
            }
            var disc = __instance.parentDisc;
            if (disc == null)
            {
                return;
            }
            try
            {
                int kind = 0;
                if (disc.discPowerup.HasPowerup(PowerupType.FireDisc))
                {
                    kind = 1;
                }
                else if (disc.discPowerup.HasPowerup(PowerupType.SlimeDisc))
                {
                    kind = 2;
                }
                // 2.9.27：迷你镖炸的是"迷你爆炸"，半径只有大爆炸的一半（Explosion.Init 里 *= 0.5f）
                bool mini = disc.isMiniDisc;
                var pos = __instance.transform.position;
                plugin.Session.SendDiscBoom(pos.x, pos.y, kind, mini);
                Plugin.Log.LogInfo(
                    $"[爆炸同步] 主机发送爆炸 ({pos.x:F2},{pos.y:F2}) kind={kind} 迷你={mini} 镖={disc.name}");
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[爆炸同步] 发送失败：" + ex.Message);
            }
        }
    }
}
