using BoomerangFuOnline.Runtime;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    // 单独拦截点燃或扣盾时，原版仍会取消瞄准、击退、震动并写入旧火主。
    // 只在客机玩家的物理步内屏蔽脚下火格，植物和分身仍可正常查询格子。
    [HarmonyPatch(typeof(Player), "FixedUpdate")]
    internal static class ClientFireStepPatch
    {
        [System.ThreadStatic] internal static bool InPlayerStep;

        private static void Prefix(out bool __state)
        {
            __state = InPlayerStep;
            InPlayerStep = AuthorityUtil.IsClientSide;
        }

        private static void Finalizer(bool __state) => InPlayerStep = __state;
    }

    [HarmonyPatch]
    internal static class ClientFireCellPatch
    {
        private static System.Reflection.MethodBase TargetMethod() =>
            AccessTools.Method(typeof(CellManager), "IsPositionTouchingCellType", new[]
            {
                typeof(UnityEngine.Vector2), typeof(CellManager.CellType), typeof(Actor).MakeByRefType(), typeof(bool)
            });

        private static bool Prefix(CellManager.CellType cellType, ref Actor owner, ref bool __result)
        {
            if (!ClientFireStepPatch.InPlayerStep || cellType != CellManager.CellType.Fire) return true;
            owner = null;
            __result = false;
            return false;
        }
    }

    // Player.ToggleFire 会在进入 Actor 之前打断伪装、改变表情。只允许快照启动燃烧。
    // Init、进井、死亡等无特效熄火路径保持原样，不把状态带入下一回合。
    [HarmonyPatch(typeof(Player), "ToggleFire")]
    internal static class ClientFirePatch
    {
        private static bool Prefix(bool onFire, bool extinguishPFX)
        {
            if (!AuthorityUtil.IsClientSide || NetSyncBehaviour.ApplyingFire || NetSyncBehaviour.ApplyingRemoteDeath)
                return true;
            return !onFire && (!extinguishPFX ||
                Singleton<GameManager>.Instance?.gameState != GameManager.GameState.Playing);
        }
    }

    // Actor.Update 在 Die 后还会无条件染黑模型、播放音效。必须在原版到期分支之前
    // 停住客机计时，保留燃烧中的震动和凿冰动作，等待主机确认死亡、灭火或解冻。
    [HarmonyPatch(typeof(Actor), "Update")]
    internal static class ClientElementTimerPatch
    {
        private static void Prefix(Actor __instance, ref float ___burnTimer, float ___burnDuration,
            ref float ___freezeTimer)
        {
            if (!(__instance is Player) || !AuthorityUtil.IsClientSide) return;
            if (__instance.isOnFire && ___burnTimer >= ___burnDuration)
                ___burnTimer = ___burnDuration * 0.99f;
            if (__instance.IsFrozen) ___freezeTimer = 0f;
        }
    }

    // 防止本地火格提前触发扣盾协程。主机破盾表现由快照单独回放。
    [HarmonyPatch(typeof(Player), "ShieldTakesDamage")]
    internal static class ClientShieldHitPatch
    {
        private static bool Prefix() => !AuthorityUtil.IsClientSide;
    }

    [HarmonyPatch(typeof(Player), "Die")]
    internal static class ClientNoLocalBurnDeathPatch
    {
        private static bool Prefix(Actor.DeathType deathType) =>
            deathType != Actor.DeathType.fire || !AuthorityUtil.IsClientSide || NetSyncBehaviour.ApplyingRemoteDeath;
    }
}
