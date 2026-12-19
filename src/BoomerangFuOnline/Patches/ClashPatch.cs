using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    // 原版只让较大 ID 的出刀方画线，且会排除隔墙、掉落的镖和已格挡的碰撞。
    // 只记录本次碰撞类别，是否真的拼刀由后续 ImpactLine.Play 决定。
    [HarmonyPatch(typeof(Player), "OnMeleeColliderTriggered")]
    internal static class ClashPatch
    {
        private static ClashKind _contact;

        private static bool Prefix(Collider2D collider, out ClashKind __state)
        {
            __state = _contact;
            _contact = ClashKind.None;
            var s = Plugin.Instance?.Session;
            if (s?.Connected != true || !collider) return true;
            if (collider.CompareTag("MeleeCollider")) _contact = ClashKind.Melee;
            else if (collider.CompareTag("Disc") && collider.GetComponent<Disc>() is Disc disc)
                _contact = disc.aimPower >= 1f ? ClashKind.ChargedDisc : ClashKind.Disc;
            // Player 的重写会在 Actor 的客机保护前自行画线并顿帧。
            return _contact == ClashKind.None || s.Role != NetRole.Client;
        }

        private static void Finalizer(ClashKind __state) => _contact = __state;

        internal static void Capture(ImpactLine line, Color color)
        {
            var s = Plugin.Instance?.Session;
            if (_contact == ClashKind.None || s?.Role != NetRole.Host || !s.WorldReady) return;
            if (Runtime.ScenarioCheck.Clash) Plugin.Log.LogInfo($"[拼刀判定] 类别={_contact}");
            var gm = Singleton<GameManager>.Instance;
            if (gm.gameState != GameManager.GameState.Playing) return;
            bool freeze = _contact != ClashKind.Melee || gm.OpponentsLeftStandingNow() < 3;
            s.SendClash(_contact, line.transform.position, line.transform.eulerAngles.z, color, freeze);
            // 满蓄力原版接着调用 SlowMoEffect，重复调用会延长慢动作。
            if (_contact != ClashKind.ChargedDisc || !Singleton<SettingsManager>.Instance.GameOptions.enableSlowMo)
                Singleton<TimeKeeper>.Instance.SlowMoEffect(0.3f, forceSlowMo: true);
        }

        internal static void Play(ClashKind kind, Vector2 point, float angle, Color color, bool freeze)
        {
            var gm = Singleton<GameManager>.Instance;
            if (!gm || gm.gameState != GameManager.GameState.Playing) return;
            gm.impactLine.Spawn(point, Quaternion.AngleAxis(angle, Vector3.forward)).GetComponent<ImpactLine>().Play(color);
            if (Runtime.ScenarioCheck.Clash) Plugin.Log.LogInfo($"[拼刀判定] 类别={kind}");
            bool melee = kind == ClashKind.Melee;
            var clock = Singleton<TimeKeeper>.Instance;
            if (freeze) clock.FreezeFrame(melee ? 0.2f : 0.25f);
            clock.SlowMoEffect(0.3f, forceSlowMo: true);
            var audio = Singleton<AudioManager>.Instance;
            audio.PlaySting();
            audio.PlayOneShotAt(melee ? "event:/combat/block_melee" : "event:/combat/block_disc", point);
            bool charged = kind == ClashKind.ChargedDisc;
            Singleton<Camera3D>.Instance.Shake(charged ? 1f : 0.5f, melee ? 0.4f : charged ? 0.5f : 1f);
        }
    }

    [HarmonyPatch(typeof(ImpactLine), "Play")]
    internal static class ImpactLinePatch
    {
        private static void Postfix(ImpactLine __instance, Color startColor)
        {
            ClashPatch.Capture(__instance, startColor);
            if (Runtime.ScenarioCheck.Clash) Runtime.ClashScenario.Observe(__instance);
        }
    }
}
