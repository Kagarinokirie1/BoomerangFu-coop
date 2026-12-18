using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    public sealed partial class NetSyncBehaviour
    {
        // 每位玩家采样原版计时器。缩放到 1/40 秒，覆盖完整 6 秒。
        private static readonly System.Reflection.FieldInfo ReverseTime = AccessTools.Field(typeof(Player), "powerupTimer");
        private static readonly System.Reflection.FieldInfo ReverseRunning = AccessTools.Field(typeof(Player), "isPowerupTimerOn");

        private static byte ReverseClock(Player p)
        {
            if ((p.activePowerup & PowerupType.ReverseInputs) == 0 || ReverseTime == null) return 0;
            return (byte)Mathf.Clamp(Mathf.CeilToInt((float)ReverseTime.GetValue(p) * 40f), 1, 255);
        }

        private static void ApplyReverseClock(Player p, PlayerState sample)
        {
            if (ReverseTime == null || ReverseRunning == null) return;
            bool on = (bool)ReverseRunning.GetValue(p);
            if (sample.ReverseTicks == 0)
            {
                if (on) ReverseTime.SetValue(p, 0f);
                return;
            }
            float want = sample.ReverseTicks / 40f;
            float current = (float)ReverseTime.GetValue(p);
            if (!on || want > current + 0.5f)
                StartPowerupKeepHistory(p, PowerupType.ReverseInputs);
            if (!on || Mathf.Abs(current - want) > 0.1f || current < 0.04f)
                ReverseTime.SetValue(p, want);
        }
    }
}
