using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 联机时的关卡诊断日志：用来定位"安全区虚线画错"这类只在客机出现的问题。
    /// 只有连着主机时才打印，单机不刷屏。
    /// </summary>
    internal static class Diag
    {
        public static bool Enabled
        {
            get
            {
                var p = Plugin.Instance;
                return p != null && p.Session != null && p.Session.Connected;
            }
        }

        public static void Log(string msg)
        {
            if (Enabled)
            {
                Plugin.Log.LogInfo("[诊断] " + msg);
            }
        }
    }

    [HarmonyPatch(typeof(LevelManager), "LoadNewLevel")]
    internal static class DiagLoadNewLevelPatch
    {
        private static void Prefix(LevelManager __instance)
        {
            Diag.Log($"LoadNewLevel 开始：currentScene='{__instance.currentScene}' matchIndex={__instance.matchIndex} level={( __instance.level != null ? __instance.level.name : "null")}");
        }
    }

    [HarmonyPatch(typeof(LevelManager), "InitNewLevel")]
    internal static class DiagInitNewLevelPatch
    {
        private static void Prefix(LevelManager __instance)
        {
            if (!Diag.Enabled)
            {
                return;
            }
            var level = __instance.level;
            string boxInfo = "null";
            if (level != null && level.box != null)
            {
                boxInfo = $"size={level.box.size} offset={level.box.offset} pos={level.box.transform.position} rot={level.box.transform.eulerAngles}";
            }
            Diag.Log($"InitNewLevel：level={(level != null ? level.name : "null")} box={boxInfo}");
            Diag.Log($"  levelBoundaryLine={( __instance.levelBoundaryLine != null ? "有" : "空")} levelBoundary={( __instance.levelBoundary != null ? "有" : "空")}");
            if (__instance.levelBoundary != null)
            {
                Diag.Log($"  boundary size={__instance.levelBoundary.size} pos={__instance.levelBoundary.transform.position}");
            }
            if (level != null)
            {
                Diag.Log($"  allowPlayersOutOfBounds={level.allowPlayersOutOfBounds} hideBounds={level.hideBounds}");
            }
        }
    }

    [HarmonyPatch(typeof(LevelBoundaryLine), "SetLineCorners")]
    internal static class DiagSetLineCornersPatch
    {
        private static void Prefix(Vector2[] corners)
        {
            if (!Diag.Enabled)
            {
                return;
            }
            if (corners == null)
            {
                Diag.Log("SetLineCorners：corners 为 null");
                return;
            }
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < corners.Length; i++)
            {
                sb.Append(corners[i].ToString("F2")).Append(" ");
            }
            Diag.Log($"SetLineCorners：{corners.Length} 个角 -> {sb}");
        }
    }

    [HarmonyPatch(typeof(Level), "Init")]
    internal static class DiagLevelInitPatch
    {
        private static void Prefix(Level __instance)
        {
            if (!Diag.Enabled)
            {
                return;
            }
            Diag.Log($"Level.Init 开始：{__instance.name} box={( __instance.box != null ? __instance.box.size.ToString() : "null")}");
        }
    }
}
