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
        private static string _sample;
        private static readonly System.Collections.Generic.Queue<ushort> Awaiting =
            new System.Collections.Generic.Queue<ushort>();

        private static void Watch(OnlineSession s)
        {
            if (s.Role == NetRole.Host)
            {
                s.InputQueued = (slot, seq, depth) =>
                    Plugin.Log.LogInfo($"[按键入队] 槽={slot} 序号={seq} 深度={depth} 微秒={System.DateTime.UtcNow.Ticks / 10}");
                return;
            }
            int local = SlotMap.MySlotInHostView;
            s.InputSent = seq =>
            {
                if (_sample == null) return;
                Plugin.Log.LogInfo($"[按键发出] 槽={local} 序号={seq} 动作={_sample} 微秒={System.DateTime.UtcNow.Ticks / 10}");
                Awaiting.Enqueue(seq);
                _sample = null;
            };
            s.SnapshotReceived = snapshot =>
            {
                for (int i = 0; i < snapshot.PlayerCount && Awaiting.Count > 0; i++)
                {
                    var p = snapshot.Players[i];
                    if (p.Id != local) continue;
                    while (Awaiting.Count > 0 && (short)(p.InputAck - Awaiting.Peek()) >= 0)
                        Plugin.Log.LogInfo($"[按键确认] 槽={local} 序号={Awaiting.Dequeue()} 确认={p.InputAck} 微秒={System.DateTime.UtcNow.Ticks / 10}");
                }
            };
        }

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
            if (phase == "采样") _sample = key;
            Write(phase, slot, key);
        }

        internal static void Write(string phase, int slot, string key)
        {
            long us = System.DateTime.UtcNow.Ticks / 10;
            Plugin.Log.LogInfo($"[按键核对] 环节={phase} 槽={slot} 动作={key} 微秒={us} 帧={Time.frameCount}");
        }

        internal static void Tick(OnlineSession s, float t)
        {
            if (!_done && s.InputSent == null && s.InputQueued == null) Watch(s);
            if (_done || t < 8.2f) return;
            s.InputQueued = null;
            s.InputSent = null;
            s.SnapshotReceived = null;
            _done = true;
            Plugin.Log.LogInfo($"[按键完成] 角色={s.Role}");
        }
    }
}
