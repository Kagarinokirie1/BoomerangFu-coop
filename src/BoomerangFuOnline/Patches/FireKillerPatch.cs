using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 被火烧死时把 killer 指回"放火的人"（2.5.2）。
    ///
    /// 客机的 fireOwner 可能仍指向旧火格。可靠死亡通知已经设置击杀者，回放不能再覆盖。
    /// </summary>
    [HarmonyPatch(typeof(Actor), "Die")]
    internal static class FireKillerPatch
    {
        private static void Prefix(Actor __instance, Actor.DeathType deathType)
        {
            // 2.6.4：只打印 killer 本身。
            // 2.6.3 试过 patch Actor.SetKiller 去追"多久之前设的"，
            // 但那个方法的 patch 参数名必须和目标完全一致（killer/type/duration），
            // 我用了 killerType，导致同一个方法上的 KillerWindowPatch 也跟着 IL 编译失败 ——
            // 两个补丁一起没挂上，比不诊断还糟。这里退回最安全的写法。
            try
            {
                if (__instance != null)
                {
                    string who = __instance.killer != null ? __instance.killer.name : "无";
                    string extra = "";
                    var kp = __instance.killer as Player;
                    if (kp != null)
                    {
                        extra = $" killer手={kp.HasDiscs} killer排队={kp.pendingDiscs}" +
                                $" killer镖={kp.thrownDiscs?.Count ?? -1} killer攻击中={kp.IsAttacking}" +
                                $" killer缴械中={kp.IsDisarming} killer攻击次数={kp.attacksLeft}";
                    }
                    Plugin.Log.LogInfo($"[击杀溯源] {__instance.name} 死因={deathType} killer={who}{extra}");
                }
            }
            catch { }

            if (__instance == null || deathType != Actor.DeathType.fire || AuthorityUtil.IsClientSide)
            {
                return;
            }
            try
            {
                var owner = __instance.fireOwner;
                if (owner != null && owner != __instance)
                {
                    __instance.SetKiller(owner, Actor.KillerType.Fire, 1.5f);
                    Plugin.Log.LogInfo(
                        $"[火焰同步] 烧死归属修正：{__instance.name} ← killer={owner.name}");
                }
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[火焰同步] 修正烧死归属失败：" + ex.Message);
            }
        }
    }
}
