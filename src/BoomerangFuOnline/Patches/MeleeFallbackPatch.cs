using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    [HarmonyPatch(typeof(Player), "Attack")]
    internal static class MeleeFallbackPatch
    {
        // 原版会消耗剩余攻击次数，必须在调用前区分双持第一刀与第二刀。
        private static void Prefix(Player __instance, out int __state) =>
            __state = __instance.IsFrozen ? -1 : __instance.attacksLeft;

        private static void Postfix(Player __instance, bool __result, int __state)
        {
            // 凿冰也返回 true，但不会出刀。空手突进仍需回放，不得判为持镖命中。
            if (!__result || __state < 0 || !__instance || !__instance.isLunging ||
                __instance.actorState == Actor.ActorState.Dead) return;
            var plugin = Plugin.Instance;
            var session = plugin?.Session;
            if (session == null || !session.Connected || session.Role != NetRole.Host) return;
            plugin.Sync?.RecordAttack(__instance.playerID, __state == 2 && __instance.IsAttacking);

            var blade = __instance.meleeCollider;
            if (!__instance.IsAttacking || !blade || !blade.isActiveAndEnabled || __instance.HasDiscs <= 0) return;

            // 允许正常触发的碰撞层交给原版。仅在层矩阵屏蔽时补发真实重叠的接触。
            // 沿用原版遮挡、格挡、冲刺、护盾、阵营和击杀归属，不再用圆形范围直接判死。
            var gm = Singleton<GameManager>.Instance;
            if (!gm) return;
            bool synced = false;
            foreach (var other in gm.players)
            {
                if (!other || other == __instance || other.actorState == Actor.ActorState.Dead ||
                    other.IsDashing || other.IsInvulnerable) continue;
                var receiver = other.IsShielded ? other.shieldCollider : other.damageCollider;
                if (!receiver || !receiver.isActiveAndEnabled ||
                    !Physics2D.GetIgnoreLayerCollision(blade.gameObject.layer, receiver.gameObject.layer)) continue;
                if (!synced) { Physics2D.SyncTransforms(); synced = true; }
                var contact = blade.Distance(receiver);
                if (!contact.isValid || !contact.isOverlapped) continue;
                if (other.IsShielded) receiver.GetComponent<ShieldCollider>()?.OnTriggerEnter2D(blade);
                else receiver.GetComponent<DamageCollider>()?.OnTriggerEnter2D(blade);
            }
        }
    }
}