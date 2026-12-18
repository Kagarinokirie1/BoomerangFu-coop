using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    internal static class AuthorityUtil
    {
        public static bool IsClientSide
        {
            get
            {
                var p = Plugin.Instance;
                return p != null && p.Session != null && p.Session.Connected && p.Session.Role == NetRole.Client;
            }
        }
    }

    [HarmonyPatch(typeof(Actor), "OnMeleeColliderTriggered")]
    internal static class ClientIgnoreMeleePatch
    {
        private static bool Prefix()
        {
            return !AuthorityUtil.IsClientSide;
        }
    }

    [HarmonyPatch(typeof(Actor), "OnDamageColliderTriggered")]
    internal static class ClientIgnoreDamagePatch
    {
        private static bool Prefix()
        {
            return !AuthorityUtil.IsClientSide;
        }
    }

    [HarmonyPatch(typeof(Actor), "OnDamageColliderStay")]
    internal static class ClientIgnoreDamageStayPatch
    {
        private static bool Prefix()
        {
            return !AuthorityUtil.IsClientSide;
        }
    }

    /// <summary>
    /// 客机只跳过"远端玩家"（Bot）的本地位移，它纯当影子。
    /// 自己的角色要保留本地模拟，否则出生、重生、手感全乱——这是标准的"本地预测 + 服务器纠正"。
    /// </summary>
    [HarmonyPatch(typeof(Actor), "MoveActor")]
    internal static class ClientSkipMovePatch
    {
        // 每个角色各自计数。
        //
        // 之前是一个全局计数器 % 300 —— 两个角色每物理帧交替调用，
        // 300 是偶数，于是永远只打到同一个角色，日志里 593 条全是 Player#0，
        // 看着像"代理的 MoveActor 根本没跑"，其实只是采样混叠。
        private static readonly System.Collections.Generic.Dictionary<int, int> _moveDiag =
            new System.Collections.Generic.Dictionary<int, int>();

        private static bool Prefix(Actor __instance)
        {
            var p = __instance as Player;
            int key = p != null ? p.playerID : -1;
            _moveDiag.TryGetValue(key, out int seen);
            _moveDiag[key] = ++seen;
            // （2.19.0 清理：[MoveActor] 计数日志已删除）

            if (__instance is Player)
            {
                return !AuthorityUtil.IsClientSide;
            }
            return true;
        }
    }
}
