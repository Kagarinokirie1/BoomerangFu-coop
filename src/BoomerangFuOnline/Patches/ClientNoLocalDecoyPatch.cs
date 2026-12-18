using BoomerangFuOnline.Net;
using BoomerangFuOnline.Runtime;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    [HarmonyPatch(typeof(GameManager), "CreateDecoy")]
    internal static class ClientNoLocalDecoyPatch
    {
        private static bool Prefix() => !AuthorityUtil.IsClientSide || DecoySync.Disabled || DecoySync.SpawningPuppet;

        private static void Postfix(GameManager __instance, bool __runOriginal)
        {
            var s = Plugin.Instance?.Session;
            if (!__runOriginal || s == null || !s.Connected || s.Role != NetRole.Host || DecoySync.Disabled) return;
            var list = __instance.activeDecoys;
            if (list.Count > 0) DecoySync.Created(list[list.Count - 1]);
        }
    }

    [HarmonyPatch(typeof(Decoy), "Die")]
    internal static class DecoyDeathPatch
    {
        private static bool Prefix(Decoy __instance)
        {
            return DecoySync.Releasing || __instance.GetComponent<DecoyVisualDriver>()?.Target == null;
        }
    }
}
