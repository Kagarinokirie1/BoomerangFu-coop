using System;
using System.Collections.Generic;
using BoomerangFuOnline.Net;
using BoomerangFuOnline.Runtime;
using UnityEngine;

namespace BoomerangFuOnline.UI
{
    public sealed partial class OnlinePanel
    {
        private enum PickerStep { Character, Hat, Cpu }
        private PickerStep _step;
        private readonly List<HatType> _hats = new List<HatType>();
        private CharacterType _hatCharacter;
        private int _progressHats;
        private int _hatCharacters;
        private uint _pickerRoster;
        private static readonly string[] HatNames =
        {
            "不佩戴", "王冠", "厨师帽", "蝴蝶结", "竹帽", "眼镜", "鹿角", "飞行墨镜",
            "猫耳", "光环", "安全帽", "呼吸管", "平顶草帽", "礼帽", "女巫帽", "巫师帽",
            "派对帽", "鸟巢", "菲斯帽", "花朵", "叉子", "学士帽", "笠帽", "罗马盔",
            "平底锅", "墨西哥帽", "维京盔", "蓝头盔", "粉头盔", "绿棒球帽", "蓝棒球帽",
            "船长帽", "海盗帽", "针织帽", "柠檬", "樱桃", "犄角", "蝙蝠翅膀"
        };

        private static string HatName(int hat) =>
            hat >= 0 && hat < HatNames.Length ? HatNames[hat] : HatNames[0];

        private string PickerPlayer() => Session.HostCpu(_pickerSeat)
            ? $"P{_pickerSeat + 1} CPU" : $"本机 {_pickerSeat + 1}";

        private void OpenStep(PickerStep step, int local, float height)
        {
            GUI.FocusControl(null);
            _step = step;
            _pickerRole = Session.Role;
            _pickerRoster = Session.RosterVersion;
            _pickerSeat = local;
            _pickerRequested = true;
            _pickerRect = new Rect(_window.x, _window.y, PickerWidth, height);
        }

        private void OpenHats(int local)
        {
            _hatCharacter = QuickMatch.Characters[local];
            _hatCharacters = Session.CommonCharacters();
            bool cpu = Session.HostCpu(local);
            _progressHats = QuickMatch.ListHats(_hatCharacter, _hats, cpu);
            if (!_hats.Contains(QuickMatch.Hats[local])) QuickMatch.Hats[local] = HatType.None;
            Plugin.Log.LogInfo(cpu ? $"[头饰] 人机角色={_hatCharacter} 可佩戴={_hats.Count - 1}" :
                $"[头饰] 本机角色={_hatCharacter} 进度={_progressHats} DLC={_hats.Count - 1 - _progressHats}");
            OpenStep(PickerStep.Hat, local, 94 + 48 * ((_hats.Count + 4) / 5));
        }

        private void DrawHats()
        {
            if (QuickMatch.Characters[_pickerSeat] != _hatCharacter ||
                !OnlineSession.Allows(Session.CommonCharacters(), (int)_hatCharacter))
            {
                _pickerRequested = false;
                return;
            }
            GUI.Label(new Rect(16, 8, 106, 36), "选择头饰", CharacterPickerStyles.Title);
            GUI.Label(new Rect(122, 8, 240, 36), PickerPlayer() + "    " +
                CharacterNames.Get(_hatCharacter), CharacterPickerStyles.Current);
            if (GUI.Button(new Rect(382, 12, 82, 28), "重选角色", CharacterPickerStyles.Cell))
            {
                OpenCharacterPicker(_pickerSeat);
                return;
            }
            bool cpu = Session.HostCpu(_pickerSeat);
            for (int i = 0; i < _hats.Count; i++)
            {
                HatType hat = _hats[i];
                var style = hat == QuickMatch.Hats[_pickerSeat] ? CharacterPickerStyles.Selected : CharacterPickerStyles.Cell;
                string label = HatName((int)hat);
                if (!cpu && hat != HatType.None) label += i <= _progressHats ? "\n进度" : "\nDLC";
                if (!GUI.Button(new Rect(15 + i % 5 * 91, 52 + i / 5 * 48, 86, 42), label, style)) continue;
                if (Session.Role != _pickerRole || !CanChangeCharacter() ||
                    !QuickMatch.CanPickHat(_hatCharacter, hat, cpu)) return;
                QuickMatch.Hats[_pickerSeat] = hat;
                if (Session.Role == NetRole.Client && Session.Connected)
                    Session.SendLobbySelf((int)_hatCharacter, false, _pickerSeat);
                _pickerRequested = false;
            }
            GUI.Label(new Rect(16, _pickerRect.height - 38, 448, 28), cpu
                ? $"人机可用 {_hats.Count - 1} 款，免升级解锁。DLC 需全员拥有。"
                : _hats.Count == 1
                ? "该角色暂无可用头饰。继续游戏、升级解锁后再来选。"
                : $"进度 {_progressHats} 款  ·  DLC {_hats.Count - 1 - _progressHats} 款（需全员拥有）    Esc 保留当前选择", CharacterPickerStyles.Hint);
            GUI.DragWindow(new Rect(0, 0, 370, 46));
        }

        private void DrawCpu()
        {
            bool add = _pickerSeat < 0;
            GUI.Label(new Rect(16, 8, 180, 36), add ? "添加人机" : $"P{_pickerSeat + 1} 人机难度", CharacterPickerStyles.Title);
            if (GUI.Button(new Rect(396, 12, 68, 28), "返回", CharacterPickerStyles.Cell)) _pickerRequested = false;
            for (int level = 1; level <= 3; level++)
            {
                var style = Session.Difficulty(_pickerSeat) == level ? CharacterPickerStyles.Selected : CharacterPickerStyles.Cell;
                if (!GUI.Button(new Rect(16 + (level - 1) * 151, 52, 144, 42),
                    level == 1 ? "简单" : level == 2 ? "中等" : "困难", style)) continue;
                int seat = -1;
                if (Session.Role == NetRole.Host && CanChangeCharacter())
                {
                    if (add) seat = QuickMatch.AddCpu(Session, level);
                    else if (_pickerRoster == Session.RosterVersion && Session.HostCpu(_pickerSeat) &&
                             Session.EditCpu(_pickerSeat, level)) seat = _pickerSeat;
                }
                if (seat >= 0) _status = $"P{seat + 1} 已设为 {OnlineSession.CpuName(level)}";
                else _status = "房间已满或正在开赛";
                _pickerRequested = false;
            }
            GUI.Label(new Rect(16, 100, 448, 28), "每个人机占一个席位，房主可在大厅更换角色和难度。", CharacterPickerStyles.Hint);
            GUI.DragWindow(new Rect(0, 0, 388, 46));
        }

        private void AppearanceButtons(int i)
        {
            if (PanelButton(CharacterNames.Get(QuickMatch.Characters[i]))) OpenCharacterPicker(i);
            if (PanelButton(HatName((int)QuickMatch.Hats[i]), GUILayout.Width(80))) OpenHats(i);
        }
    }
}
