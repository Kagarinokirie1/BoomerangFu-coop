using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 只改演练中的房主设置。客机必须通过开赛同步得到相同规则。
    internal static class RuleScenario
    {
        private static bool _placed, _thrown, _dashed, _finished;
        private static int _peak, _local, _dropped;

        internal static void Configure(bool solo)
        {
            var sm = Singleton<SettingsManager>.Instance;
            var ms = sm.MatchSettings;
            if (solo) ms.victoryConditionDeathMatch = VictoryCondition.Survival;
            sm.ToggleStealOpponentDiscs(true);
            ms.canRetrieveDiscs = false;
            ms.canThrowDiscs = false;
            ms.powerupSpawnFrequency = PowerupSpawnFrequency.Slow;
            ms.canSwapDiscs = false;
            ms.deadDiscsArePublic = false;
            ms.discsHaveKnockback = false;
            ms.homingEnabled = false;
            ms.autoBalance = false;
            ms.edgeProtection = 2;
            ms.suddenDeathTime = 30f;
        }

        internal static void LogRules()
        {
            var sm = Singleton<SettingsManager>.Instance;
            var ms = sm.MatchSettings;
            Plugin.Log.LogInfo($"[规则核对] 胜利={sm.GetVictoryCondition} 投掷={ms.canThrowDiscs} 召回={ms.canRetrieveDiscs} 可偷={ms.canStealOpponentDiscs} 冲刺缴械={ms.dashDisarmsOpponents} 频率={ms.powerupSpawnFrequency} 换镖={ms.canSwapDiscs}");
            Plugin.Log.LogInfo($"[附加规则] 死亡公开={ms.deadDiscsArePublic} 击退={ms.discsHaveKnockback} 追踪={ms.homingEnabled} 平衡={ms.autoBalance} 边缘={ms.edgeProtection} 决胜={ms.suddenDeathTime}");
        }

        internal static void Inject(PlayerInput input, float t)
        {
            if (SlotMap.MySlotInHostView == 1 && !_thrown && t >= 2f)
            {
                input.inputMove = Vector2.up;
                if (t < 2.55f) input.inputThrowHeld = true;
                else input.inputThrow = _thrown = true;
            }
            if (SlotMap.MySlotInHostView == 2 && !_dashed && t >= 6f)
            {
                input.inputMove = Vector2.right;
                input.inputDash = _dashed = true;
            }
        }

        internal static void Tick(OnlineSession s, GameManager gm, float t)
        {
            if (!s.WorldReady || _finished) return;
            bool host = s.Role == NetRole.Host;
            if (host && !_placed && t >= 5f)
            {
                foreach (var p in gm.players)
                    ScenarioCheck.Place(p, p.playerID == 0 ? new Vector2(15, 15) : new Vector2(p.playerID == 1 ? -11 : -15, -15));
                Physics2D.SyncTransforms();
                _placed = true;
            }
            int real = 0;
            foreach (var d in gm.activeDiscs)
                if (d && d.gameObject.activeInHierarchy) real++;
            int count = real + DiscSync.VisibleFor(255) + DiscSync.VisibleFor(1);
            if (t < 5f) _peak = Mathf.Max(_peak, count);
            else
            {
                _dropped = Mathf.Max(_dropped, count);
                if (!host) _local = Mathf.Max(_local, real);
            }
            if (t < 9f) return;
            _finished = true;
            if (host)
                Plugin.Log.LogInfo($"[缴械结果] 受击槽=1 缴械次数={gm.players.Find(p => p.playerID == 1).metadata.DisarmedByPlayers}");
            Plugin.Log.LogInfo($"[规则结果] 禁投期间={_peak} 缴械峰值={_dropped} 客机实体={_local} 尝试投掷={_thrown} 尝试冲刺={_dashed}");
        }
    }
}
