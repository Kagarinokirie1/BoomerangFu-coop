using System.Collections;
using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 仅在后台 goldpaths 演练中由主机推进。每条路径都要等下一位玩家实际拾取并计时。
    internal static class GoldPathScenario
    {
        private static readonly Actor.DeathType[] Deaths =
        {
            Actor.DeathType.disc, Actor.DeathType.melee, Actor.DeathType.squished,
            Actor.DeathType.explosion, Actor.DeathType.fall, Actor.DeathType.outofbounds,
            Actor.DeathType.teamkill, Actor.DeathType.telefrag, Actor.DeathType.fire
        };

        private static readonly string[] Faults = { "挤压", "越界延时", "越界销毁", "组件停用", "补发中断" };
        private static int _index, _phase, _peak, _seen, _previous = -1;
        private static float _next, _since, _observed;
        private static bool _counting, _done, _oldBounds;
        private static ushort _faultId;
        private static float _faultAt;
        private static Disc _disabled;
        private static int Slot(int index) => (index + 1) % 3;

        internal static void Tick(OnlineSession s, GameManager gm, float t)
        {
            if (_done || !s.WorldReady) return;
            bool host = s.Role == NetRole.Host;
            Disc gold = null;
            int count = DiscSync.GoldenVisible();
            foreach (var d in gm.activeDiscs)
            {
                if (!d || !d.IsGoldenDisc || !d.gameObject.activeInHierarchy) continue;
                gold = d;
                count++;
            }
            Player holder = null;
            foreach (var p in gm.players)
            {
                if (p.HasGoldenDisc != Player.HoldingGoldenDisc.IsHolding) continue;
                holder = p;
                count++;
            }
            if (count > _peak)
            {
                _peak = count;
                if (count > 1) Plugin.Log.LogError($"[金镖路径] 重复 数量={count} 秒={t:F2} 已拾取={_seen} 实物={gold != null} 影子={DiscSync.GoldenVisible()} 持有={holder?.playerID} 本地归属={gold?.DiscOwner?.playerID}");
            }
            int slot = holder ? (host ? holder.playerID : SlotMap.Unmirror(holder.playerID)) : -1;
            if (slot != _previous)
            {
                _previous = slot;
                _counting = false;
                if (holder) _observed = holder.goldenHoldTime;
            }
            if (holder && !_counting && holder.goldenHoldTime > _observed + 0.08f)
            {
                _counting = true;
                Plugin.Log.LogInfo($"[金镖接力] 次序={_seen} 槽={slot} 计时={holder.goldenHoldTime:F2}");
                if (slot != Slot(_seen)) Plugin.Log.LogError($"[金镖路径] 预期槽={Slot(_seen)} 实际槽={slot}");
                _seen++;
                _since = t;
            }
            if (_seen == Deaths.Length + Faults.Length + 2 && t > _since + 1f)
            {
                Plugin.Log.LogInfo($"[金镖路径] 完成 计时次数={_seen} 峰值={_peak} 最后持有={slot}");
                _done = true;
                return;
            }
            if (!host || t < _next || t < 2f) return;
            if (t - _since > 20f)
            {
                Plugin.Log.LogError($"[金镖路径] 超时 步骤={_index} 阶段={_phase} 持有={slot} 地面={gold != null} 移动={gold?.movement} 启用={gold?.enabled}");
                _done = true;
                return;
            }

            var who = gm.players.Find(p => p.playerID == Slot(_index));
            var lm = Singleton<LevelManager>.Instance;
            if (_phase == 1)
            {
                if (holder != who || !_counting || t < _since + 0.65f || _index > Deaths.Length + Faults.Length) return;
                if (_index < Deaths.Length)
                {
                    var death = Deaths[_index];
                    Plugin.Log.LogInfo($"[金镖路径] 步骤={_index} 持镖死亡={death}");
                    who.Die(death);
                    _index++;
                    _phase = 0;
                }
                else
                {
                    ScenarioCheck.Place(who, new Vector2(-12f, 0));
                    Physics2D.SyncTransforms();
                    who.GetDisarmed(Vector3.right);
                    ScenarioCheck.Place(who, new Vector2(-17f, 0));
                    Plugin.Log.LogInfo($"[金镖路径] 步骤={_index} 缴械={who.HasGoldenDisc}");
                    if (_index == Deaths.Length) { _index++; _phase = 0; }
                    else _phase = 2;
                }
                _next = t + 0.65f;
                return;
            }
            if (!gold || !gold.isActiveAndEnabled || gold.movement != Projectile.Movement.Dropped ||
                !gold.canBePickedUp || !gold.projectileCollider.enabled || !lm.IsInBounds(gold.transform.position)) return;
            if (_phase == 2)
            {
                int fault = _index - Deaths.Length - 1;
                _faultId = DiscSync.NetIdOfMapped(gold);
                _faultAt = Time.time;
                Plugin.Log.LogInfo($"[金镖路径] 步骤={_index} 地面={Faults[fault]} 编号={_faultId}");
                _oldBounds = lm.level.destroyDiscsOOB;
                switch (fault)
                {
                    case 0:
                        AccessTools.Method(typeof(Disc), "GetSquished").Invoke(gold, null);
                        break;
                    case 1:
                    case 2:
                        lm.level.destroyDiscsOOB = fault == 2;
                        ScenarioCheck.Place(gold, new Vector2(80, 0));
                        if (lm.IsInBounds(gold.transform.position)) Plugin.Log.LogError("[金镖路径] 未成功越界");
                        break;
                    case 3:
                        _disabled = gold;
                        gold.enabled = false;
                        break;
                    case 4:
                        gold.GetPickedUp();
                        gm.SpawnGoldenDisc();
                        var pending = (IEnumerator)AccessTools.Field(typeof(GameManager), "spawnGoldenDiscRoutine").GetValue(gm);
                        gm.StopCoroutine(pending);
                        break;
                }
                _next = t + (fault == 3 ? 3.2f : 0.7f);
                _index++;
                _phase = 3;
                return;
            }
            if (_phase == 3)
            {
                lm.level.destroyDiscsOOB = _oldBounds;
                ushort id = DiscSync.NetIdOfMapped(gold);
                float elapsed = Time.time - _faultAt;
                if (id == 0 || id == _faultId || _faultId == 0 || (_disabled && !_disabled.enabled))
                {
                    Plugin.Log.LogError($"[金镖路径] 补发异常 原编号={_faultId} 新编号={id} 原组件启用={_disabled?.enabled}");
                    _done = true;
                    return;
                }
                Plugin.Log.LogInfo($"[金镖路径] 补发步骤={_index - 1} 编号={id} 耗时={elapsed:F2} 越界销毁已还原={lm.level.destroyDiscsOOB == _oldBounds}");
                _phase = 0;
            }
            if (who.actorState != Actor.ActorState.Alive) return;
            ScenarioCheck.Place(who, gold.transform.position);
            Physics2D.SyncTransforms();
            _phase = 1;
        }
    }
}
