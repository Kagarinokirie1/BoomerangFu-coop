using System.Collections.Generic;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 只在三人巡检时采样。看模型本身的局部旋转，避免父级在动就误判为外壳也在转。
    internal static class MapSurvey
    {
        private sealed class Probe
        {
            public string Kind, Key;
            public Transform Model;
            public MovingFloor Floor;
            public Quaternion Last;
            public Vector3 LastPos;
            public float Rotation, Travel, Speed;
            public bool Enabled;
        }

        private static readonly List<Probe> Probes = new List<Probe>();
        private static int _total, _round, _done, _advanced;

        internal static void Choose(List<LevelAsset> list, bool shortRun, int first)
        {
            // 只替换本次演练的播放列表，不改玩家保存的地图勾选。
            var gm = Singleton<GameManager>.Instance;
            var all = Singleton<LevelManager>.Instance.levelAssets;
            var eligible = all.FindAll(a => a != null && a.complexity != LevelAsset.Complexity.Tutorial &&
                a.minPlayers <= 3 && a.maxPlayers >= 3 && a.supportedMatchTypes.Contains(SettingsManager.MatchType.DeathMatch) &&
                gm.IsDLCUnlocked(a.requiredDLC));
            if (eligible.Count == 0) { Plugin.Log.LogError("[巡检清单] 没有可用地图"); return; }
            list.Clear();
            list.AddRange(eligible);
            list.Sort((a, b) => string.CompareOrdinal(a.path, b.path));
            foreach (string name in new[] { "LevelCityCanals", "LevelBigRaft", "LevelHenge" })
            {
                int i = list.FindIndex(a => a.path.EndsWith("/" + name + ".unity"));
                if (i < 0) continue;
                var map = list[i];
                list.RemoveAt(i);
                list.Insert(0, map);
            }
            if (shortRun && list.Count > 3) list.RemoveRange(3, list.Count - 3);
            if (first > list.Count) { Plugin.Log.LogError("[巡检清单] 起始序号超过地图总数"); return; }
            Plugin.Log.LogInfo($"[巡检范围] 首张={first} 总数={list.Count}");
            if (first > 1) list.RemoveRange(0, first - 1);
            _total = list.Count;
            Plugin.Log.LogInfo($"[巡检清单] 张数={_total}");
        }

        private static void Add(Behaviour source, Transform model, string kind, MovingFloor floor = null)
        {
            if (!model) { Plugin.Log.LogError("[机关巡检] 模型缺失 " + source.name); return; }
            Probes.Add(new Probe { Kind = kind, Key = WorldKey.Path(model), Model = model,
                Enabled = source.enabled, Last = model.localRotation, Floor = floor,
                LastPos = floor ? floor.transform.position : model.position });
        }

        private static void Begin(bool host)
        {
            Probes.Clear();
            foreach (var pin in Object.FindObjectsOfType<MovingObstacleRollingPin>())
                Add(pin, pin.roller, "障碍滚木");
            foreach (var pin in Object.FindObjectsOfType<MovingFloorRollingPin>())
                Add(pin, pin.roller, "平台滚木");
            foreach (var spin in Object.FindObjectsOfType<AutoRotate>())
                if (spin.speed != 0f && (spin.rotateX || spin.rotateY || spin.rotateZ))
                    Add(spin, spin.transform, spin.rotateX || spin.rotateY ? "立体自转" : "平面自转");
            foreach (var floor in Object.FindObjectsOfType<MovingFloor>())
            {
                Add(floor, floor.transform, "平台", floor);
                if (host && floor is MovingFloorReactive reactive && reactive.positions.Length > 1)
                    reactive.Toggle();
            }
        }

        // 陷阱可能令三人同时坠落。原版已安排延迟结算时，必须继续原回合流程。
        internal static void Menu(OnlineSession s, GameManager gm)
        {
            if (s.Role != NetRole.Host || !gm || _done == 0 || _done >= _total ||
                _advanced >= _done || gm.gameState != GameManager.GameState.Menu) return;
            var menu = Singleton<UIManager>.Instance?.GetCurrentMenu() as UIMenuRoundEnd;
            if (!menu || !menu.continueButton || !menu.continueButton.gameObject.activeInHierarchy ||
                !menu.continueButton.interactable) return;
            _advanced = _done;
            Plugin.Log.LogInfo($"[巡检结算] 回合={_done} 原版继续");
            menu.UIResponse_Continue();
        }

        internal static void Tick(OnlineSession s, GameManager gm, float t)
        {
            if (!s.WorldReady || t < 0.35f) return;
            int round = s.LoadedRound;
            bool host = s.Role == NetRole.Host;
            if (_round != round)
            {
                _round = round;
                Begin(host);
            }
            if (_done != round)
            {
                foreach (var p in Probes)
                {
                    if (!p.Model) continue;
                    // Quaternion.Angle 会把高速渲染下的小角度舍入为零，低速平台应累加半角正弦。
                    var delta = Quaternion.Inverse(p.Last) * p.Model.localRotation;
                    float sin = new Vector3(delta.x, delta.y, delta.z).magnitude;
                    p.Rotation += 2f * Mathf.Rad2Deg * Mathf.Atan2(sin, Mathf.Abs(delta.w));
                    p.Last = p.Model.localRotation;
                    if (!p.Floor) continue;
                    p.Travel += Vector3.Distance(p.LastPos, p.Floor.transform.position);
                    p.LastPos = p.Floor.transform.position;
                    p.Speed = Mathf.Max(p.Speed, p.Floor.velocity.magnitude);
                }
                if (t < 2.35f) return;
                _done = round;
                foreach (var p in Probes)
                    Plugin.Log.LogInfo($"[机关巡检] 回合={round} 类别={p.Kind} 角度={p.Rotation:F2} 行程={p.Travel:F2} 峰速={p.Speed:F2} 原驱动={p.Enabled} 路径={p.Key}");
                int visible = 0;
                foreach (var player in gm.players)
                    if (player && player.character && player.character.IsVisible && player.gameObject.activeInHierarchy)
                        visible |= 1 << (host ? player.playerID : SlotMap.Unmirror(player.playerID));
                bool live = host ? s.ActivePeerCount == 2 : Time.realtimeSinceStartup - s.LastSnapshotAt < 0.6f;
                string scene = Singleton<LevelManager>.Instance.level.gameObject.scene.path;
                Plugin.Log.LogInfo($"[地图巡检] 回合={round} 地图={scene} 可见={visible} 在线={live} 观察槽={(host ? 0 : SlotMap.MySlotInHostView)}");
                if (host && round == _total) Plugin.Log.LogInfo($"[巡检完成] 张数={round}");
            }
            if (host && round < _total && _advanced < round && t >= 3.25f)
            {
                if (gm.OpponentsLeftStandingNow() <= 1 ||
                    gm.players.Exists(p => p && p.actorState == Actor.ActorState.Falling)) return;
                _advanced = round;
                gm.StartCoroutine(gm.SkipToNextLevel());
            }
        }
    }
}