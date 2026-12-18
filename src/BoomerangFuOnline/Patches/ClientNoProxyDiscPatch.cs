using BoomerangFuOnline.Net;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 客机上的"代理"不许本地补镖（2.4.74）。
    ///
    /// 现象：主机拿到 ExtraDisc 双持两颗，扔出一颗后，客机视角主机手上还是两个；
    /// 两颗都扔完才变成空手。
    ///
    /// 根因：Player 自己有"镖不够就补"的逻辑
    ///     Player.cs:868   if (spawnNewDisc && HasDiscs + pendingDiscs &lt; 2) RespawnDisc(1.75f, ...)
    ///     Player.cs:1829  召回/spawnNewDisc 那一串也走它
    /// 代理不跑 ThrowDisc，attacksLeft 一直是满的，于是每帧都在补；
    /// 客机把 HasDiscs 写成 1 的下一帧它又自己补成 2 —— 日志里
    ///     [持镖同步] 代理 #1 1 → 2 (flags=130)
    ///     [持镖同步] 代理 #1 2 → 1 (flags=10)
    /// 一直在抖，视觉上就停在了"手上两颗"。
    ///
    /// 代理的镖数由主机快照权威（bit1 有镖 / bit7 两颗），本地一律不补。
    /// </summary>
    [HarmonyPatch(typeof(Player), "RespawnDisc")]
    internal static class ClientNoProxyDiscRespawnPatch
    {
        private static int _logged;

        private static bool Prefix(Player __instance)
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null
                || plugin.Session.Role != NetRole.Client || !plugin.Session.Connected)
            {
                return true;
            }
            if (__instance == null)
            {
                return true;
            }

            // ★ 2.25.23：客机上只有「本机真人」可以本地发镖，
            // 其余每一格都是影子（主机 + 其它客机）。
            // 以前写的是 != RemotePlayerId（恒 1），本地槽 2 的代理于是漏网，会自己补镖。
            if (__instance.playerID == plugin.Session.LocalPlayerId)
            {
                return true;
            }

            if (_logged < 6)
            {
                _logged++;
                Diag.Log($"[持镖同步] 代理 #{__instance.playerID} 本地不再补镖（镖数只听主机）");
            }
            return false;
        }
    }
}
