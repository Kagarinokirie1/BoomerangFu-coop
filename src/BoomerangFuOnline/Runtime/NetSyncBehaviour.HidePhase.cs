using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    public sealed partial class NetSyncBehaviour
    {
        private static readonly AccessTools.FieldRef<GameManager, float> HideClock =
            AccessTools.FieldRefAccess<GameManager, float>("hideTimer");
        private static readonly AccessTools.FieldRef<GameManager, float> SeekClock =
            AccessTools.FieldRefAccess<GameManager, float>("seekTimer");
        private static readonly System.Reflection.MethodInfo Reveal = AccessTools.Method(typeof(GameManager), "HidersWin");
        private static readonly System.Reflection.PropertyInfo HideDuration = AccessTools.Property(typeof(GameManager), "HideDuration");

        internal static byte HideWinnerMask(GameManager gm)
        {
            if (!gm || Singleton<SettingsManager>.Instance.matchType != SettingsManager.MatchType.HideAndSeek) return 0;
            byte mask = 0;
            foreach (int id in gm.matchWinners)
                if (id >= 0 && id < SlotMap.MaxSlots) mask |= (byte)(1 << id);
            return mask;
        }

        private void RestoreHideWinners(GameManager gm)
        {
            gm.matchWinners.Clear();
            foreach (var player in gm.players)
                if ((Session.HideWinners & (1 << SlotMap.Unmirror(player.playerID))) != 0)
                    gm.matchWinners.Add(player.playerID);
        }

        private static void CaptureHidePhase(GameManager gm, WorldSnapshot snapshot)
        {
            if (gm.gameState != GameManager.GameState.Playing && gm.gameState != GameManager.GameState.TransitionIn) return;
            var seeker = gm.GetSeeker();
            if (!seeker) return;
            snapshot.HidePhase = (byte)(gm.IsInHidingPhase ? 1 : gm.IsInSeekingPhase ? 2 : 3);
            snapshot.SeekerSlot = (byte)seeker.playerID;
            snapshot.SeekAttempts = (byte)Mathf.Clamp(seeker.seekAttemptsRemaining, 0, 255);
            snapshot.PhaseSeconds = Mathf.Max(0f, gm.IsInHidingPhase ? HideClock(gm) : SeekClock(gm));
        }

        private void ApplyHidePhase()
        {
            var snap = Session.LatestSnapshot;
            if (!Session.WorldReady || snap == null || snap.HidePhase == 0 ||
                Singleton<SettingsManager>.Instance.matchType != SettingsManager.MatchType.HideAndSeek) return;
            var gm = Singleton<GameManager>.Instance;
            if (!gm || gm.gameState != GameManager.GameState.Playing) return;
            var seeker = gm.GetSeeker();
            if (!seeker || SlotMap.Unmirror(seeker.playerID) != snap.SeekerSlot) return;
            if (snap.HidePhase >= 2 && seeker.seekAttemptsRemaining != snap.SeekAttempts)
            {
                if (seeker.seekAttemptsRemaining > snap.SeekAttempts && gm.seekAttemptBar.gameObject.activeSelf)
                    gm.seekAttemptBar.PulseSeekBar();
                seeker.seekAttemptsRemaining = snap.SeekAttempts;
            }
            if (gm.IsInHidingPhase)
            {
                // 留出一次原版 Update，让它执行锁定伪装、揭开黑幕和搜索标题。
                if (snap.HidePhase >= 2) HideClock(gm) = (float)HideDuration.GetValue(gm) - 0.0001f;
                else HideClock(gm) = snap.PhaseSeconds;
                return;
            }
            if (!gm.IsInSeekingPhase) return;
            if (snap.HidePhase == 2) SeekClock(gm) = snap.PhaseSeconds;
            if (snap.HidePhase != 3) return;
            // 全部被抓走普通回合结束，只有幸存者才需要揭晓演出。
            bool survived = false;
            for (int i = 0; i < snap.PlayerCount; i++)
            {
                var frame = snap.Players[i];
                if (frame.Id != snap.SeekerSlot && frame.ActorState == (byte)Actor.ActorState.Alive)
                    survived = true;
            }
            if (!survived)
            {
                SeekClock(gm) = snap.PhaseSeconds;
                Singleton<UIManager>.Instance.HideSeekTimer();
                return;
            }
            Reveal.Invoke(gm, null);
            if (snap.SeekAttempts > 0 && gm.seekAttemptBar.gameObject.activeSelf) gm.seekAttemptBar.HideSeekAttemptBar();
        }
    }
}
