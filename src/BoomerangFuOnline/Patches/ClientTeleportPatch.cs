using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    [HarmonyPatch(typeof(Player), "Dash")]
    internal static class ClientTeleportPatch
    {
        internal static float TrackUntil, TrackNextAt, SuppressDashUntil, FireBlockUntil;
        internal static Vector2 FireBlockCenter;
        private static float _lastTeleportAt;

        // 只消费本机这次按键。收到主机确认前不改位置、灭火、生成分身或累计瞬移次数。
        private static bool Prefix(Player __instance, ref bool __result)
        {
            var s = Plugin.Instance?.Session;
            if (s?.Role != NetRole.Client || !s.Connected || !s.WorldReady || __instance == null ||
                __instance.playerID != s.LocalPlayerId ||
                !__instance.activePowerup.HasPowerup(PowerupType.TeleportDisc)) return true;
            if (Time.realtimeSinceStartup - _lastTeleportAt < 0.15f)
            {
                __result = true;
                return false;
            }
            ushort id = 0;
            int count = 0;
            // 与房主 OnPeerTeleport 一致。原版金镖单独存放，不能消耗这次普通冲刺。
            const int excluded = 1 | 2 | 8; // 迷你镖、金镖、钻墙中的镖
            for (int i = 0; i < s.PeerDiscCount; i++)
            {
                var st = s.PeerDiscs[i];
                if (st.NetId == 0 || (st.Visible & 1) == 0 || st.OwnerId != SlotMap.MySlotInHostView ||
                    (st.Flags & excluded) != 0 || __instance.IsPositionOverHazard(new Vector2(st.X, st.Y))) continue;
                if (Random.Range(0, ++count) == 0) id = st.NetId;
            }
            if (id == 0 || !s.SendClientTeleport(id)) return true;
            _lastTeleportAt = Time.realtimeSinceStartup;
            SuppressDashUntil = _lastTeleportAt + 0.3f;
            var input = __instance.playerInput;
            if (input != null && input.inputThrowHeld)
            {
                input.inputThrowIsBlocked = true;
                input.inputThrowHeld = false;
            }
            Plugin.Log.LogInfo($"[瞬移请求] 槽={SlotMap.MySlotInHostView} 镖={id}");
            __result = true;
            return false;
        }
    }
}
