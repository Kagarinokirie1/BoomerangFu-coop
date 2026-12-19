using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 三端换端口和单客机断流专项。两项分别启动，测试期间保持同一个房间。
    internal static class RouteScenario
    {
        private static int _changed, _verified, _advanced, _before, _slot = -1;
        private static float _maxGap;
        private static Vector2 _origin;

        internal static void MoveAfterRecovery(PlayerInput input, OnlineSession s, float time)
        {
            if (s.Role == NetRole.Client && SlotMap.MySlotInHostView == 1 && s.LoadedRound == 1 &&
                time >= 28f && time < 28.4f)
                input.inputMove = -((Vector2)input.player.transform.position).normalized;
        }

        internal static void Outage(OnlineSession s, GameManager gm, float time)
        {
            if (!s.WorldReady || time < 1f) return;
            bool host = s.Role == NetRole.Host;
            int slot = host ? 0 : SlotMap.MySlotInHostView;
            if (_slot < 0) _slot = slot;
            int round = s.LoadedRound;
            var actor = gm.players.Find(p => p && p.playerID == (host ? 1 : SlotMap.Mirror(1)));
            if (!actor || _slot != slot) { Plugin.Log.LogError("[断流演练] 槽位改变或角色缺失"); return; }
            if (_changed != round)
            {
                _changed = round;
                _before = s.SnapshotSeq;
                _maxGap = 0;
                _origin = actor.transform.position;
                if (slot == 1 && round == 1) NetSim.InterruptForTest(22);
            }
            float age = host ? 0 : Time.realtimeSinceStartup - s.LastSnapshotAt;
            _maxGap = Mathf.Max(_maxGap, age);
            if (time >= (round == 1 ? 31f : 3f) && _verified != round)
            {
                _verified = round;
                bool data = host ? s.ActivePeerCount == 2 : age < 0.6f && s.SnapshotSeq - _before > 20;
                bool gap = slot == 1 && round == 1 ? _maxGap >= 21f : _maxGap < 1f;
                float moved = Vector2.Distance(_origin, actor.transform.position);
                Plugin.Log.LogInfo($"[断流核对] 回合={round} 槽={slot} 恢复={data && s.Connected} 间隔正确={gap} 已移动={moved > 1f} 待确认={s.PendingConfirmations} 最长间隔={_maxGap:F2} 位移={moved:F2}");
            }
            if (host && round == 1 && time >= 32f && _advanced == 0)
            {
                _advanced = 1;
                gm.StartCoroutine(gm.SkipToNextLevel());
            }
        }

        // 复现跨场景时代理随齿轮平台被卸载的路线，固定地图和出生种子。
        private static readonly string[] Maps = { "LevelCrate", "LevelFourCogs", "LevelMarketplace",
            "LevelBigRaft", "LevelWheel", "LevelCityRooftopManholes", "LevelPlants" };
        private static readonly int[] Seeds = { 1777754176, 1854670668, 601826316,
            966615079, 1217458317, 1442691705, 26951049 };

        // 服装演练的第三场固定转门布局，防止等候观察时被机关夹死。
        internal static int Seed(int index, int fallback) =>
            index == 2 && ScenarioCheck.AwardTest != "" ? 1299646193 :
            index == 0 && ScenarioCheck.SkirmishSeed > 0 ? ScenarioCheck.SkirmishSeed :
            ScenarioCheck.TestRoute && index >= 0 && index < Seeds.Length ? Seeds[index] : fallback;

        internal static void ChooseMaps(LevelManager lm, System.Collections.Generic.List<LevelAsset> list)
        {
            for (int i = 0; i < Maps.Length; i++)
            {
                var map = lm.levelAssets.Find(a => a != null && a.path.EndsWith("/" + Maps[i] + ".unity"));
                if (map == null) { Plugin.Log.LogError("[线路演练] 缺少地图 " + Maps[i]); return; }
                if (i < list.Count) list[i] = map;
                else list.Add(map);
            }
        }

        internal static void Tick(OnlineSession s, GameManager gm, float time)
        {
            if (!s.WorldReady || time < 1f) return;
            int round = s.LoadedRound;
            bool host = s.Role == NetRole.Host;
            int slot = host ? 0 : SlotMap.MySlotInHostView;
            if (_slot < 0) _slot = slot;
            if (round > _changed)
            {
                _changed = round;
                _before = s.SnapshotSeq;
                if (!host && !s.RebindClient()) Plugin.Log.LogError("[线路演练] 无法换端口");
            }
            if (time >= 3f && round > _verified)
            {
                _verified = round;
                int mask = 0;
                foreach (var player in gm.players)
                    if (player != null) mask |= 1 << player.playerID;
                if (mask != 7) Plugin.Log.LogError($"[线路演练] 角色缺失 回合={round} 掩码={mask}");
                bool live = host ? s.ActivePeerCount == 2 :
                    s.SnapshotSeq - _before >= 20 && Time.realtimeSinceStartup - s.LastSnapshotAt < 0.6f;
                Plugin.Log.LogInfo($"[线路演练] 回合={round} 槽={slot} 连接={s.Connected} 数据恢复={live} 槽稳定={_slot == slot} 待确认={s.PendingConfirmations}");
            }
            if (host && time >= 4f && round < 7 && round > _advanced)
            {
                _advanced = round;
                gm.StartCoroutine(gm.SkipToNextLevel());
            }
        }
    }
}
