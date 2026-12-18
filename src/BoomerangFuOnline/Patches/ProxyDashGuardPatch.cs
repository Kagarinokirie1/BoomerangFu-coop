using BoomerangFuOnline.Net;
using BoomerangFuOnline.Runtime;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 2.25.64：**客机上的代理不要自己算冲刺。**
    ///
    /// 探针（2.25.63）抓到的事实：
    ///   · 冲刺姿态 = animator 进状态 995914302（Dash 位 1 期间 nt 从 0 涨到 0.55）；
    ///   · 主机上代理冲刺、客机自己冲刺，两边参数完全一样；
    ///   · 但客机看别人冲刺时没有这个状态 —— 因为 `Actor.CalculateDash()`（Actor.cs:2171-2199）
    ///     每个物理步都会按 dashTimer 重算一次：代理没有本地冲刺计时，
    ///     于是每帧都走到 `if (IsDashing) { IsDashing = false; }`，把我们写进去的 true 冲掉。
    ///   · 我们的重申写在 LateUpdate，Animator 的求值在它之前，所以永远看不到 true。
    ///
    /// 做法：客机上的代理直接跳过 CalculateDash（返回零向量、别碰 IsDashing），
    /// 冲刺状态完全由主机快照驱动（`NetSyncBehaviour` 每帧重申 Ext bit4）。
    /// 代理本来也不跑本地位移，跳过它不会丢任何东西。
    /// </summary>
    [HarmonyPatch(typeof(Actor), "CalculateDash")]
    internal static class ProxyDashGuardPatch
    {
        private static int _log;

        private static bool Prefix(Actor __instance, ref Vector2 __result)
        {
            try
            {
                var plugin = Plugin.Instance;
                if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
                {
                    return true;
                }
                if (plugin.Session.Role != NetRole.Client)
                {
                    return true;
                }
                // 只对「代理」（带 RemoteInputSource 的对象）生效；自己那台照旧本地算。
                if (__instance.GetComponent<RemoteInputSource>() == null)
                {
                    return true;
                }
                __result = Vector2.zero;
                if (_log++ < 8)
                {
                    Plugin.Log.LogInfo(
                        "[冲刺同步] 代理 #" + __instance.playerID + " 跳过本地 CalculateDash（冲刺状态交给主机快照）");
                }
                return false;
            }
            catch
            {
                return true;
            }
        }
    }
}
