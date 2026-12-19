using System.Collections;
using System.Collections.Generic;
using System.Reflection;
using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    [HarmonyPatch(typeof(LevelManager), "LoadNewLevel")]
    internal static class LevelSeedPatch
    {
        private static readonly FieldInfo Playlist =
            AccessTools.Field(typeof(LevelManager), "matchPlaylist");

        private static void Postfix(LevelManager __instance, ref IEnumerator __result)
        {
            var s = Plugin.Instance?.Session;
            if (s != null && s.Connected)
                __result = Load(__instance, __result, s, s.Generation);
        }

        private static IEnumerator Load(LevelManager lm, IEnumerator original, OnlineSession s, int generation)
        {
            LevelChunkPatch.ResetLog();
            var gm = Singleton<GameManager>.Instance;
            bool host = s.Role == NetRole.Host;
            if (!host)
            {
                float started = Time.realtimeSinceStartup;
                float deadline = started + 20f;
                bool extended = false;
                while (s.PendingLevelPathStamp <= s.LoadingRound && s.Connected &&
                    generation == s.Generation && !gm.abortLoading && Time.realtimeSinceStartup < deadline)
                {
                    if (!extended && s.LastRecvAgo >= 8f)
                    {
                        // 仅在实际断流时多留一个换端口重试窗口，正常换图不增加等待。
                        deadline = started + 35f;
                        extended = true;
                        Plugin.Log.LogWarning("[关卡同步] 等待地图时断流，允许线路恢复后补发关卡");
                    }
                    yield return null;
                }
                if (gm.abortLoading || generation != s.Generation) yield break;
                var asset = lm.levelAssets.Find(a => a != null && a.path == s.PendingLevelPath);
                if (!s.Connected || s.PendingLevelPathStamp <= s.LoadingRound || asset == null)
                {
                    Plugin.Log.LogError("[关卡同步] 未收到有效的新回合，终止加载");
                    gm.abortLoading = true;
                    Singleton<UIManager>.Instance.QuitMatch();
                    yield break;
                }
                Playlist.SetValue(lm, new List<LevelAsset> { asset });
                lm.matchIndex = 0;
                s.LoadingRound = s.PendingLevelPathStamp;
            }

            // 原版先卸载旧场景，再跳过不适用的地图。LoadSceneAsync 挂起时才能读取最终路径。
            int round = 0;
            while (original.MoveNext())
            {
                if (round == 0 && original.Current is AsyncOperation && generation == s.Generation && s.Connected)
                {
                    if (host) s.SendLevel(lm.currentScene, Runtime.RouteScenario.Seed(
                        s.PendingLevelPathStamp, Random.Range(1, int.MaxValue)));
                    round = s.PendingLevelPathStamp;
                    Plugin.Instance.LastSeedUsed = s.PendingLevelSeed;
                    Random.InitState(s.PendingLevelSeed);
                }
                yield return original.Current;
            }
            if (round > 0 && generation == s.Generation && s.PendingLevelPathStamp == round &&
                lm.nextLevelLoaded && lm.level != null && !gm.abortLoading)
            {
                s.LoadedRound = round;
                if (!host) s.ReportPrepared();
                if (!host && Runtime.AwardScenario.HoldLoad(round)) yield return new WaitForSecondsRealtime(10f);
                float until = Time.realtimeSinceStartup + (host ? 8f : 10f);
                while (s.Connected && generation == s.Generation && !gm.abortLoading &&
                       round == s.PendingLevelPathStamp && Time.realtimeSinceStartup < until &&
                       !(host ? s.AllPrepared : s.Released)) yield return null;
                if (generation != s.Generation || !s.Connected || round != s.PendingLevelPathStamp || gm.abortLoading)
                    yield break;
                if (!(host ? s.AllPrepared : s.Released))
                    Plugin.Log.LogWarning($"[关卡同步] 就绪等待超时 回合={round}");
                if (host) s.ReleaseRound();
                Plugin.Log.LogInfo($"[关卡同步] 场景就绪 回合={round} 路径={lm.currentScene}");
            }
        }
    }
}
