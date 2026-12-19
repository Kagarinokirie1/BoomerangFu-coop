using BoomerangFuOnline.Net;
using BoomerangFuOnline.Runtime;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    // 原版找不到落点时仍使用最后一次输出的零坐标。保留原版重试次数和水平落点，
    // 只将兜底高度对齐成功选点时的值，避免金镖本体沉入地面并显示为遮挡色。
    [HarmonyPatch(typeof(LevelManager), nameof(LevelManager.FindSuitableDiscSpawnPoint))]
    internal static class GoldenDiscSpawnDepthPatch
    {
        private static void Postfix(bool __result, ref UnityEngine.Vector3 point)
        {
            if (!__result && point.z == 0f && Plugin.Instance?.Session?.Role == NetRole.Host)
                point.z = -0.25f;
        }
    }

    // 原版正常投掷排除了金镖，但 DropDisc 会把死亡或缴械时的技能原样复制给掉落物。
    [HarmonyPatch(typeof(Disc), nameof(Disc.Init))]
    internal static class GoldenDiscInitPatch
    {
        private static void Prefix(Disc __instance, bool isGoldenDisc)
        {
            if (isGoldenDisc && Plugin.Instance?.Session?.Connected == true)
                __instance.discPowerup = PowerupType.None;
        }
    }

    // 爆炸、地形越界销毁和爆炸瞬移都可能调用 Explode。原版只安排补普通镖。
    [HarmonyPatch(typeof(Disc), nameof(Disc.Explode))]
    internal static class GoldenDiscExplodePatch
    {
        private static void Prefix(Disc __instance, out bool __state)
        {
            var s = Plugin.Instance?.Session;
            __state = __instance.IsGoldenDisc && __instance.gameObject.activeInHierarchy &&
                s != null && s.Role == NetRole.Host && s.WorldReady;
        }

        private static void Postfix(bool __state)
        {
            if (__state) GoldenRecovery.Exploded(Plugin.Instance.Session);
        }
    }
}
