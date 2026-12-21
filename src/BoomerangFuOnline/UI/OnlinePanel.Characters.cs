using System.Collections.Generic;
using BoomerangFuOnline.Net;
using BoomerangFuOnline.Runtime;
using UnityEngine;

namespace BoomerangFuOnline.UI
{
    public sealed partial class OnlinePanel
    {
        private const int Columns = 6;
        private const float PickerWidth = 480f;
        private readonly List<CharacterType> _characters = new List<CharacterType>(24);
        private bool _pickerRequested, _pickerVisible;
        private NetRole _pickerRole;
        private int _pickerSeat;
        private Rect _pickerRect;

        private void OpenCharacterPicker(int local)
        {
            if (!CanChangeCharacter()) return;
            CharacterNames.FillGrid(_characters);
            OpenStep(PickerStep.Character, local, 94 + 48 * ((_characters.Count + Columns - 1) / Columns));
        }

        private void DrawCharacterPicker()
        {
            if (Event.current.type == EventType.KeyDown && Event.current.keyCode == KeyCode.Escape)
            {
                _pickerRequested = false;
                Event.current.Use();
            }
            float scale = Mathf.Min(_scale, Mathf.Min(Screen.width / (PickerWidth + 10f), Screen.height / (_pickerRect.height + 10f)));
            if (scale <= 0) return;
            GUI.matrix = Matrix4x4.Scale(new Vector3(scale, scale, 1f));
            _pickerRect.x = Mathf.Clamp(_pickerRect.x, 0, Screen.width / scale - _pickerRect.width);
            _pickerRect.y = Mathf.Clamp(_pickerRect.y, 0, Screen.height / scale - _pickerRect.height);
            CharacterPickerStyles.EnsureBuilt();
            // 回调可能刚把选角窗换成头饰窗，保留新窗口所需的行数。
            var step = _step;
            var rect = GUI.Window(0x0F02 + (int)step, _pickerRect, DrawCharacterGrid, GUIContent.none, CharacterPickerStyles.Window);
            if (step == _step) _pickerRect = rect;
        }

        private void DrawCharacterGrid(int id)
        {
            if (_step == PickerStep.Cpu) { DrawCpu(); return; }
            if (_step == PickerStep.Hat) { DrawHats(); return; }
            GUI.Label(new Rect(16, 8, 106, 36), "选择角色", CharacterPickerStyles.Title);
            GUI.Label(new Rect(122, 8, 244, 36), PickerPlayer() + "    " + CharacterNames.Get(QuickMatch.Characters[_pickerSeat]), CharacterPickerStyles.Current);
            if (GUI.Button(new Rect(396, 12, 68, 28), "返回", CharacterPickerStyles.Cell))
                _pickerRequested = false;

            int common = Session.CommonCharacters();
            bool enabled = GUI.enabled;
            for (int i = 0; i < _characters.Count; i++)
            {
                var type = _characters[i];
                var cell = new Rect(15 + 76 * (i % Columns), 52 + 48 * (i / Columns), 70, 42);
                var style = type == QuickMatch.Characters[_pickerSeat] ? CharacterPickerStyles.Selected : CharacterPickerStyles.Cell;
                bool allowed = OnlineSession.Allows(common, (int)type);
                GUI.enabled = enabled && allowed;
                if (GUI.Button(cell, CharacterNames.Get(type), style)) SelectCharacter(type);
                GUI.enabled = enabled;
            }
            GUI.Label(new Rect(16, _pickerRect.height - 38, 448, 28),
                "灰色角色尚未全员解锁。按 Esc 返回。", CharacterPickerStyles.Hint);
            GUI.DragWindow(new Rect(0, 0, 388, 46));
        }

        private void SelectCharacter(CharacterType type)
        {
            _pickerRequested = false;
            // 房主可能在客机选人期间进入比赛设置。松开鼠标时再检查一次。
            if (Session.Role != _pickerRole || !CanChangeCharacter()) return;
            if (!OnlineSession.Allows(Session.CommonCharacters(), (int)type)) return;
            if (QuickMatch.Characters[_pickerSeat] != type) QuickMatch.Hats[_pickerSeat] = HatType.None;
            QuickMatch.Characters[_pickerSeat] = type;
            OpenHats(_pickerSeat);
            if (Session.Role == NetRole.Client && Session.Connected)
                Session.SendLobbySelf((int)type, false, _pickerSeat);
            Plugin.Log.LogInfo($"[面板] 我的角色已更换为{CharacterNames.Get(type)}");
        }
    }
}
