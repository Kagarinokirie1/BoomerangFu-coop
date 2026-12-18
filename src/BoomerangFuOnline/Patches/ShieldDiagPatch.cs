using BoomerangFuOnline.Net;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    internal static class ShieldDiag
    {
        internal static string Who(Player p)
        {
            try
            {
                var plugin = Plugin.Instance;
                if (p == null || plugin == null || plugin.Session == null)
                {
                    return "?";
                }
                string role = plugin.Session.Role.ToString();
                int local = plugin.Session.LocalPlayerId;
                int peer = SlotMap.Mirror(local);
                string kind = p.playerID == peer ? "对端" : (p.playerID == local ? "本机" : "其他");
                return role + "/" + kind;
            }
            catch
            {
                return "?";
            }
        }

        internal static void Log(string tag, Player p, string extra = "")
        {
            try
            {
                if (p == null)
                {
                    Plugin.Log.LogInfo($"[护盾诊断] {tag} <null> {extra}");
                    return;
                }
                Plugin.Log.LogInfo(
                    $"[护盾诊断] {tag} {Who(p)} #{p.playerID} " +
                    $"shield={p.IsShielded} hits={p.shieldHitsLeft} " +
                    $"state={p.actorState} powerup={p.activePowerup} {extra}");
            }
            catch { }
        }
    }

    [HarmonyPatch(typeof(Player), "StartShield")]
    internal static class ShieldDiagStartPatch
    {
        private static void Postfix(Player __instance)
        {
            ShieldDiag.Log("StartShield ←", __instance);
        }
    }

    [HarmonyPatch(typeof(Player), "ShieldTakesDamage")]
    internal static class ShieldDiagTakesDamagePatch
    {
        private static void Prefix(Player __instance)
        {
            ShieldDiag.Log("ShieldTakesDamage 前 ←", __instance);
        }

        private static void Postfix(Player __instance)
        {
            Plugin.Instance?.Sync?.RecordShieldHit(__instance);
            ShieldDiag.Log("ShieldTakesDamage 后 ←", __instance);
        }
    }

    [HarmonyPatch(typeof(Player), "StopShield")]
    internal static class ShieldDiagStopPatch
    {
        private static void Postfix(Player __instance)
        {
            ShieldDiag.Log("StopShield（盾碎）←", __instance);
        }
    }

    [HarmonyPatch(typeof(Player), "Die")]
    internal static class ShieldDiagDiePatch
    {
        private static void Prefix(Player __instance)
        {
            ShieldDiag.Log("Die ←", __instance);
        }
    }
}
