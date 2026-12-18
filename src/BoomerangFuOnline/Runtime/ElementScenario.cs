using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 用原版范围格模拟火爆炸。故意使主客机场地不同，检查火焰的判定方向与实际粒子。
    internal static class ElementScenario
    {
        private static readonly System.Reflection.FieldInfo FireFx = AccessTools.Field(typeof(Actor), "onFirePFX");
        private static int _step, _input, _second = -1, _hands;
        private static string _last;
        private static readonly float[] Attacks = { 6f, 13f, 13.36f };

        internal static void Inject(PlayerInput input, OnlineSession s, float t)
        {
            if (s.Role != NetRole.Client || SlotMap.MySlotInHostView != 1 ||
                _input >= Attacks.Length || t < Attacks[_input]) return;
            input.inputMove = -((Vector2)input.player.transform.position).normalized;
            input.inputAttack = true;
            _input++;
        }

        internal static void Tick(OnlineSession s, GameManager gm, float t)
        {
            if (!s.WorldReady || _second >= 22) return;
            bool host = s.Role == NetRole.Host;
            int view = host ? 0 : SlotMap.MySlotInHostView;
            var a = gm.players.Find(p => p && p.playerID == (host ? 1 : SlotMap.Mirror(1)));
            var b = gm.players.Find(p => p && p.playerID == (host ? 2 : SlotMap.Mirror(2)));
            if (!a || !b) return;
            var cells = Singleton<CellManager>.Instance;
            if (_step == 0 && t >= 1f)
            {
                if (host)
                {
                    a.StartPowerup(PowerupType.ExtraDisc);
                    b.StartShield();
                }
                _step++;
            }
            if (_step == 1 && t >= 3f)
            {
                if (host) cells.RegisterCellsWithinRadius(CellManager.CellType.Fire, a.transform.position, 0.5f, b, 2);
                _step++;
            }
            if (_step == 2 && t >= 4.2f)
            {
                if (host) cells.RegisterCellsWithinRadius(CellManager.CellType.Ice, a.transform.position, 1.5f, b, 2);
                _step++;
            }
            if (_step == 3 && t >= 14.5f)
            {
                // 两名客机各在自己脚下生成仅本地可见的残留火格。
                if (!host)
                {
                    var self = view == 1 ? a : b;
                    var oldOwner = gm.players.Find(p => p.playerID == SlotMap.Mirror(0));
                    cells.RegisterCellsWithinRadius(CellManager.CellType.Fire, self.transform.position, 0.6f, oldOwner, 2);
                    // 令本地仍记得另一位放火者，验证原版 Die 读取的是可靠通知给出的槽。
                    self.fireOwner = oldOwner;
                    Plugin.Log.LogInfo($"[冰火残格] 观察槽={view} 有火={cells.IsPositionTouchingCellType(self.transform.position, CellManager.CellType.Fire)}");
                }
                _step++;
            }
            if (_step == 4 && t >= 18f)
            {
                if (host)
                {
                    cells.RegisterCellsWithinRadius(CellManager.CellType.Fire, a.transform.position, 0.5f, b, 2);
                    cells.RegisterCellsWithinRadius(CellManager.CellType.Fire, b.transform.position, 0.5f, a, 2);
                }
                _step++;
            }
            int hand = (a.meleeTrailLeft.isPlaying ? 1 : 0) | (a.meleeTrailRight.isPlaying ? 2 : 0);
            if ((hand & ~_hands) != 0)
                Plugin.Log.LogInfo($"[冰火出刀] 秒={t:F2} 新增={hand & ~_hands} 冻结={a.IsFrozen}");
            _hands |= hand;
            var fx = FireFx?.GetValue(a) as ParticleSystem;
            string state = $"槽1={a.actorState} 火={a.isOnFire} 粒子={fx && fx.isPlaying} 焦={a.character.IsBurnt} 冰={a.IsFrozen} 冻姿={a.character.anim.GetBool("IsFrozen")} 双持={a.HasDiscs} 槽2={b.actorState} 盾={b.IsShielded} 得分={gm.matchScores[b.playerID].Total}";
            if (_last != state || _second != (int)t)
                Plugin.Log.LogInfo($"[冰火核对] 观察槽={view} 秒={t:F2} {state}");
            if (_second != (int)t && ((int)t == 6 || (int)t == 19 || (int)t == 21))
                VoyageScenario.Capture($"冰火-{(int)t}-槽{view}");
            _last = state;
            _second = (int)t;
            if (_second >= 22) Plugin.Log.LogInfo($"[冰火结果] 观察槽={view} 刀光={_hands} {state}");
        }
    }
}
