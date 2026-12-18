using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 探针：谁死了、被谁杀的、切片表现有没有真的播出去。
    /// 用来定位"主机打死客机、主机视角没有死亡动画"。只读。
    /// </summary>
    [HarmonyPatch(typeof(Actor), "Die")]
    internal static class DeathAnimProbe
    {
        private static void Postfix(Actor __instance, Actor.DeathType deathType)
        {
            var p = __instance as Player;
            if (p == null || p.character == null)
            {
                return;
            }
            try
            {
                var k = p.killer as Player;
                Plugin.Log.LogInfo(
                    $"[死亡表现] {p.name}#{p.playerID} 原因={deathType} " +
                    $"killer={(k != null ? ("#" + k.playerID) : (p.killer != null ? p.killer.name : "无"))}" +
                    $" 冻结={p.IsFrozen} 已切片={p.character.IsSliced} 可见={p.character.IsVisible} " +
                    $"状态={p.actorState} 复活中={p.isSpawningIn} 局状态={(Singleton<GameManager>.Instance != null ? Singleton<GameManager>.Instance.gameState.ToString() : "?")}");
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[死亡表现] 读取失败：" + ex.Message);
            }
        }
    }
}
