using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 仅 bfo_scenario.flag 指定时运行。拾取、投掷、掉落和复活走游戏入口。
    internal static class FeedbackScenario
    {
        private static int _step, _sent, _max, _flights, _falls, _shield, _off, _dual;
        private static bool _done, _heldAgain;
        private static bool _dashChecked;
        private static ushort _waterId;
        private static float _waterAt, _fallAt;
        private static float _next;
        private static string _last, _lastShield;

        internal static void Inject(PlayerInput input, OnlineSession s, float t, bool water)
        {
            if (!water && s.Role == NetRole.Host && t >= 2.3f && _sent == 0)
            {
                input.inputMove = Vector2.up;
                input.inputDash = true;
                _sent++;
                return;
            }
            if (s.Role != NetRole.Client || SlotMap.MySlotInHostView != (water ? 1 : 2)) return;
            if (_sent >= (water ? 1 : 2)) return;
            float since = t - 4 - 2 * _sent;
            if (since < 0) return;
            input.inputMove = Vector2.right;
            if (since < 0.55f) input.inputThrowHeld = true;
            else { input.inputThrow = true; _sent++; }
        }

        internal static void Tick(OnlineSession s, GameManager gm, float t, bool water)
        {
            if (!s.WorldReady || _done) return;
            bool host = s.Role == NetRole.Host;
            Player Get(int slot) => gm.players.Find(p => p && p.playerID == (host ? slot : SlotMap.Mirror(slot)));
            var a = Get(1);
            var b = Get(2);
            int gold = 0, normal = 0;
            Disc disc = null;
            foreach (var d in gm.activeDiscs)
            {
                if (!d || !d.gameObject.activeInHierarchy) continue;
                if (d.IsGoldenDisc)
                {
                    gold++;
                    disc = d;
                    if (d.discPowerup != PowerupType.None) Plugin.Log.LogError("[反馈核对] 金镖继承技能");
                }
                else if (water && d.isMiniDisc) Plugin.Log.LogError("[反馈核对] 金镖分裂");
                else if (d.DiscOwner == b) normal++;
            }
            if (water)
            {
                if (!host && SlotMap.MySlotInHostView == 1 && !_dashChecked &&
                    a.actorState == Actor.ActorState.Alive && a.HasGoldenDisc == Player.HoldingGoldenDisc.IsThrown &&
                    a.activePowerup.HasPowerup(PowerupType.TeleportDisc))
                {
                    for (int i = 0; i < s.PeerDiscCount; i++)
                    {
                        var st = s.PeerDiscs[i];
                        if (st.OwnerId != 1 || (st.Flags & 2) == 0 || (st.Visible & 1) == 0 ||
                            a.IsPositionOverHazard(new Vector2(st.X, st.Y))) continue;
                        _dashChecked = true;
                        bool accepted = a.Dash();
                        Plugin.Log.LogInfo($"[反馈核对] 飞行金镖={st.NetId} 瞬移技能=True 按键返回={accepted} 普通冲刺={a.IsDashing}");
                        break;
                    }
                }
                gold += DiscSync.GoldenVisible();
                int holders = 0;
                foreach (var p in gm.players)
                    if (p.HasGoldenDisc == Player.HoldingGoldenDisc.IsHolding) holders++;
                _max = Mathf.Max(_max, gold + holders);
                if (t > 4 && a.HasGoldenDisc == Player.HoldingGoldenDisc.IsThrown && gold == 1) _flights++;
                if (a.actorState == Actor.ActorState.Falling) _falls |= 1;
                if (b.actorState == Actor.ActorState.Falling) _falls |= 2;
                if (_falls == 3 && a.HasGoldenDisc == Player.HoldingGoldenDisc.IsHolding && a.goldenHoldTime > 0.5f) _heldAgain = true;
            }
            else
            {
                if (host && _step == 0 && t >= 2)
                {
                    Get(0).StartPowerup(PowerupType.Shield);
                    Get(0).StartPowerup(PowerupType.Decoy);
                    b.StartPowerup(PowerupType.ExtraDisc);
                    ScenarioCheck.Place(b, new Vector2(-12f, 0f));
                    _step++;
                }
                foreach (var d in gm.activeDecoys)
                {
                    if (!d || d.owner != Get(0)) continue;
                    if (host && t >= 4 && _step == 1) { d.IsShielded = false; _step++; }
                    var animator = d.shieldAnimator;
                    var surface = d.shield.GetComponent<Renderer>();
                    bool visible = d.shield.activeInHierarchy && surface && surface.enabled && !surface.forceRenderingOff &&
                        d.shield.transform.lossyScale.x > 1f && animator.isActiveAndEnabled;
                    string shield = $"盾={d.IsShielded} 节点={d.shield.activeInHierarchy} 可见={visible} 动画={animator.GetCurrentAnimatorStateInfo(0).shortNameHash}";
                    if (_lastShield != shield)
                    {
                        _lastShield = shield;
                        Plugin.Log.LogInfo($"[诱饵核对] 秒={t:F2} {shield} 缩放={d.shield.transform.lossyScale} 着色器={surface.sharedMaterial.shader.name}");
                    }
                    if (d.IsShielded && visible) _shield++;
                    if (_shield > 0 && !d.IsShielded && !d.shield.activeSelf) _off++;
                }
                normal += DiscSync.VisibleFor(2);
                int hands = (b.character.leftDisc.activeInHierarchy ? 1 : 0) + (b.character.rightDisc.activeInHierarchy ? 1 : 0);
                if (hands == 2 && b.HasDiscs == 2) _dual++;
                if (normal > 0) _flights++;
                _max = Mathf.Max(_max, hands + normal);
                if (hands + normal > 2) Plugin.Log.LogInfo($"[反馈超量] 秒={t:F2} 手={hands} 逻辑={b.HasDiscs} 场={normal}");
            }
            string state = $"步骤={_step} 甲={a.actorState}/{a.HasGoldenDisc} 乙={b.actorState}/{b.HasGoldenDisc} 金={gold} 手={b.HasDiscs} 场={normal}";
            if (state != _last) { _last = state; Plugin.Log.LogInfo($"[反馈过程] 秒={t:F2} {state}"); }
            if (host && water) Water(t, a, b, disc);
            if (t < (water ? 23f : 10f)) return;
            _done = true;
            Plugin.Log.LogInfo($"[反馈核对] 完成 步骤={_step} 峰值={_max} 飞行={_flights} 双持={_dual} 有盾={_shield} 破盾={_off} 落水={_falls} 重拾={_heldAgain}");
        }

        private static void Water(float t, Player a, Player b, Disc gold)
        {
            if (t < _next || t < 2) return;
            if (_step == 0 && gold && gold.canBePickedUp)
            {
                a.StartPowerup(PowerupType.MultiDisc);
                a.StartPowerup(PowerupType.TeleportDisc);
                ScenarioCheck.Place(a, gold.transform.position);
            }
            else if (_step == 1 && a.HasGoldenDisc == Player.HoldingGoldenDisc.IsHolding && t >= 3)
                ScenarioCheck.Place(a, new Vector2(-11.75f, 14.96f));
            else if (_step == 2 && a.HasGoldenDisc == Player.HoldingGoldenDisc.IsThrown && gold)
            {
                // 先让 P2 在岸上收到飞行帧并尝试冲刺，再测试投镖者落水。
                if (_fallAt == 0) _fallAt = t + 0.3f;
                if (t < _fallAt) return;
                Plugin.Log.LogInfo($"[反馈核对] 分裂技能={a.activePowerup.HasPowerup(PowerupType.MultiDisc)} 镖技能={gold.discPowerup}");
                ScenarioCheck.Place(a, WaterPoint());
            }
            else if (_step == 3 && (_falls & 1) != 0 && a.actorState == Actor.ActorState.Alive && gold && gold.canBePickedUp)
                ScenarioCheck.Place(b, gold.transform.position);
            else if (_step == 4 && b.HasGoldenDisc == Player.HoldingGoldenDisc.IsHolding) ScenarioCheck.Place(b, WaterPoint());
            else if (_step == 5 && _falls == 3 && b.actorState == Actor.ActorState.Alive && gold && gold.canBePickedUp)
            {
                _waterId = DiscSync.NetIdOfMapped(gold);
                _waterAt = Time.time;
                ScenarioCheck.Place(gold, WaterPoint());
                Plugin.Log.LogInfo($"[反馈核对] 持镖落水已补 金镖入水={_waterId} 无地板={gold.IsDroppedInHazard()}");
            }
            else if (_step == 6 && gold && gold.canBePickedUp && !gold.IsDroppedInHazard())
            {
                ushort id = DiscSync.NetIdOfMapped(gold);
                if (_waterId == 0 || id == 0 || id == _waterId || Time.time - _waterAt < 2f)
                    Plugin.Log.LogError("[反馈核对] 水面金镖未按原版延时补发");
                Plugin.Log.LogInfo($"[反馈核对] 水面补发={id} 耗时={Time.time - _waterAt:F2}，注入丢镖");
                gold.GetPickedUp(true);
            }
            else if (_step == 7 && gold && gold.canBePickedUp) ScenarioCheck.Place(a, gold.transform.position);
            else return;
            Physics2D.SyncTransforms();
            _step++;
            _next = t + 0.5f;
        }

        private static Vector2 WaterPoint()
        {
            var lm = Singleton<LevelManager>.Instance;
            var point = new Vector2(-3.64f, 24.18f);
            if (!lm.IsInBounds(point) || lm.IsPositionOffCliff(point) || Physics2D.OverlapCircle(point, 0.8f, lm.floorLayers))
            {
                for (int x = -16; x <= 16; x++)
                    for (int y = -16; y <= 16; y++)
                    {
                        var v = new Vector2(x, y);
                        if (lm.IsInBounds(v) && !lm.IsPositionOffCliff(v) && !Physics2D.OverlapCircle(v, 1.5f, lm.floorLayers))
                            return v;
                    }
                Plugin.Log.LogError("[反馈核对] 找不到水面");
            }
            return point;
        }
    }

    internal static partial class DiscSync
    {
        internal static int VisibleFor(int slot)
        {
            int n = 0;
            foreach (var sh in _shadows.Values)
                if (sh.OwnerId == slot && sh.Go && sh.Go.activeInHierarchy && sh.Main && sh.Main.enabled) n++;
            return n;
        }
    }
}
