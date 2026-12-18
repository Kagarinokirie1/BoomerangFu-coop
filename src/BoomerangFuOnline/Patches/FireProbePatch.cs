using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    [HarmonyPatch(typeof(Actor), "ToggleFire")]
    internal static class FireProbePatch
    {
        private static int _count;

        private static void Postfix(Actor __instance, bool onFire)
        {
            if (__instance == null || _count > 40)
            {
                return;
            }
            var p = __instance as Player;
            _count++;
            var plugin = Plugin.Instance;
            Plugin.Log.LogInfo(
                $"[火焰诊断] {__instance.name} playerID={(p != null ? p.playerID.ToString() : "-")} " +
                $"着火={onFire} 状态={__instance.actorState} " +
                $"role={(plugin != null && plugin.Session != null ? plugin.Session.Role.ToString() : "?")}");
        }
    }
}
