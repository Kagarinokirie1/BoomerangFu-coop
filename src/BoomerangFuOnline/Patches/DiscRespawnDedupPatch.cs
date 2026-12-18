using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 兜底：同一帧对同一个玩家重复"排队发镖"只认第一次。
    ///
    /// 根因（2.4.13 探针实测）：客机的开局被启动了两遍 ——
    /// 快速开局入口的 StartMatch(rematch:false) 和随后 FollowHostRound 的
    /// StartMatch(rematch:true) 同时在跑，StartRoundSequence 于是有两份，
    /// 同一帧对每个玩家各调一次 Player.Go()，Go() 里再各调一次 RespawnDisc()。
    ///
    /// Player.RespawnDiscRoutine 的规则是"HasDiscs + pendingDiscs &lt; 2 就排一颗"，
    /// 所以第二份排队不会被拒，pending 从 1 累到 2，1.2 秒后两颗都落地 ——
    /// 客机开局手里两把镖。
    ///
    /// 主修在 Plugin.FollowHostRound（按 LevelPath 序号认掉重复开局）。
    /// 这一层是第二道闸：即使别的时序又造成同帧重复触发，也不会多出一把镖。
    /// 只挡"同一帧 + 同一角色 + 重复"这一种，复活/传送/多颗（ExtraDisc）都只调一次，不受影响。
    /// </summary>
    [HarmonyPatch(typeof(Player), "RespawnDisc")]
    internal static class DiscRespawnDedupPatch
    {
        /// <summary>角色实例 → 上次排队发镖的帧号。</summary>
        private static readonly Dictionary<int, int> LastFrame = new Dictionary<int, int>();

        private static bool Prefix(Player __instance, int numDiscs)
        {
            if (__instance == null)
            {
                return true;
            }
            int id = __instance.GetInstanceID();
            int frame = Time.frameCount;
            if (LastFrame.TryGetValue(id, out int last) && last == frame)
            {
                Plugin.Log.LogWarning(
                    $"[发镖去重] {__instance.name}#{__instance.playerID} 同一帧第二次排队发镖（数量={numDiscs}）已忽略" +
                    $" HasDiscs={__instance.HasDiscs} pending={__instance.pendingDiscs}");
                return false;
            }
            LastFrame[id] = frame;
            return true;
        }

        /// <summary>场景换过之后实例 ID 会复用，清一下免得误挡。</summary>
        internal static void Reset()
        {
            LastFrame.Clear();
        }
    }
}
