using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 三个本地控制器分别根据自己画面选择最近对手。没有摆位、直接伤害或写入比分。
    internal static class SkirmishScenario
    {
        private static int _round, _attack, _throw, _dash;
        private static bool _holding, _granted, _captured;
        internal static void Tick(OnlineSession session, GameManager gm, float t)
        {
            if (_round != session.LoadedRound)
            {
                _round = session.LoadedRound;
                _attack = _throw = _dash = -1;
                _holding = _granted = _captured = false;
                SkirmishNavigation.Reset();
            }
            if (!_captured && t >= 2.5f)
            {
                _captured = true;
                VoyageScenario.Capture($"混战-{_round}");
            }
            if (_granted || session.Role != NetRole.Host || t < 0.4f) return;
            _granted = true;
            foreach (var player in gm.players)
            {
                // 第一局保持原始开局，后续仅补技能，原版处理继承、替换和实际作用。
                if (_round > 1)
                {
                    switch ((_round + player.playerID) % 3)
                    {
                        case 0:
                            player.StartPowerup(PowerupType.MoveFaster);
                            player.StartPowerup(PowerupType.Decoy);
                            break;
                        case 1:
                            player.StartPowerup(PowerupType.DrillDisc);
                            player.StartPowerup(PowerupType.FireDisc);
                            break;
                        default:
                            player.StartPowerup(PowerupType.MultiDisc);
                            player.StartPowerup(PowerupType.ExplosiveDisc);
                            break;
                    }
                }
                Plugin.Log.LogInfo($"[混战起步] 回合={_round} 槽={player.playerID} 技能={player.activePowerup}");
            }
        }

        internal static void Inject(PlayerInput input, float t)
        {
            var me = input.player;
            if (t < 0.9f || me.actorState != Actor.ActorState.Alive) return;
            var gm = Singleton<GameManager>.Instance;
            float best = float.MaxValue;
            Player target = null;
            bool clear = false;
            Vector2 from = me.transform.position;
            foreach (var player in gm.players)
            {
                if (player == null || player == me || player.actorState != Actor.ActorState.Alive) continue;
                float distance = Vector2.Distance(from, player.transform.position);
                bool visible = !Physics2D.Linecast(from, player.transform.position, me.obstacleLayer);
                if (clear && !visible || visible == clear && distance >= best) continue;
                best = distance;
                target = player;
                clear = visible;
            }
            if (!target) return;
            Vector2 goal = target.transform.position;
            if (!clear || !SkirmishNavigation.Direct(me, from, goal))
            {
                // 让开墙角后再蓄力。沿途只传移动和空手召回，避免冲向障碍物或隔墙挥刀。
                _holding = false;
                input.inputMove = SkirmishNavigation.Detour(me, target, t, _round);
                input.inputThrowHeld = me.HasDiscs == 0;
                return;
            }
            SkirmishNavigation.ClearPath(t, _round);
            float clock = t - 0.9f + 0.2f * SlotMap.MySlotInHostView;
            int cycle = (int)(clock / 2.6f);
            float phase = clock - cycle * 2.6f;
            input.inputMove = (goal - from).normalized;
            if (best < 3.9f && me.HasDiscs > 0 && _attack != (int)(clock * 1.8f))
            {
                input.inputAttack = true;
                _attack = (int)(clock * 1.8f);
            }
            else if (me.HasDiscs == 0)
            {
                input.inputThrowHeld = phase < 1.7f;
                _holding = false;
            }
            else if (phase < 0.85f && best > 5f)
            {
                input.inputThrowHeld = _holding = true;
            }
            else if (_holding && _throw != cycle)
            {
                input.inputThrow = true;
                _holding = false;
                _throw = cycle;
            }
            else if (_dash != cycle && phase > 1.4f && best > 4f)
            {
                input.inputDash = true;
                _dash = cycle;
            }
        }
    }
}
