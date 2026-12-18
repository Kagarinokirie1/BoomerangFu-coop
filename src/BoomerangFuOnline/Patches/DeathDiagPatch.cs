using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 死亡诊断：把"谁、在哪、因为什么死的"打出来。
    ///
    /// CheckDeaths 只看到 actorState 变成 Dead，拿不到死因（上报时 deathType 还是硬编码 0）。
    /// 刚出生就死这种情况，必须知道是 fall / lava / melee / outOfBounds 哪一种，
    /// 否则只能瞎猜。
    /// </summary>
    [HarmonyPatch(typeof(Actor), "Die")]
    internal static class DeathDiagPatch
    {
        /// <summary>
        /// 最近一次死亡类型：playerID → DeathType。
        ///
        /// CheckDeaths 只看到 actorState == Dead，拿不到死因，之前发 PlayerDied 时
        /// deathType 硬编码 0（= disc）。而 melee 死亡才走"切成两半"那套动画 ——
        /// 客机收到 disc 就不播切片，所以两边表现不一样。
        /// </summary>
        public static readonly System.Collections.Generic.Dictionary<int, int> LastDeathType =
            new System.Collections.Generic.Dictionary<int, int>();

        /// <summary>每个玩家最后一次死亡的时间（用来挡"本地刚死、对端通知又来一次"）。</summary>
        public static readonly System.Collections.Generic.Dictionary<int, float> LastDeathTime =
            new System.Collections.Generic.Dictionary<int, float>();

        private static void Postfix(Actor __instance, Actor.DeathType deathType, bool __runOriginal)
        {
            if (!__runOriginal)
            {
                return;
            }
            var recorder = __instance as Player;
            if (recorder != null)
            {
                LastDeathType[recorder.playerID] = (int)deathType;
                LastDeathTime[recorder.playerID] = UnityEngine.Time.realtimeSinceStartup;
            }
        }

        private static void Prefix(Actor __instance, Actor.DeathType deathType)
        {
            var player = __instance as Player;
            if (player == null)
            {
                return;
            }
            var gm = Singleton<GameManager>.Instance;
            var pos = player.transform.position;
            // killer 决定"谁加分"：Player.Die 里只有 killer 是个别的 Player 才会 AddPlayerKill。
            // 落水死如果不加分，第一步就要看这里 killer 是不是空的。
            string killerText = "无";
            var k = player.killer;
            if (k != null)
            {
                var kp = k as Player;
                killerText = kp != null ? ("Player#" + kp.playerID) : k.name;
                if (k == player)
                {
                    killerText += "(自己)";
                }
            }
            Plugin.Log.LogInfo(
                $"[死亡诊断] {player.name} playerID={player.playerID} " +
                $"类型={(player.playerType == PlayerType.Bot ? "Bot" : "人")} " +
                $"原因={deathType} 位置=({pos.x:F2},{pos.y:F2}) " +
                $"状态={player.actorState} 局状态={(gm != null ? gm.gameState.ToString() : "?")} " +
                $"killer={killerText} " +
                // 2.4.75：越界死亡到底是"真掉下去"还是"缩圈/边界误判"
                $"越界标记={player.isOutOfBounds} 越界计时={player.outOfBoundsTimer:F2}");
        }
    }
}
