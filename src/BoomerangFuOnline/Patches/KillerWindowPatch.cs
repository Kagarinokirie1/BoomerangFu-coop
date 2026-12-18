using BoomerangFuOnline.Net;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 联机时给"近战致死"的 killer 一个保持窗口。
    ///
    /// Player.RunKillerTimer()（Player.cs:3700）是这样的：
    ///     if (killer != this) {
    ///         if (killerTimer > 0f) { killerTimer -= dt; return; }
    ///         SetKiller(this);        ← killerTimer 一到 0，killer 就被改成"自己"
    ///     }
    /// 而近战那条路是 SetKiller(attacker, KillerType.Melee)，第三个参数没给，
    /// duration 默认 0 —— 也就是说**下一帧** killer 就变成"自己"了。
    /// 单机没问题，因为 SetKiller 和 Die 在同一帧连着调（Actor.cs:1701-1702）。
    ///
    /// 联机时会错开：代理刚复活还在无敌期、或者这一次 Die 被别的条件挡掉，
    /// 等真正致死的那一下，killer 已经被改成"自己"——
    /// 于是 Die 里走的是 AddPlayerSuicide，主机打死了人却**不加分**（实测：打三四次只加一次）。
    ///
    /// 这里只给 Melee/Disc 这类直接攻击把窗口撑到 0.6 秒，且只在联机时生效。
    /// 落水（fall，deathType=4）照样还是 AddPlayerDeath，不会被算成对方击杀。
    /// </summary>
    [HarmonyPatch(typeof(Actor), "SetKiller")]
    internal static class KillerWindowPatch
    {
        private static void Prefix(Actor __instance, ref Actor killer, ref Actor.KillerType type, ref float duration)
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
            {
                return;
            }
            if (killer == null || killer == __instance)
            {
                return;
            }
            if (type != Actor.KillerType.Melee && type != Actor.KillerType.Disc && type != Actor.KillerType.GoldenDisc)
            {
                return;
            }
            if (duration < 0.6f)
            {
                duration = 0.6f;
            }
        }
    }
}
