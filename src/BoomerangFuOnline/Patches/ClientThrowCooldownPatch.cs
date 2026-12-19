using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// v8.2（2.11.4）：客机投掷的最小间隔 —— 模拟原版"接回镖后必须松手才能再扔"。
    ///
    /// 为什么要显式加：客机本机的投掷走远程输入这条路，原版那套 `inputThrowIsBlocked`
    /// （Player.StopAiming → PlayerInput.cs:140 才解锁）不一定按原版节奏生效。
    /// 贴墙扔时镖当帧回到手上，没有闸门的话按住不放就能一颗接一颗地刷。
    ///
    /// 0.35 秒取自原版投掷节奏：`throwDuration = 0.45f`（Disc.cs:881），
    /// 出手到镖离手再回来最短也要这么久，正常连续投掷完全不受影响。
    /// </summary>
    [HarmonyPatch(typeof(Player), "ThrowDisc")]
    internal static class ClientThrowCooldownPatch
    {
        private const float MinInterval = 0.35f;

        private static readonly float[] _lastAt = new float[SlotMap.MaxSlots];
        private static int _diag;

        private static bool Prefix(Player __instance)
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
            {
                return true;
            }
            if (plugin.Session.Role != NetRole.Client || __instance == null)
            {
                return true;
            }
            if (!plugin.Session.IsLocal(__instance.playerID))
            {
                return true;
            }
            float now = Time.realtimeSinceStartup;
            if (now - _lastAt[__instance.playerID] < MinInterval)
            {
                if (_diag++ < 10)
                {
                    Plugin.Log.LogInfo(
                        "[投掷闸门] 距上次投掷 " + ((now - _lastAt[__instance.playerID]) * 1000f).ToString("F0") + "ms 太近，这一下不算");
                }
                return false;
            }
            _lastAt[__instance.playerID] = now;
            return true;
        }
    }
}
