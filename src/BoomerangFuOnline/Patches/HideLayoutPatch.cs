using System.Collections.Generic;
using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    // Level.Init 在场景加载后单独洗牌并删减道具。保留主机原版选择和危险区域过滤。
    [HarmonyPatch(typeof(Level), "Init")]
    internal static class HideLayoutPatch
    {
        private static Level _level;
        private static int _generation, _round;
        private static HashSet<uint> _applied;

        private static void Postfix(Level __instance)
        {
            _level = null;
            var s = Plugin.Instance?.Session;
            if (s == null || !s.Connected || !s.WorldReady ||
                Singleton<SettingsManager>.Instance.matchType != SettingsManager.MatchType.HideAndSeek) return;
            _level = __instance;
            _generation = s.Generation;
            _round = s.LoadedRound;
            _applied = null;
            if (s.Role == NetRole.Host)
            {
                // PrepareRound 已完成本轮随机或轮换。此时才发布，避免沿用上一局的人选。
                var seeker = Singleton<GameManager>.Instance.GetSeeker();
                if (seeker) s.SendHideSeekSeeker((byte)seeker.playerID);
                ushort roots = 0;
                foreach (var root in _level.hideAndSeekPropRoots)
                    if (root != null && root.activeSelf) roots++;
                var keys = new List<uint>();
                foreach (var item in Pool())
                    if (item.gameObject.activeInHierarchy) keys.Add(Key(item));
                s.PublishLayout(roots, keys);
                Report(s, 0);
            }
            else Tick(s);
        }

        private static uint Key(InteractiveObstacle obj) => WorldCodec.Key(WorldKey.Path(obj.transform));

        private static IEnumerable<InteractiveObstacle> Pool()
        {
            foreach (var item in _level.allInteractiveObstacles)
                if (item != null && item.disguiseType != 0 && item.includedInHideAndSeekPool)
                    yield return item;
        }

        internal static void Tick(OnlineSession s)
        {
            if (_level == null || s.Role != NetRole.Client || s.Generation != _generation ||
                s.LoadedRound != _round || s.HideLayout == null || _applied == s.HideLayout) return;
            _applied = s.HideLayout;
            var roots = _level.hideAndSeekPropRoots;
            bool rebuild = false;
            for (int i = 0; i < roots.Count; i++)
            {
                if (roots[i] == null || roots[i].activeSelf == (i < s.HideRoots)) continue;
                roots[i].SetActive(i < s.HideRoots);
                rebuild = true;
            }
            if (rebuild)
            {
                foreach (var item in _level.GetComponentsInChildren<InteractiveObstacle>())
                    if (!_level.allInteractiveObstacles.Contains(item)) _level.allInteractiveObstacles.Add(item);
            }
            var remaining = new HashSet<uint>(_applied);
            int changed = 0;
            foreach (var item in Pool())
            {
                uint key = Key(item);
                bool active = _applied.Contains(key);
                remaining.Remove(key);
                if (item.gameObject.activeSelf == active) continue;
                item.gameObject.SetActive(active);
                changed++;
            }
            if (remaining.Count > 0)
                Plugin.Log.LogError($"[捉迷藏布局] 缺少对象 {remaining.Count}");
            _level.MarkObstaclesDirty();
            if (Singleton<SettingsManager>.Instance.numBots > 0)
                Singleton<LevelManager>.Instance.RescanPathfindingGraph();
            Report(s, changed);
        }

        private static void Report(OnlineSession s, int changed)
        {
            var rows = new List<string>();
            foreach (var item in Pool())
            {
                if (!item.gameObject.activeInHierarchy) continue;
                var p = item.transform.position;
                rows.Add($"{Key(item):X8}/{(int)item.disguiseType}/{Mathf.RoundToInt(p.x * 100)}/{Mathf.RoundToInt(p.y * 100)}");
            }
            rows.Sort(System.StringComparer.Ordinal);
            Plugin.Log.LogInfo($"[捉迷藏布局] 回合={s.LoadedRound} 数量={rows.Count} 指纹={WorldCodec.Key(string.Join("|", rows)):X8} 修正={changed}");
        }
    }
}
