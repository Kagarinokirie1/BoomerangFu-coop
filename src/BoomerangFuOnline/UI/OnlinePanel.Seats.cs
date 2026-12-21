using BoomerangFuOnline.Net;
using BoomerangFuOnline.Runtime;
using UnityEngine;

namespace BoomerangFuOnline.UI
{
    public sealed partial class OnlinePanel
    {
        private void DrawSeats(bool teams)
        {
            const string keyboardHint = "若想在此设备进行本地多人，请在设置中打开共享键盘。";
            bool idle = Session.Role == NetRole.None;
            bool numbered = Session.Connected || Session.Role == NetRole.Host;
            int count = Session.LocalCount;
            GUILayout.Label(idle ? "本机玩家 · 点设备切换或互换，点角色选角" :
                $"本机 {count} 人 · 房间 {Session.ActivePlayers}/6 · 改人数请先断开");
            if (!idle) GUILayout.Label(keyboardHint);
            int remove = -1, change = -1;
            bool enabled = GUI.enabled;
            CharacterPickerStyles.EnsureBuilt();
            int removeCpu = -1;
            // 每台电脑都以房间 P 号为准。客机仅将自己那一组换算为本机设备编号。
            for (int slot = 0; slot < (numbered ? SlotMap.MaxSlots : count); slot++)
            {
                int local = numbered ? slot - Session.FirstSlot : slot;
                if (Session.IsLocal(local))
                {
                    GUILayout.BeginHorizontal();
                    GUILayout.Label(numbered ? $"P{slot + 1} 本机 {local + 1}" : $"本机 {local + 1}", GUILayout.Width(79));
                    if (PanelButton(LocalDevices.Label(local), GUILayout.Width(110))) change = local;
                    if (!teams)
                    {
                        GUI.enabled = enabled && CanChangeCharacter();
                        AppearanceButtons(local);
                        GUI.enabled = enabled;
                        if (idle && count > 1 && DangerButton("移除", GUILayout.Width(48))) remove = local;
                    }
                    else DrawTeamChoice(slot, local);
                    GUILayout.EndHorizontal();
                }
                else if (Session.HostCpu(slot))
                {
                    GUILayout.BeginHorizontal();
                    if (teams)
                    {
                        GUILayout.Label($"P{slot + 1} {OnlineSession.CpuName(Session.Difficulty(slot))}", GUILayout.Width(114));
                        GUILayout.Label(CharacterNames.Get(QuickMatch.Characters[slot]), GUILayout.Width(75));
                        DrawTeamChoice(slot, slot);
                    }
                    else
                    {
                        GUI.enabled = enabled && CanChangeCharacter() && !Session.WorldReady;
                        if (PanelButton($"P{slot + 1} {OnlineSession.CpuName(Session.Difficulty(slot))}", GUILayout.Width(135)))
                            OpenStep(PickerStep.Cpu, slot, 136);
                        AppearanceButtons(slot);
                        if (DangerButton("移除", GUILayout.Width(52))) removeCpu = slot;
                        GUI.enabled = enabled;
                    }
                    GUILayout.EndHorizontal();
                }
                else
                {
                    int index = Session.SeatNumber(slot);
                    if (index == 0) continue;
                    int type = Session.HasLobbyState && slot < Session.LobbySlotCount ? Session.LobbySlots[slot].CharType : 0;
                    string name = type == 0 ? "同步中" : CharacterNames.Get((CharacterType)type);
                    int level = Session.Difficulty(slot);
                    string owner = level != 0 ? OnlineSession.CpuName(level) : slot == 0 ? "房主" : $"远端 {index}";
                    string hat = type == 0 ? "" : HatName(Session.LobbySlots[slot].Hat);
                    string team = teams || Session.HasTeamTable ? OnlineSession.TeamName(Session.Teams[slot]) : "";
                    GUILayout.Label($"P{slot + 1} {owner}    {name}    {hat}    {team}", GUILayout.Height(28));
                }
            }
            if (idle)
            {
                GUI.enabled = enabled && LocalDevices.CanAdd(count);
                if (PanelButton(GUI.enabled ? "＋ 加入本机玩家" : "无空闲设备或席位")) change = count;
                GUI.enabled = enabled;
                GUILayout.Label(keyboardHint);
            }
            else if (Session.Role == NetRole.Host && !teams)
            {
                GUI.enabled = enabled && CanChangeCharacter() && !Session.WorldReady && Session.ActivePlayers < SlotMap.MaxSlots;
                if (PanelButton(Session.ActivePlayers < SlotMap.MaxSlots ? "＋ 添加人机" : "房间已满（6/6）"))
                    OpenStep(PickerStep.Cpu, -1, 136);
                GUI.enabled = enabled;
            }
            if (removeCpu >= 0) Session.EditCpu(removeCpu, 0);
            if (remove >= 0) LocalDevices.Remove(Session, remove);
            else if (change >= 0) LocalDevices.Cycle(Session, change);
        }

        private void DrawTeamChoice(int slot, int local)
        {
            int team = Session.Teams[slot];
            GUILayout.Label(OnlineSession.TeamName(team), GUILayout.Width(46));
            if (ChoiceButton("红队", team == 1)) PickTeam(1, local);
            if (ChoiceButton("蓝队", team == 2)) PickTeam(2, local);
        }
    }
}
