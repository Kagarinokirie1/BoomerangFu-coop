using BoomerangFuOnline.Net;
using BoomerangFuOnline.Runtime;
using UnityEngine;

namespace BoomerangFuOnline.UI
{
    public sealed partial class OnlinePanel
    {
        private void DrawSeats(bool teams)
        {
            bool idle = Session.Role == NetRole.None;
            bool numbered = Session.Connected || Session.Role == NetRole.Host;
            int count = Session.LocalCount;
            GUILayout.Label(idle ? "本机玩家 · 点设备切换或互换，点角色选角" :
                $"本机 {count} 人 · 房间 {Session.ActivePlayers}/6 · 改人数请先断开");
            int remove = -1, change = -1;
            bool enabled = GUI.enabled;
            CharacterPickerStyles.EnsureBuilt();
            for (int i = 0; i < count; i++)
            {
                int slot = Session.FirstSlot + i;
                GUILayout.BeginHorizontal();
                GUILayout.Label($"本机 {i + 1}" + (numbered ? $"  P{slot + 1}" : ""), GUILayout.Width(90));
                if (GUILayout.Button(LocalDevices.Label(i), GUILayout.Width(117), GUILayout.Height(28))) change = i;
                GUI.enabled = enabled && CanChangeCharacter();
                if (GUILayout.Button(CharacterNames.Get(QuickMatch.Characters[i]), CharacterPickerStyles.Cell,
                    GUILayout.Height(28))) OpenCharacterPicker(i);
                GUI.enabled = enabled;
                if (idle && count > 1 && GUILayout.Button("移除", GUILayout.Width(54))) remove = i;
                if (teams || Session.HasTeamTable) GUILayout.Label(OnlineSession.TeamName(Session.Teams[slot]), GUILayout.Width(54));
                GUILayout.EndHorizontal();
            }
            if (idle)
            {
                GUI.enabled = enabled && LocalDevices.CanAdd(count);
                if (GUILayout.Button(GUI.enabled ? "＋ 加入本机玩家" : "无空闲设备或席位", GUILayout.Height(26))) change = count;
                GUI.enabled = enabled;
                GUILayout.Label("共享键盘默认开启。开房前可用同一把键盘加入两人。");
            }
            else if (numbered)
            {
                for (int slot = 0; slot < SlotMap.MaxSlots; slot++)
                {
                    int index = Session.SeatNumber(slot);
                    if (Session.Owns(slot) || index == 0) continue;
                    int type = Session.HasLobbyState && slot < Session.LobbySlotCount ? Session.LobbySlots[slot].CharType : 0;
                    string name = type == 0 ? "同步中" : CharacterNames.Get((CharacterType)type);
                    string team = teams || Session.HasTeamTable ? OnlineSession.TeamName(Session.Teams[slot]) : "";
                    GUILayout.Label($"P{slot + 1}    远端 {index}    {name}    {team}");
                }
            }
            if (remove >= 0) LocalDevices.Remove(Session, remove);
            else if (change >= 0) LocalDevices.Cycle(Session, change);
        }
    }
}
