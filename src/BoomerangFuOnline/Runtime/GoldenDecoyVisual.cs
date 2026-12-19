using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 分身只借用角色的手持颜色和手部粒子，不创建 Disc，也不进入计时、拾取和计分流程。
    internal sealed class GoldenDecoyVisual : MonoBehaviour
    {
        private Decoy _decoy;
        private Transform _glow;
        internal bool Lit => _glow && _glow.gameObject.activeInHierarchy;

        internal static void Attach(Decoy decoy)
        {
            if (!decoy || Singleton<SettingsManager>.Instance.matchType != SettingsManager.MatchType.GoldenDisc) return;
            var effect = decoy.GetComponent<GoldenDecoyVisual>() ?? decoy.gameObject.AddComponent<GoldenDecoyVisual>();
            effect._decoy = decoy;
            effect.LateUpdate();
        }

        private void LateUpdate()
        {
            if (!_decoy) return;
            var owner = _decoy.owner;
            var ch = _decoy.character;
            bool held = owner && owner.goldenDiscPFX && ch && ch.rightDisc && _decoy.actorState != Actor.ActorState.Dead &&
                owner.HasGoldenDisc == Player.HoldingGoldenDisc.IsHolding && _decoy.HasDiscs > 0 &&
                Plugin.Instance?.Session?.Connected == true;
            if (ch && ch.IsHoldingGoldenDisc != held) ch.IsHoldingGoldenDisc = held;
            if (held && !_glow)
            {
                _glow = Instantiate(owner.goldenDiscPFX, _decoy.transform, false);
                _glow.name = "GoldenDecoyHand";
            }
            if (!_glow) return;
            if (held) _glow.SetPositionAndRotation(ch.rightDisc.transform.position, owner.goldenDiscPFX.rotation);
            bool visible = held && ch.IsVisible && ch.rightDisc.activeInHierarchy;
            if (_glow.gameObject.activeSelf != visible) _glow.gameObject.SetActive(visible);
        }

        private void OnDisable()
        {
            if (_glow) _glow.gameObject.SetActive(false);
            _decoy = null;
        }
    }
}
