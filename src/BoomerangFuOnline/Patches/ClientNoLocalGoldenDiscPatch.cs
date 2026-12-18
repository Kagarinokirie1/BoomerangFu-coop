using BoomerangFuOnline.Net;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    // 死亡通知可能先于手持帧到达。原版 DropDisc 会直接从对象池取镖，绕过 SpawnGoldenDisc。
    [HarmonyPatch(typeof(Player), "DropDisc")]
    internal static class ClientGoldenDropPatch
    {
        private static bool Prefix(Player __instance)
        {
            var session = Plugin.Instance?.Session;
            if (session == null || !session.Connected || session.Role != NetRole.Client ||
                __instance.HasGoldenDisc != Player.HoldingGoldenDisc.IsHolding) return true;

            // 三处原版调用都只掉一枚。保留丢镖动作和手部变化，实体由房主生成。
            __instance.character.anim.SetFloat("AttackSpeed", 0.75f);
            __instance.HasGoldenDisc = Player.HoldingGoldenDisc.IsDropped;
            if (__instance.HasDiscs > 0) __instance.HasDiscs--;
            if (Runtime.ScenarioCheck.GoldPaths)
                Plugin.Log.LogInfo($"[金镖路径] 跳过客机本地掉镖 本地槽={__instance.playerID}");
            return false;
        }
    }

    [HarmonyPatch(typeof(GameManager), "SpawnGoldenDisc")]
    internal static class ClientNoLocalGoldenDiscPatch
    {
        private static bool Prefix(GameManager __instance, float delay)
        {
            try
            {
                var plugin = Plugin.Instance;
                if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
                {
                    return true;   // 单机/没连上：原版照旧
                }
                if (plugin.Session.Role == NetRole.Host) Runtime.GoldenRecovery.Scheduled(plugin.Session, delay);
                if (plugin.Session.Role != NetRole.Client)
                {
                    return true;
                }
                Plugin.Log.LogInfo("[金镖同步] 客机不本地生成金镖，等主机那颗下发（位置/外观都跟主机）");
                return false;
            }
            catch
            {
                return true;
            }
        }
    }
}
