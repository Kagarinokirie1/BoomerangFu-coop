using BoomerangFuOnline.Net;
using BoomerangFuOnline.Runtime;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// v8（2.10.0）：主机把每颗镖的"出生 / 消失"明说给客机。
    ///
    /// 以前客机只有 60Hz 的 DiscState 快照，镖没了只能靠"下一帧列表里没有它"推断，
    /// 分裂、回收、被偷的那一帧经常对不上 —— 影子镖多留一会儿、或者同一颗画两遍。
    /// 现在每颗镖在主机上有稳定 NetId（DiscSync.NetIdOf），生死两条事件把话说死。
    /// 事件按序确认。
    /// </summary>
    [HarmonyPatch(typeof(Disc), "Init")]
    internal static class DiscLifeSpawnPatch
    {
        private static void Postfix(Disc __instance)
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
            {
                return;
            }
            if (plugin.Session.Role != NetRole.Host || __instance == null)
            {
                return;
            }
            try
            {
                ushort id = DiscSync.NetIdOf(__instance);
                if (id == 0)
                {
                    return;
                }
                int slot = SlotOf(plugin.Session, __instance.DiscOwner);
                var p = __instance.transform.position;
                plugin.Session.SendDiscLife(0, id, (byte)slot, p.x, p.y, __instance.isMiniDisc);
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[镖同步] 发 Spawn 事件失败：" + ex.Message);
            }
        }

        /// <summary>主机槽与 DiscState.OwnerId 一致，公共镖为 255。</summary>
        internal static int SlotOf(OnlineSession session, Player owner)
        {
            if (owner == null)
            {
                return 255;
            }
            return owner.playerID;
        }
    }

    [HarmonyPatch(typeof(Disc), "GetPickedUp")]
    internal static class DiscLifeRecyclePatch
    {
        private static void Postfix(Disc __instance, bool __runOriginal)
        {
            // 5.4 的教训：Prefix 返回 false 时 Postfix 照样执行，必须看 __runOriginal
            if (!__runOriginal || __instance == null)
            {
                return;
            }
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
            {
                return;
            }
            if (plugin.Session.Role != NetRole.Host)
            {
                return;
            }
            try
            {
                ushort id;
                if (!DiscSync.TakeNetId(__instance, out id) || id == 0)
                {
                    return;
                }
                int slot = DiscLifeSpawnPatch.SlotOf(plugin.Session, __instance.DiscOwner);
                var p = __instance.transform.position;
                plugin.Session.SendDiscLife(1, id, (byte)slot, p.x, p.y, __instance.isMiniDisc);
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[镖同步] 发 Recycle 事件失败：" + ex.Message);
            }
        }
    }
}
