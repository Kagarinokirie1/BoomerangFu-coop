using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    internal static class GoldenRecovery
    {
        private static int _generation, _round;
        private static float _missingSince, _nativeDelay;
        private static int _searchUntil;
        private static bool _exploded;
        private static Disc _blocked;

        private static void Reset(OnlineSession s)
        {
            _generation = s.Generation;
            _round = s.LoadedRound;
            _nativeDelay = _missingSince = -1;
            _searchUntil = 0;
            _exploded = false;
            _blocked = null;
        }

        internal static void Exploded(OnlineSession s)
        {
            if (_generation != s.Generation || _round != s.LoadedRound) Reset(s);
            // 等原版从 activeDiscs 移除，再统一检查持有人和其他金镖。
            _exploded = true;
        }

        private static bool Unusable(Disc d)
        {
            if (!d.isActiveAndEnabled || d.movement == Projectile.Movement.Squished) return true;
            if (d.movement != Projectile.Movement.Dropped) return false;
            if (!d.canBePickedUp || !d.projectileCollider || !d.projectileCollider.isActiveAndEnabled) return true;
            return !Singleton<LevelManager>.Instance.IsInBounds(d.transform.position) || d.IsDroppedInHazard();
        }

        internal static void Scheduled(OnlineSession s, float delay)
        {
            Reset(s);
            _nativeDelay = Time.time + delay;
        }

        internal static void Tick(OnlineSession s, GameManager gm)
        {
            if (!s.WorldReady || Singleton<SettingsManager>.Instance.matchType != SettingsManager.MatchType.GoldenDisc) return;
            if (_generation != s.Generation || _round != s.LoadedRound) Reset(s);
            foreach (var p in gm.players)
            {
                if (p && p.actorState != Actor.ActorState.Dead && p.HasGoldenDisc == Player.HoldingGoldenDisc.IsHolding)
                {
                    Reset(s);
                    return;
                }
            }
            Disc blocked = null;
            foreach (var d in gm.activeDiscs)
            {
                if (!d || !d.IsGoldenDisc || !d.gameObject.activeInHierarchy) continue;
                if (Unusable(d))
                {
                    blocked = d;
                    continue;
                }
                Reset(s);
                return;
            }

            // 原版延时结束后最多再用 180 帧找落点，避免打断找点或连续重启生成协程。
            if (_nativeDelay >= 0)
            {
                if (Time.time < _nativeDelay) return;
                _nativeDelay = -1;
                _searchUntil = Time.frameCount + 182;
            }
            if (Time.frameCount <= _searchUntil) return;
            if (_blocked != blocked)
            {
                _blocked = blocked;
                _missingSince = -1;
            }
            if (_missingSince < 0) _missingSince = Time.time;
            // 原版落地后有两秒越界计时，优先等它处理。确认爆炸且场上已空则直接补发。
            float wait = blocked ? 2.5f : _exploded ? 0f : 1.5f;
            if (Time.time - _missingSince < wait) return;
            if (blocked)
            {
                blocked.GetPickedUp();
                // 回收到池后再恢复脚本，避免下次取到这个实例时跳过 OnEnable。
                if (blocked && !blocked.gameObject.activeInHierarchy && !blocked.enabled)
                    blocked.enabled = true;
            }
            foreach (var p in gm.players)
            {
                if (!p || p.HasGoldenDisc != Player.HoldingGoldenDisc.IsThrown) continue;
                p.thrownGoldenDisc = null;
                p.HasGoldenDisc = Player.HoldingGoldenDisc.IsDropped;
            }
            string reason = blocked != null ? "落地失效" : _exploded ? "爆炸销毁" : "场上缺镖";
            Plugin.Log.LogWarning($"[金镖恢复] 回合={s.LoadedRound} 原因={reason} 重新选点");
            gm.SpawnGoldenDisc(_exploded ? 0.4f : 0f);
        }
    }
}
