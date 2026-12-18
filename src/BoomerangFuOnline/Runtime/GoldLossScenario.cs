using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 只在 goldloss 演练中向真实投掷的金镖挂引信，模拟旧版异常爆炸。
    internal static class GoldLossScenario
    {
        private static int _step, _peak, _flight, _recoveries;
        private static bool _hadGround, _done, _counted;
        private static float _next;

        internal static void Tick(OnlineSession s, GameManager gm, float t)
        {
            if (!s.WorldReady || _done) return;
            bool host = s.Role == NetRole.Host;
            Player Get(int slot) => gm.players.Find(p => p && p.playerID == (host ? slot : SlotMap.Mirror(slot)));
            var a = Get(1);
            var b = Get(2);
            int count = DiscSync.GoldenVisible();
            Disc gold = null;
            foreach (var d in gm.activeDiscs)
            {
                if (!d || !d.IsGoldenDisc || !d.gameObject.activeInHierarchy) continue;
                gold = d;
                count++;
            }
            if (t > 4 && a.HasGoldenDisc == Player.HoldingGoldenDisc.IsThrown && count == 1) _flight++;
            if (t > 5 && count == 1 && a.HasGoldenDisc != Player.HoldingGoldenDisc.IsThrown)
            {
                if (!_hadGround) _recoveries++;
                _hadGround = true;
            }
            else if (count == 0) _hadGround = false;
            foreach (var p in gm.players)
                if (p.HasGoldenDisc == Player.HoldingGoldenDisc.IsHolding) count++;
            if (count > 1 && count > _peak)
                Plugin.Log.LogInfo($"[金镖丢失核对] 超量 秒={t:F2} 本地={gold != null} 影子={DiscSync.GoldenVisible()} 甲={a.HasGoldenDisc} 乙={b.HasGoldenDisc}");
            _peak = Mathf.Max(_peak, count);
            if (b.HasGoldenDisc == Player.HoldingGoldenDisc.IsHolding && b.goldenHoldTime > 0.5f) _counted = true;
            if (t >= 19f)
            {
                _done = true;
                Plugin.Log.LogInfo($"[金镖丢失核对] 完成 步骤={_step} 峰值={_peak} 飞行={_flight} 地面={_recoveries} 重拾计时={_counted}");
                return;
            }
            if (!host || t < _next || t < 2) return;
            bool ready = gold && gold.canBePickedUp && gold.projectileCollider.enabled && gold.movement == Projectile.Movement.Dropped;
            if (_step == 0 && ready)
            {
                a.StartPowerup(PowerupType.ExplosiveDisc);
                ScenarioCheck.Place(a, gold.transform.position);
            }
            else if (_step == 1 && a.HasGoldenDisc == Player.HoldingGoldenDisc.IsHolding && t >= 3)
                ScenarioCheck.Place(a, new Vector2(-12, 0));
            else if (_step == 2 && gold && a.HasGoldenDisc == Player.HoldingGoldenDisc.IsThrown)
            {
                var fuse = gold.grenadeInstance;
                Plugin.Log.LogInfo($"[金镖丢失核对] 爆炸技能={a.activePowerup.HasPowerup(PowerupType.ExplosiveDisc)} 投掷技能={gold.discPowerup} 原引信={fuse.gameObject.activeSelf}");
                fuse.parentDisc = gold;
                fuse.discOwner = a;
                fuse.gameObject.SetActive(true);
                fuse.explosiveTimer = 0.18f;
            }
            else if (_step == 3 && ready && a.actorState == Actor.ActorState.Alive && t >= 6)
            {
                a.StartPowerup(PowerupType.ExplosiveDisc);
                ScenarioCheck.Place(a, gold.transform.position);
            }
            else if (_step == 4 && a.HasGoldenDisc == Player.HoldingGoldenDisc.IsHolding)
            {
                a.Die(Actor.DeathType.explosion);
                foreach (var d in gm.activeDiscs)
                    if (d && d.IsGoldenDisc) Plugin.Log.LogInfo($"[金镖丢失核对] 爆炸死亡掉落技能={d.discPowerup}");
            }
            else if (_step == 5 && ready && t >= 9)
            {
                Plugin.Log.LogInfo("[金镖丢失核对] 注入落地后无法拾取");
                gold.projectileCollider.enabled = false;
            }
            else if (_step == 6 && ready && t >= 12)
                ScenarioCheck.Place(b, gold.transform.position);
            else return;
            Physics2D.SyncTransforms();
            _step++;
            _next = t + 0.5f;
            Plugin.Log.LogInfo($"[金镖丢失核对] 步骤={_step} 秒={t:F2}");
        }
    }
}
