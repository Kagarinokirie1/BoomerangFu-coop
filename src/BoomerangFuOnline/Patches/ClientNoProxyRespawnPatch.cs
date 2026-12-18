using BoomerangFuOnline.Net;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 客机不许在本地复活"代表主机的代理"。
    ///
    /// 实测症状（2.4.19 日志）：主机落水后客机看到代理"先复活在左上角、再瞬移到左下角"，
    /// 而且这两个点每局都一样、毫无随机性。
    ///
    /// 原因：代理在客机本地也会被判死（落水判定是放行的），Player.Die 里于是走了
    ///     GameManager.RespawnPlayer(this, 1f)
    /// 一条本地协程，1 秒后把它摆到"本地随机复活点"，还跑一遍 Init(respawn:true)。
    /// 而主机的权威复活点是另一下发（RespawnPos）—— 两个源各摆一次，就是"先出现一个点、
    /// 再被瞬移到另一个点"，而且来回打架（日志里每秒几十条 32 格跳位）。
    ///
    /// 复活位置和复活时机都该由主机说了算（和 2.1.x 判权归主机一致）。
    /// 拦掉之后代理仍然会复活：主机下发复活点 → 摆位 + 复活；
    /// 万一那个包丢了，ApplyRemoteInterpolated 里还有"0.5 秒后按快照复活"的兜底。
    ///
    /// 只拦远端代理，客机自己的角色照常走本地复活。
    /// </summary>
    [HarmonyPatch(typeof(GameManager), "RespawnPlayer")]
    internal static class ClientNoProxyRespawnPatch
    {
        private static bool Prefix(Player candidate)
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || plugin.Sync == null)
            {
                return true;
            }
            if (plugin.Session.Role != NetRole.Client || candidate == null)
            {
                return true;
            }
            foreach (var kv in plugin.Sync.RemoteSources)
            {
                if (kv.Value != null && kv.Value.Target == candidate)
                {
                    Plugin.Log.LogInfo(
                        $"[复活接管] 客机不本地复活代理 #{candidate.playerID}" +
                        $"（位置改由主机下发，避免两个复活点打架）");
                    return false;
                }
            }
            return true;
        }
    }
}
