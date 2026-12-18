using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 只在三端演练中复用两枚实际投出的镖。在同一帧复位位置和速度，隔离旋转、回程与网络插值。
    internal static class HomingScenario
    {
        private static readonly System.Reflection.MethodInfo Apply = AccessTools.Method(typeof(Disc), "ApplyHoming");
        private static readonly System.Reflection.FieldInfo Target = AccessTools.Field(typeof(Disc), "targetEnemy");
        private static readonly Disc[] Shots = new Disc[2];
        private static readonly Vector2[] BeforeDeath = new Vector2[2];
        private static bool _thrown, _tested, _finished;

        internal static void Inject(PlayerInput input, float t)
        {
            if (SlotMap.MySlotInHostView == 2 || t < 1.5f || _thrown) return;
            input.inputMove = Vector2.right;
            if (t < 2.1f) input.inputThrowHeld = true;
            else input.inputThrow = _thrown = true;
        }

        internal static void Tick(OnlineSession session, GameManager gm, float t)
        {
            if (_finished || !session.WorldReady) return;
            bool host = session.Role == NetRole.Host;
            if (host && !_tested)
            {
                foreach (var p in gm.players)
                {
                    if (p.playerID > 1 || Shots[p.playerID] || p.thrownDiscs.Count == 0) continue;
                    var d = p.thrownDiscs[0];
                    if (!d || d.DiscOwner != p || d.movement != Projectile.Movement.Throwing) continue;
                    Shots[p.playerID] = d;
                    Park(d, p.playerID);
                }
                if (Shots[0] && Shots[1])
                {
                    _tested = true;
                    var near = gm.players.Find(p => p.playerID == 2);
                    Sample(gm, near, "存活");
                    near.StartFall();
                    Sample(gm, near, "下坠");
                    AccessTools.Method(typeof(Player), "FallSaved").Invoke(near, null);
                    Sample(gm, near, "脱险");
                    near.Die(Actor.DeathType.melee);
                    Sample(gm, near, "死亡");
                }
            }
            if (t < 6f) return;
            _finished = true;
            var third = gm.players.Find(p => (host ? p.playerID : SlotMap.Unmirror(p.playerID)) == 2);
            Plugin.Log.LogInfo($"[导向结束] 开关={Singleton<SettingsManager>.Instance.MatchSettings.homingEnabled} 投掷={_thrown} 近处={third.actorState}");
        }

        private static void Park(Disc d, int slot)
        {
            d.movement = Projectile.Movement.Dropped;
            ScenarioCheck.Place(d, new Vector2(-18 + slot * 4, 14));
        }

        private static void Sample(GameManager gm, Player near, string phase)
        {
            for (int i = 0; i < 2; i++)
            {
                var d = Shots[i];
                var other = gm.players.Find(p => p.playerID == 1 - i);
                ScenarioCheck.Place(d.DiscOwner, new Vector2(-19, -15));
                ScenarioCheck.Place(near, new Vector2(-10, -13));
                d.movement = Projectile.Movement.Throwing;
                foreach (bool both in new[] { false, true })
                {
                    ScenarioCheck.Place(other, both ? new Vector2(-8, -17) : new Vector2(16, 15));
                    ScenarioCheck.Place(d, new Vector2(-14, -15));
                    d.throwDirection = Vector2.right;
                    if (phase == "死亡" && !both)
                    {
                        // 先保留上一步已产生的偏转，区分惯性和死亡后继续施加导向力。
                        d.velocity = BeforeDeath[i];
                        Apply.Invoke(d, null);
                        bool cleared = !(Target.GetValue(d) as GameObject);
                        Plugin.Log.LogInfo($"[导向惯性] 投手={i} 目标清空={cleared} 已偏转={BeforeDeath[i].y > 0.0001f} 速度不变={d.velocity == BeforeDeath[i]}");
                    }
                    d.velocity = Vector2.right * 20f;
                    Apply.Invoke(d, null);
                    if (phase == "脱险" && both) BeforeDeath[i] = d.velocity;
                    var target = Target.GetValue(d) as GameObject;
                    int id = target ? target.GetComponent<Player>().playerID : -1;
                    int turn = d.velocity.y > 0.0001f ? 1 : d.velocity.y < -0.0001f ? -1 : 0;
                    Plugin.Log.LogInfo($"[导向选取] 投手={i} 阶段={phase} 状态={near.actorState} 远处={both} 目标={id} 转向={turn} 纵速={d.velocity.y:F4}");
                }
                Park(d, i);
            }
        }
    }
}
