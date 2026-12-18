using BoomerangFuOnline.Net;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 客机本地不自己"冻成冰块"。
    ///
    /// 冰面冻结的真实流程在 Actor.FixedUpdate（Actor.cs:790-815）：
    ///     站在冰格子上 → isSlimeTiming / slimeTimer 倒计时 → 计时到 0 调 Freeze()。
    /// 而客机本地也有冰格子（为了看到冰面），于是客机本地也会走这一套 ——
    /// 和"按主机 Ext.bit0 写 IsFrozen"打架：
    ///     本地 Freeze() 设成 true → 快照说还没冻、写回 false → 本地又 Freeze() …
    /// 表现就是客机视角里那个人**一直在闪**（实测）。
    ///
    /// 处理：客机的冻结状态只听主机（PlayerState.Ext 的 bit0）。
    /// 本地不再自己 Freeze()，单一来源，不抖。
    /// </summary>
    // 在 Player 入口阻止本地误扣盾和切换表情，其他 Actor 保留原来的处理。
    [HarmonyPatch]
    internal static class ClientNoLocalFreezePatch
    {
        private static System.Collections.Generic.IEnumerable<System.Reflection.MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(Actor), "Freeze");
            yield return AccessTools.Method(typeof(Player), "Freeze");
        }

        private static int _logged;

        private static bool Prefix()
        {
            var plugin = Plugin.Instance;
            if (plugin?.Session?.Connected != true || plugin.Session.Role != NetRole.Client)
            {
                return true;
            }
            if (_logged < 5)
            {
                _logged++;
                Plugin.Log.LogInfo("[冰冻同步] 客机本地不自己冻结（只听主机 Ext.bit0）");
            }
            return false;
        }
    }
}
