using BoomerangFuOnline.Net;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    [HarmonyPatch(typeof(Disc), "MultiDiscBurst")]
    internal static class ClientNoLocalMultiBurstPatch
    {
        private static int _logged;

        private static bool Prefix(Disc __instance)
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || plugin.Session.Role != NetRole.Client)
            {
                return true;
            }
            if (__instance == null || __instance.DiscOwner == null
                || __instance.DiscOwner.playerID != plugin.Session.LocalPlayerId)
            {
                return true;
            }

            // ★ 2.9.50：以前这里直接 return false —— 那颗本地主镖"什么都没发生"。
            //
            // 原版 MultiDiscBurst（Disc.cs:1284-1304）除了生成迷你镖，还顺手做了两件事，
            // 它们才是"分裂之后主镖该有的下场"：
            //   1) isMiniDisc = true; GetPickedUp();  → 这颗主镖立刻从场上收掉
            //   2) ExplosiveDisc → DiscOwner.RespawnDisc(3.25f)  → 3.25 秒后手上补一颗
            // 2.9.39~2.9.49 两件都没做，于是客机视角：
            //   · 那颗大镖不碎、继续飞；落地后因为 IsAnExplosive() 让 BecomePublic 直接 yield break
            //     （Disc.cs:1334-1337），它也永远不消失 —— 画面里"一颗大镖 + 主机下发的 4 颗小镖"同屏。
            //   · 手上不会补镖（补镖调用点只有这里和开局/复活）。
            // 现在只跳过 SpawnMiniDisc 那个循环，其余逐字照抄。
            try
            {
                var d = __instance;
                var owner = d.DiscOwner;
                if (owner != null)
                {
                    int num = ((d.discPowerup.HasPowerup(PowerupType.ExplosiveDisc)
                                || d.discPowerup.HasPowerup(PowerupType.FireDisc)) ? 4 : 5);
                    owner.miniDiscsRequired = num;
                    d.isMiniDisc = true;
                    d.GetPickedUp();
                    if (d.discPowerup.HasPowerup(PowerupType.ExplosiveDisc))
                    {
                        owner.RespawnDisc(3.25f);
                    }
                    if (_logged++ < 10)
                    {
                        Plugin.Log.LogInfo(
                            $"[镖同步] 客机不本地生成迷你镖（{num} 颗由主机下发）；" +
                            $"本地主镖已按原版收掉，{(d.discPowerup.HasPowerup(PowerupType.ExplosiveDisc) ? "3.25 秒后补一颗" : "不补镖")}");
                    }
                }
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[镖同步] 客机分裂收尾失败：" + ex.Message);
            }
            return false;
        }
    }
}
