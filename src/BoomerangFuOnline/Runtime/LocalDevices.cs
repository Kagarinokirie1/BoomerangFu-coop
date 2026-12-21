using System.Collections.Generic;
using BoomerangFuOnline.Net;
using Rewired;
using UnityEngine;
using Device = UILobbyPlayer.InputDevice;

namespace BoomerangFuOnline.Runtime
{
    // 使用原版分配给各 Rewired 玩家的一只手柄，或空闲玩家的键盘映射。
    // 装置标识留在本机。手柄拔出后保留选择，禁止自动占用其他人的控制器。
    internal static class LocalDevices
    {
        private struct Source
        {
            internal int Key;
            internal Device Type;
            internal Rewired.Player Player;
            internal string Label;
        }

        private static readonly int[] Selected = new int[SlotMap.MaxSlots];
        private static readonly List<Source> Sources = new List<Source>();
        private static readonly Dictionary<Rewired.Player, bool> Keyboards = new Dictionary<Rewired.Player, bool>();
        private static readonly Dictionary<ControllerMap, bool> Maps = new Dictionary<ControllerMap, bool>();
        private static float _next;
        private static bool _online, _logged;
        private const int Keyboard = -1, KeyboardTwo = -2;

        private static bool Resolve(int index, out Source source)
        {
            foreach (var item in Sources)
                if (Selected[index] == item.Key) { source = item; return true; }
            source = default;
            return false;
        }

        internal static string Label(int index) => Resolve(index, out var src) ? src.Label : "未连接 · 改绑";
        internal static bool Available(int index) => Resolve(index, out _);

        private static int Next(int index, int count)
        {
            int start = 0;
            for (int i = 0; i < Sources.Count; i++)
                if (Sources[i].Key == Selected[index]) start = i + 1;
            for (int i = 0; i < Sources.Count; i++)
            {
                var key = Sources[(start + i) % Sources.Count].Key;
                if (System.Array.IndexOf(Selected, key, 0, count) < 0) return key;
            }
            return 0;
        }

        internal static bool CanAdd(int count) => count < SlotMap.MaxSlots - 1 && Next(count, count) != 0;

        internal static void Cycle(OnlineSession session, int index)
        {
            int key = Next(index, session.LocalCount);
            if (key == 0)
            {
                if (index >= session.LocalCount || session.LocalCount < 2 || !Available(index)) return;
                int other = (index + 1) % session.LocalCount;
                if (!Available(other)) return;
                key = Selected[other];
                Selected[other] = Selected[index];
            }
            if (index == session.LocalCount && !session.SetLocalCount(index + 1)) return;
            Selected[index] = key;
            Refresh(session, true);
        }

        internal static void Remove(OnlineSession session, int index)
        {
            if (!session.SetLocalCount(session.LocalCount - 1)) return;
            for (int i = index; i < session.LocalCount; i++)
            {
                Selected[i] = Selected[i + 1];
                QuickMatch.Characters[i] = QuickMatch.Characters[i + 1];
                QuickMatch.Hats[i] = QuickMatch.Hats[i + 1];
            }
            Selected[session.LocalCount] = 0;
            QuickMatch.Hats[session.LocalCount] = HatType.None;
        }

        // 金镖双人专项在无手柄时复用真实键盘分配，只在输入采样阶段屏蔽外部按键。
        private static bool TestKeyboards => ScenarioCheck.GoldVisual &&
            ReInput.controllers.joystickCount == 0 && Plugin.Instance.Session.LocalCount <= 2;

        // 仅隔离桌面的双人金镖演练模拟两套映射，不写原版选项。
        private static bool SplitKeyboard => Singleton<SettingsManager>.Instance.GameOptions.secondKeyboardAllowed ||
            (TestKeyboards && Plugin.Instance.Session.LocalCount == 2);

