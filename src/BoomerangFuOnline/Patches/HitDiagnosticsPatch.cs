using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    /// <summary>打击诊断：看 Trigger 到底有没有触发。</summary>
    [HarmonyPatch(typeof(Actor), "OnMeleeColliderTriggered")]
    internal static class MeleeDiagPatch
    {
        private static void Prefix(Actor __instance, Collider2D collider)
        {
            if (Diag.Enabled)
            {
                Diag.Log($"近战触发：{__instance.name} <- {(collider != null ? collider.name : "null")}");
            }
        }
    }

    [HarmonyPatch(typeof(Actor), "OnDamageColliderTriggered")]
    internal static class DamageDiagPatch
    {
        private static void Prefix(Actor __instance, Collider2D collider)
        {
            if (Diag.Enabled)
            {
                Diag.Log($"伤害触发：{__instance.name} <- {(collider != null ? collider.name : "null")}");
            }
        }
    }
}
