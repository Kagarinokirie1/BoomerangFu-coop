using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 跳跃探针 A：游戏里"落地"这件事的入口。
    ///
    /// 进场时每人一次：StartRoundSequence → SpawnPlayer → Player.GetReady()
    ///   → SpawnIn 协程（Appear 动画 + 上线 0.433 秒后 GroundSlam + Camera3D.Shake）。
    /// 客机如果开了两遍局（两份 StartRoundSequence），这里就会被调两次 —— 落地表现也就有两次。
    /// 只读。
    /// </summary>
    [HarmonyPatch(typeof(Player), "GetReady")]
    internal static class GetReadyProbe
    {
        private static void Prefix(Player __instance)
        {
            if (__instance == null)
            {
                return;
            }
            var gm = Singleton<GameManager>.Instance;
            Diag.Log(
                "[跳跃探针] GetReady " + __instance.name + "#" + __instance.playerID +
                "(iid=" + __instance.GetInstanceID() + ")" +
                " 局状态=" + (gm != null ? gm.gameState.ToString() : "?") +
                " 位置=(" + __instance.transform.position.x.ToString("F2") + "," + __instance.transform.position.y.ToString("F2") + ")" +
                " t=" + Time.realtimeSinceStartup.ToString("F2") +
                " | 栈: " + DiscGrantProbe.Stack(5));
        }
    }

    /// <summary>
    /// 跳跃探针 B：落地震屏。SpawnIn 协程里放完 GroundSlam 就 Shake 一次。
    /// 开局这段时间如果有两次，说明落地动画放了两遍。
    /// 只读。
    /// </summary>
    [HarmonyPatch(typeof(Camera3D), "Shake")]
    internal static class CameraShakeProbe
    {
        private static void Prefix(float intensity, float duration)
        {
            var gm = Singleton<GameManager>.Instance;
            Diag.Log(
                "[跳跃探针] 震屏 强度=" + intensity.ToString("F2") +
                " 时长=" + duration.ToString("F2") +
                " 局状态=" + (gm != null ? gm.gameState.ToString() : "?") +
                " t=" + Time.realtimeSinceStartup.ToString("F2") +
                " | 栈: " + DiscGrantProbe.Stack(5));
        }
    }
}