        private static void Scan()
        {
            Sources.Clear();
            int keys = 0;
            var options = Singleton<SettingsManager>.Instance.GameOptions;
            foreach (var player in ReInput.players.Players)
            {
                var input = player.controllers;
                if (Patches.SilentTestPatch.Enabled)
                {
                    if (!_logged)
                    {
                        int layouts = 0;
                        foreach (var map in input.maps.GetMaps(ControllerType.Keyboard, 0))
                            if (map.categoryId == SettingsManager.Rewired_MapID_Keyboard_One ||
                                map.categoryId == SettingsManager.Rewired_MapID_Keyboard_Two) layouts++;
                        Plugin.Log.LogInfo($"[设备扫描] Rewired={player.id} 手柄={input.joystickCount} 键盘={input.hasKeyboard} 键盘映射={layouts} 允许双键盘={options.secondKeyboardAllowed} 演练分键={SplitKeyboard}");
                    }
                    if (!TestKeyboards)
                    {
                        Sources.Add(new Source { Key = player.id + 1, Player = player, Label = "模拟" + player.id });
                        continue;
                    }
                }
                if (input.joystickCount == 1)
                {
                    var pad = input.Joysticks[0];
                    Sources.Add(new Source { Key = pad.id + 1, Player = player, Type = Device.Joystick,
                        Label = $"手柄 {pad.id + 1}" });
                }
                else if (input.joystickCount == 0 && keys < (SplitKeyboard ? 2 : 1))
                {
                    int category = keys == 0 ? SettingsManager.Rewired_MapID_Keyboard_One : SettingsManager.Rewired_MapID_Keyboard_Two;
                    foreach (var map in input.maps.GetMaps(ControllerType.Keyboard, 0))
                    {
                        if (map.categoryId != category) continue;
                        Sources.Add(new Source { Key = keys == 0 ? Keyboard : KeyboardTwo, Player = player,
                            Type = keys == 0 ? Device.Keyboard : Device.KeyboardTwo, Label = "键盘 " + (keys + 1) });
                        keys++;
                        break;
                    }
                }
            }
        }

        private static void Restore()
        {
            foreach (var pair in Keyboards) pair.Key.controllers.hasKeyboard = pair.Value;
            foreach (var pair in Maps) pair.Key.enabled = pair.Value;
            Keyboards.Clear();
            Maps.Clear();
        }

        private static void Configure(Source source)
        {
            if (Patches.SilentTestPatch.Enabled && !TestKeyboards) return;
            var player = source.Player;
            var input = player.controllers;
            if (!Keyboards.ContainsKey(player)) Keyboards.Add(player, input.hasKeyboard);
            input.hasKeyboard = source.Type != Device.Joystick;
            if (!input.hasKeyboard) return;
            bool split = SplitKeyboard;
            foreach (var map in input.maps.GetMaps(ControllerType.Keyboard, 0))
            {
                bool first = map.categoryId == SettingsManager.Rewired_MapID_Keyboard_One;
                if (!first && map.categoryId != SettingsManager.Rewired_MapID_Keyboard_Two) continue;
                if (!Maps.ContainsKey(map)) Maps.Add(map, map.enabled);
                map.enabled = !split || first == (source.Type == Device.Keyboard);
            }
        }

        internal static void Refresh(OnlineSession session, bool force = false)
        {
            if (!ReInput.isReady || !Singleton<SettingsManager>.Instance ||
                Singleton<SettingsManager>.Instance.GameOptions == null) return;
            bool online = session.Role != NetRole.None;
            if (!force && _online == online && Time.realtimeSinceStartup < _next) return;
            _next = Time.realtimeSinceStartup + 0.25f;
            if (_online && (!online || force)) Restore();
            _online = online;
            Scan();
            _logged = true;
            for (int i = 0; i < session.LocalCount; i++)
            {
                if (Selected[i] == 0) Selected[i] = Next(i, session.LocalCount);
                if (online && Resolve(i, out var src)) Configure(src);
            }
            if (!online) return;
            var gm = Singleton<GameManager>.Instance;
            if (!gm || gm.players == null) return;
            foreach (var p in gm.players)
                if (p && session.IsLocal(p.playerID) && p.playerType == PlayerType.Human)
                    Bind(p);
        }

        internal static void Prepare(UILobbyPlayer slot)
        {
            if (!Resolve(slot.playerID, out var source)) return;
            Configure(source);
            slot.rewiredPlayer = source.Player;
            slot.inputDevice = source.Type;
        }

        internal static void Bind(Player player)
        {
            var controller = player.GetComponent<RewiredController>();
            if (!controller) return;
            bool found = Resolve(player.playerID, out var source);
            if (found && controller.rewiredPlayer != source.Player) controller.rewiredID = source.Player.id;
            if (controller.enabled != found) controller.enabled = found;
            if (!found && player.playerInput)
            {
                var input = player.playerInput;
                input.inputMove = Vector2.zero;
                input.inputDash = input.inputAttack = input.inputThrow = input.inputThrowHeld = input.inputWave = false;
                if (player.IsAiming) player.StopAiming();
            }
        }
    }
}
