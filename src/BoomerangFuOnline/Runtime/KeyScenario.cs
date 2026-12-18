using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 仅在同机隔离桌面演练时比较各进程的系统时间。Unity Mono 的计时起点可能因进程而异。
    [HarmonyPatch(typeof(PlayerInput), "Update")]
    internal static class KeyScenario
    {
        private static bool Prepare() => ScenarioCheck.Keys;
        private static readonly int[] Last = new int[SlotMap.MaxSlots];
        private static int _step, _previous;
        private static bool _done;

        internal static void Inject(OnlineSession s, PlayerInput input, float t)
        {
            if (s.Role != NetRole.Client || _done) return;
            int step = (int)(t / 1.1f);
            if (step == 1 && t < 1.25f)
                input.inputMove = -((Vector2)input.player.transform.position).normalized;
            if (step == 2 && t < 2.36f) input.inputWave = true;
            if (step == 6 && t < 7.05f) input.inputThrowHeld = true;
            if (step > _step)
            {
                _step = step;
                input.inputAttack = step == 3 || step == 4;
                input.inputDash = step == 5;
            }
            if (t >= 7.05f && _step == 6) { input.inputThrow = true; _step = 7; }
            Record("采样", SlotMap.MySlotInHostView, input, ref _previous);
        }

        [HarmonyPriority(Priority.Last)]
        private static void Prefix(PlayerInput __instance)
        {
            var s = Plugin.Instance?.Session;
            var p = __instance.player;
            if (_done || s == null || !s.Connected || !p || !s.WorldReady ||
                Singleton<GameManager>.Instance.gameState != GameManager.GameState.Playing) return;
            bool host = s.Role == NetRole.Host;
            if (host == (p.playerID == s.LocalPlayerId)) return;
            int slot = host ? p.playerID : SlotMap.MySlotInHostView;
            if (slot > 0 && slot < Last.Length)
                Record(host ? "房主" : "本地", slot, __instance, ref Last[slot]);
        }

        private static void Record(string phase, int slot, PlayerInput input, ref int previous)
        {
            int held = (input.inputMove.sqrMagnitude > 0.01f ? 1 : 0) |
                (input.inputWave ? 2 : 0) | (input.inputThrowHeld ? 4 : 0);
            int down = held & ~previous;
            previous = held;
            string key = input.inputAttack ? "挥刀" : input.inputDash ? "冲刺" : input.inputThrow ? "投掷" :
                (down & 4) != 0 ? "瞄准" : (down & 2) != 0 ? "招手" : (down & 1) != 0 ? "移动" : null;
            if (key == null || phase == "房主" && key == "投掷") return;
            Write(phase, slot, key);
        }

        internal static void Write(string phase, int slot, string key)
        {
            long us = System.DateTime.UtcNow.Ticks / 10;
            Plugin.Log.LogInfo($"[按键核对] 环节={phase} 槽={slot} 动作={key} 微秒={us} 帧={Time.frameCount}");
        }

        internal static void Tick(OnlineSession s, float t)
        {
            if (_done || t < 8.2f) return;
            _done = true;
            Plugin.Log.LogInfo($"[按键完成] 角色={s.Role}");
        }
    }
}
