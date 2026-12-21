using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 客机扔镖时把事件报给主机。
    ///
    /// 判定权在主机，但客机扔的镖只存在于客机本地 —— 主机那边只看到一颗没有碰撞的影子镖，
    /// 所以"客机打主机打不死、镖直接穿过去"。
    /// 这里在 ThrowDisc 成功后发一条事件，主机收到会生成一颗真镖（有碰撞、能造成伤害）。
    /// </summary>
    /// <summary>
    /// 主机上的代理不许本地扔镖。
    ///
    /// 客机扔镖时，真镖是主机收到 DiscThrow 事件后用 SpawnFromPeerThrow 生成的那一颗。
    /// 如果代理自己的 PlayerInput 也把 ThrowDisc 跑起来（它有局域网输入，
    /// attacksLeft 又等于 HasDiscs，条件随时成立），场上就会多出第二颗镖。
    ///
    /// 以前它"碰巧"没跑（远程投掷边沿被 inputThrowIsBlocked 吃掉），
    /// 但那是偶然 —— 一旦瞄准状态正常了，这条路径随时会活过来。
    /// 这里显式拦掉：镖只由事件生成，镖数由输入包 bit5/bit6 同步。
    /// </summary>
    [HarmonyPatch(typeof(Player), "ThrowDisc")]
    internal static class ProxyThrowSuppressPatch
    {
        private static bool Prefix(Player __instance)
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
            {
                return true;
            }
            // 只有主机侧要拦（客机自己扔镖是正常行为，视觉和上报都要靠它）
            if (plugin.Session.Role != NetRole.Host)
            {
                return true;
            }
            if (__instance == null)
            {
                return true;
            }
            // 主机本体的镖照常扔
            if (plugin.Session.IsLocal(__instance.playerID) || plugin.Session.HostCpu(__instance.playerID))
            {
                return true;
            }
            return false;
        }
    }

    [HarmonyPatch(typeof(Player), "ThrowDisc")]
    internal static class DiscThrowPatch
    {
        /// <summary>
        /// 投掷前那一刻的蓄力（2.4.99）。
        ///
        /// Postfix 里读 __instance.aimPower 时它已经被清零了 —— 日志里主机生成的镖
        /// 力度全是 0.00，镖飞不远、常常看着"贴脸打不中"。Prefix 先抓一份。
        /// </summary>
        private static void Prefix(Player __instance, out float __state)
        {
            __state = __instance != null ? __instance.aimPower : 0f;
        }

        /// <summary>客机自己最近一次投掷的时刻（2.9.35 补镖兜底用）。</summary>
        internal static readonly float[] LastSelfThrowAt = new float[SlotMap.MaxSlots];

        private static void Postfix(Player __instance, bool __result, float __state)
        {
            if (!__result || __instance == null)
            {
                return;
            }

            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
            {
                return;
            }
            if (plugin.Session.Role != NetRole.Client)
            {
                return;
            }
            // 只报"自己"扔的镖；代理（代表主机）扔的镖是主机本地模拟的，不需要报
            if (!plugin.Session.IsLocal(__instance.playerID))
            {
                return;
            }

            LastSelfThrowAt[__instance.playerID] = Time.realtimeSinceStartup;
            var pos = __instance.transform.position;
            var dir = (Vector2)__instance.transform.up;
            // 力度必须一起发：主机那边要用它算 throwStrength / speedLimit，
            // 不然客机满蓄力扔出去的镖，在主机上只有零蓄力的力度。
            plugin.Session.SendDiscThrow(new Vector2(pos.x, pos.y), dir, __state, __instance.playerID);

            Plugin.Log.LogInfo(
                $"[投掷同步] 客机扔镖 → 上报主机 ({pos.x:F2},{pos.y:F2}) 方向({dir.x:F2},{dir.y:F2}) " +
                $"力度={__state:F2}");

        }
    }
}
