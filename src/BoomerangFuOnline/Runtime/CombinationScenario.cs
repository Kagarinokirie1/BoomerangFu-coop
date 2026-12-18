using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 顺次授予，保留原版的互斥、挤出、补镖与护盾副作用。
    internal static class CombinationScenario
    {
        private static readonly PowerupType[][] Groups =
        {
            new[] { PowerupType.FireDisc, PowerupType.SlimeDisc, PowerupType.MultiDisc },
            new[] { PowerupType.SlimeDisc, PowerupType.FireDisc, PowerupType.DrillDisc },
            new[] { PowerupType.MoveFaster, PowerupType.DashThroughWalls, PowerupType.Decoy },
            new[] { PowerupType.ExplosiveDisc, PowerupType.MultiDisc, PowerupType.ControlledDisc },
            new[] { PowerupType.DrillDisc, PowerupType.ControlledDisc, PowerupType.TeleportDisc },
            new[] { PowerupType.DashThroughWalls, PowerupType.Decoy, PowerupType.MoveFaster, PowerupType.FireDisc },
            new[] { PowerupType.ExtraDisc, PowerupType.FireDisc, PowerupType.MultiDisc },
            new[] { PowerupType.ExtraDisc, PowerupType.SlimeDisc, PowerupType.DrillDisc },
            new[] { PowerupType.ExtraDisc, PowerupType.Shield, PowerupType.ControlledDisc }
        };
        private static int _step, _sample;
        private static bool _throw;
        private static int _observed, _sampleTick;

        internal static void Inject(PlayerInput input, float time)
        {
            if (time < 14f || time > 15.2f) return;
            input.inputMove = -((Vector2)input.player.transform.position).normalized;
            input.inputThrowHeld = time < 14.8f;
            if (!input.inputThrowHeld && !_throw) input.inputThrow = _throw = true;
        }

        internal static void Tick(OnlineSession s, GameManager gm, float t)
        {
            if (s.LoadedRound != 1) return;
            bool host = s.Role == NetRole.Host;
            if (host && _step < Groups.Length && t >= 1f + 1.45f * _step)
            {
                foreach (var p in gm.players)
                {
                    p.IsShielded = false;
                    p.ClearPowerups();
                    foreach (var power in Groups[(_step + p.playerID) % 3 + _step / 3 * 3])
                        p.StartPowerup(power);
                }
                _step++;
            }
            if (_sample < Groups.Length && t >= 2f + 1.45f * _sample)
            {
                foreach (var p in gm.players)
                {
                    int id = host ? p.playerID : SlotMap.Unmirror(p.playerID);
                    Plugin.Log.LogInfo($"[组合核对] 步={_sample} 槽={id} 技能={(int)p.activePowerup} 盾={p.IsShielded} 手中={p.HasDiscs} 持镖动画={p.character.anim.GetInteger("HasDiscs")} 可见={p.character.IsVisible}");
                }
                if (_sample == 8) VoyageScenario.Capture("组合双持");
                _sample++;
            }
            if (t >= 14.8f && t < 17.8f)
            {
                bool report = t >= 14.8f + _sampleTick * 0.1f;
                if (report) _sampleTick++;
                foreach (var player in gm.players)
                {
                    int slot = host ? player.playerID : SlotMap.Unmirror(player.playerID);
                    if (player.HasDiscs == 1) _observed |= 1 << slot;
                    if (report) Plugin.Log.LogInfo($"[双持轨迹] 时间={_sampleTick} 槽={slot} 手中={player.HasDiscs} 状态={player.actorState}");
                }
            }
            if (t >= 15.25f && _sample == Groups.Length)
            {
                _sample++;
                VoyageScenario.Capture("组合投掷");
            }
            if (t >= 17.8f && _sample == Groups.Length + 1)
            {
                _sample++;
                Plugin.Log.LogInfo($"[双持变化] 投出掩码={_observed}");
                foreach (var p in gm.players)
                {
                    int id = host ? p.playerID : SlotMap.Unmirror(p.playerID);
                    Plugin.Log.LogInfo($"[组合投掷] 槽={id} 手中={p.HasDiscs} 状态={p.actorState}");
                }
            }
        }
    }
}
