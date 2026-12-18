using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 两端分别通过正常输入打双持连击，记录原版真正启动的拖尾和代理碰撞开关。
    internal static class DualScenario
    {
        private static int _sent;
        private static bool _given, _finished;
        private static readonly int[] Hands = new int[3];
        private static readonly int[] Hits = new int[3];

        internal static void Inject(PlayerInput input, OnlineSession s, float time)
        {
            if (s.Role != NetRole.Client || _sent >= 2) return;
            if (time < 3f + 0.36f * _sent) return;
            input.inputMove = -((Vector2)input.player.transform.position).normalized;
            input.inputAttack = true;
            _sent++;
        }

        internal static void Tick(OnlineSession s, GameManager gm, float t)
        {
            if (s.Role == NetRole.Host && !_given && t >= 0.7f)
            {
                foreach (var p in gm.players) if (p.playerID != 0) p.StartPowerup(PowerupType.ExtraDisc);
                _given = true;
            }
            if (t < 2f || _finished) return;
            int self = s.Role == NetRole.Host ? 0 : SlotMap.MySlotInHostView;
            foreach (var p in gm.players)
            {
                int slot = s.Role == NetRole.Host ? p.playerID : SlotMap.Unmirror(p.playerID);
                if (slot < 1 || slot > 2) continue;
                if (self != 0 && slot != self && p.meleeCollider && p.meleeCollider.enabled) Hits[slot]++;
                int hand = p.meleeTrailLeft.isPlaying ? 1 : 0;
                if (p.meleeTrailRight.isPlaying) hand |= 2;
                if ((hand & ~Hands[slot]) != 0)
                    Plugin.Log.LogInfo($"[连击拖尾] 槽={slot} 秒={t:F2} 新增={hand & ~Hands[slot]} 双持={p.HasDiscs}");
                Hands[slot] |= hand;
            }
            if (t < 5.5f) return;
            _finished = true;
            Plugin.Log.LogInfo($"[连击结果] 观察槽={self} 槽1={Hands[1]} 槽2={Hands[2]} 代理碰撞帧={Hits[1]+Hits[2]}");
        }
    }
}