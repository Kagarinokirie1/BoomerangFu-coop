using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    internal static partial class DiscSync
    {
        private static int _goldSample;
        private static float _goldStart;
        private static GameObject _observedRing;
        private static bool _pickedUp, _created;
        private static float _decoyAt;

        internal static void ObserveGolden(GameManager gm, float t)
        {
            if (_pickedUp) return;
            if (_goldSample >= 20)
            {
                if (t < _goldStart + 8f) return;
                if (Plugin.Instance.Session.Role == Net.NetRole.Host)
                    foreach (var d in gm.activeDiscs)
                        if (d && d.IsGoldenDisc && d.canBePickedUp)
                        {
                            var guest = gm.players.Find(player => player.playerID == Plugin.Instance.Session.LocalCount);
                            ScenarioCheck.Place(guest, d.transform.position);
                            Physics2D.SyncTransforms();
                            return;
                        }
                foreach (var p in gm.players)
                    if (p && p.HasGoldenDisc == Player.HoldingGoldenDisc.IsHolding &&
                        p.goldenHoldTime > 0.3f && GoldenVisible() == 0 &&
                        (!_observedRing || !_observedRing.activeInHierarchy))
                    {
                        if (!_created && Plugin.Instance.Session.Role == Net.NetRole.Host)
                        {
                            _created = true;
                            gm.CreateDecoy(p);
                        }
                        var copy = gm.activeDecoys.Find(x => x && x.owner == p && x.gameObject.activeInHierarchy);
                        if (!copy || !copy.character.IsHoldingGoldenDisc || copy.GetComponent<GoldenDecoyVisual>()?.Lit != true) return;
                        if (_decoyAt == 0) _decoyAt = t;
                        if (t < _decoyAt + 0.5f) return;
                        _pickedUp = true;
                        VoyageScenario.Capture("gold-picked");
                        Plugin.Log.LogInfo($"[诱饵外观] 主人槽={Net.SlotMap.Unmirror(p.playerID)} 手持金色=True 手部发光=True 地面实镖={gm.activeDiscs.FindAll(x => x && x.IsGoldenDisc).Count}");
                        Plugin.Log.LogInfo("[金镖外观] 完成 拾取计时已开始 地面光圈已关闭");
                        break;
                    }
                return;
            }
            foreach (var d in gm.activeDiscs)
                if (d && d.IsGoldenDisc && d.gameObject.activeInHierarchy)
                    SampleGolden(d.gameObject, d.discRenderer, d.goldenDiscPFX, d.goldenDiscSpawnPFX, t);
            foreach (var sh in _shadows.Values)
                if ((sh.Flags & 2) != 0 && sh.Go && sh.Go.activeInHierarchy)
                    SampleGolden(sh.Go, sh.Main, sh.GoldenPfx, sh.GoldenSpawnPfx, t);
        }

        private static void SampleGolden(GameObject go, Renderer main, GameObject glow, GameObject ring, float t)
        {
            if (_goldSample == 0) _goldStart = t;
            if (t < _goldStart + 0.4f * _goldSample) return;
            _goldSample++;
            string parts = "";
            if (ring)
                foreach (var ps in ring.GetComponentsInChildren<ParticleSystem>(true))
                    parts += $" {ps.name}={ps.particleCount}/{ps.isPlaying}/{ps.main.loop}/{ps.main.duration:F2}/{ps.time:F2}";
            Plugin.Log.LogInfo($"[金镖外观] 帧={_goldSample} 位置={go.transform.position:F3} 本体={main.transform.position:F3} 材质={main.sharedMaterial.name} 发光={glow && glow.activeInHierarchy} 光圈={ring && ring.activeInHierarchy}{parts}");
            VoyageScenario.Capture($"gold-{_goldSample:D2}");
            _observedRing = ring;
        }
    }
}
