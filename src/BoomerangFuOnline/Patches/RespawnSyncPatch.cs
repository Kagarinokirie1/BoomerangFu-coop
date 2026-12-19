using System.Collections;
using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 复活位置同步。
    ///
    /// 复活走的是 GameManager.RespawnPlayerAfterDelay，位置由
    /// LevelManager.FindRandomPlayerRespawnPoint() 随机挑：
    ///     Random.Range(0, playerSpawnPoints.Count - 1)
    /// 两边各自随机必然不一样；如果关卡只有 1 个点，Range(0,0) 恒为 0，
    /// 就变成"永远复活在同一个固定位置"。
    ///
    /// 这里在复活（Init 的 respawn=true 分支）之后，由主机把实际位置播下去。
    /// </summary>
    [HarmonyPatch(typeof(Player), "Init")]
    internal static class RespawnSyncPatch
    {
        private static void Postfix(Player __instance, bool respawn, bool spawnNewDisc)
        {
            if (!respawn || __instance == null)
            {
                return;
            }

            // 复活后把落水状态机归零（主机客机都做）。
            //
            // Player.Init() 完全不碰 isFalling / fallTimer，而 Actor 播落水动画的判据是
            //     if (!IsDashing && !isFalling && actorState != Falling) StartFall();
            // 上一轮残留的 isFalling=true 会让后面每次落水都播不出动画 ——
            // 正是"每局第一次落水有动画、后面几次没有"。
            // StartFall 自己会重新置 true，所以复活时归零没有副作用。
            try
            {
                Runtime.NetSyncBehaviour.ResetFallState(__instance, "复活时");
            }
            catch { }

            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
            {
                return;
            }
            if (plugin.Session.Role == NetRole.Client && plugin.Session.IsLocal(__instance.playerID))
                plugin.Sync?.ProtectSelfRespawn(__instance.playerID);
            if (plugin.Session.Role != NetRole.Host)
            {
                return;
            }

            var pos = __instance.transform.position;
            // 队友救援走 Init(respawn: true, spawnNewDisc: false)，普通命数复活仍由原协程处理。
            bool rescued = !spawnNewDisc && Singleton<SettingsManager>.Instance.teamMatch;
            plugin.Session.SendRespawnPos(__instance.playerID, new Vector2(pos.x, pos.y), rescued);
            Plugin.Log.LogInfo(
                $"[复活同步] 主机下发 #{__instance.playerID} 复活点 ({pos.x:F2},{pos.y:F2})");
        }
    }

    // 持镖者死亡时，掉镖快照可能比死亡消息先到。客机此时按未持镖的短延时自行复活，
    // 随后又被可靠复活点搬走。保留原版尸体消失和出场流程，在随机选点前等房主确认。
    [HarmonyPatch(typeof(GameManager), "RespawnPlayerAfterDelay")]
    internal static class GoldenSelfRespawnPatch
    {
        private static void Postfix(GameManager __instance, Player player, float delay, ref IEnumerator __result)
        {
            var s = Plugin.Instance?.Session;
            if (s == null || s.Role != NetRole.Client || !s.WorldReady || !player ||
                !s.IsLocal(player.playerID) || delay <= 0.3f ||
                Singleton<SettingsManager>.Instance.matchType != SettingsManager.MatchType.GoldenDisc) return;
            __result = WaitForPosition(__result, __instance, s, s.Generation, s.LoadedRound, SlotMap.Unmirror(player.playerID));
        }

        private static IEnumerator WaitForPosition(IEnumerator original, GameManager gm, OnlineSession s,
            int generation, int round, int slot)
        {
            // GameManager.cs 2216 起先等待、蒸发，再等待 0.3 秒，然后选点并执行 Init。
            int waits = 0;
            while (true)
            {
                SelfRespawnPointPatch.Current = slot;
                try { if (!original.MoveNext()) yield break; }
                finally { SelfRespawnPointPatch.Current = -1; }
                var step = original.Current;
                yield return step;
                if (!(step is WaitForSeconds) || ++waits != 2) continue;
                while (true)
                {
                    if (!gm || !s.Connected || s.Generation != generation || s.LoadedRound != round ||
                        (gm.gameState != GameManager.GameState.Playing && gm.gameState != GameManager.GameState.Paused))
                        yield break;
                    if (s.PeekRespawn(slot, out _)) break;
                    yield return null;
                }
                Plugin.Log.LogInfo($"[金镖复活] 房主已确认 回合={round} 槽={slot}");
            }
        }
    }

    // 客机本体保留原版复活协程。如果主机坐标已到，优先用于出生动画和粒子。
    // 原版仅 RespawnPlayerAfterDelay 调用此方法，远端代理已拦截本地复活。
    [HarmonyPatch(typeof(LevelManager), "FindRandomPlayerRespawnPoint")]
    internal static class SelfRespawnPointPatch
    {
        internal static int Current = -1;
        private static bool Prefix(ref Vector3 __result)
        {
            var s = Plugin.Instance?.Session;
            if (s == null || s.Role != NetRole.Client || !s.Connected || !s.WorldReady ||
                Current < 0 || !s.PeekRespawn(Current, out var pos)) return true;
            __result = new Vector3(pos.x, pos.y, Actor.zPos);
            return false;
        }
    }
}
