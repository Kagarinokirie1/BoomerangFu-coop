using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using UnityEngine;

namespace BoomerangFuOnline.Net
{
    public sealed partial class OnlineSession
    {
        /// <summary>主机按回合可靠下发追捕者的玩家槽。</summary>
        public void SendHideSeekSeeker(byte slot)
        {
            if (Role != NetRole.Host || !Connected || _remote == null)
            {
                return;
            }
            QueueReliable(NetProtocol.Build(PacketType.HideSeekSeeker, w => w.Write(slot)));
        }

        /// <summary>主机 → 客机：这一局选的比赛模式，与开赛和选队保持同序。</summary>
        public void SendMatchMode(byte mode)
        {
            if (Role != NetRole.Host || !Connected || _remote == null)
            {
                return;
            }
            MatchMode = mode;
            var packet = NetProtocol.Build(PacketType.MatchMode, w =>
            {
                w.Write(mode);
            });
            QueueReliable(packet);
        }

        /// <summary>
        /// 2.25.47：主机：把自己这一队写进表里并广播（主机槽固定 0）。
        /// </summary>
        public void SetHostTeam(byte team, int local = 0)
        {
            if (Role != NetRole.Host)
            {
                return;
            }
            if (!CanEditSeat(local)) return;
            Teams[local] = team > 2 ? (byte)0 : team;
            TeamSeq++;
            HasTeamTable = true;
            Plugin.Log.LogInfo($"[组队] 房主为 P{local + 1} 选择{TeamName(team)}，广播队表");
            BroadcastTeams();
            Runtime.QuickMatch.ApplyTeamsToLobby(this);
        }

        /// <summary>2.25.47：客机：把自己选的队报给主机（主机再统一下发整表）。</summary>
        public void SendMyTeam(byte team, int local = 0)
        {
            if (Role != NetRole.Client || !Connected || _remote == null)
            {
                return;
            }
            byte t = team > 2 ? (byte)0 : team;
            var packet = NetProtocol.Build(PacketType.TeamPick, w =>
            {
                WriteSeat(w, local);
                w.Write(t);
            });
            QueueReliable(packet);
            Plugin.Log.LogInfo("[组队] 本机上报选队 = " + TeamName(t));
        }

        /// <summary>2.25.47：主机：把整张队表按序发给所有客机。</summary>
        public void BroadcastTeams()
        {
            if (Role != NetRole.Host || !Connected || _remote == null)
            {
                return;
            }
            var packet = NetProtocol.Build(PacketType.TeamPick, w =>
            {
                for (int i = 0; i < SlotMap.MaxSlots; i++)
                {
                    w.Write(Teams[i]);
                }
            });
            QueueReliable(packet);
        }

        public static string TeamName(int team)
        {
            return team == 1 ? "红队" : team == 2 ? "蓝队" : "未定";
        }

        /// <summary>2.25.47：队表清空（退出/断线时用）。</summary>
        public void ClearTeams()
        {
            for (int i = 0; i < Teams.Length; i++)
            {
                Teams[i] = 0;
            }
            HasTeamTable = false;
            TeamSeq++;
        }

        /// <summary>主机 → 客机：对局设置。</summary>
        public void SendMatchSettings(int lives, int availablePowerups, int scoreGoal, int matchLength,
            byte goldenRule = 0, TeamRules teamRules = 0, byte hideRules = 0, MatchModifiers modifiers = default)
        {
            if (Role != NetRole.Host || !Connected || _remote == null)
            {
                return;
            }
            int setSeq = ++_matchSettingsSeq;
            var packet = NetProtocol.Build(PacketType.MatchSettings, w =>
            {
                w.Write(setSeq);
                w.Write(lives);
                w.Write(availablePowerups);
                // 胜利局数必须一起发。
                //
                // matchScoreGoal 是 SettingsManager.SelectVictoryCondition() 按
                // "numPlayers + numBots + matchLength" 算出来的，两边的 numPlayers/numBots
                // 不一样（主机 1+1、客机那边可能是别的数），算出来的目标完全不同 ——
                // 表现就是大厅/结算界面上两条胜利进度条长度对不上。
                w.Write(scoreGoal);
                w.Write(matchLength);
                w.Write(goldenRule);
                w.Write((byte)teamRules);
                if ((teamRules & TeamRules.Enabled) != 0) w.Write(Teams);
                w.Write(hideRules);
                modifiers.Write(w);
            });
            QueueReliable(packet);
        }

        public void SendSpawnBase(int baseIndex)
        {
            if (Role != NetRole.Host || !Connected || _remote == null)
            {
                return;
            }
            SpawnBase = baseIndex;
            HasSpawnBase = true;
            var packet = NetProtocol.Build(PacketType.SpawnBase, w => w.Write(baseIndex));
            QueueReliable(packet);
        }

        /// <summary>
        /// 手持数量、金镖归属和场上镖同一帧，只由主机下发。
        /// </summary>
        internal readonly HandsSlotState[] DiscHands = new HandsSlotState[SlotMap.MaxSlots];

        internal void SetDiscHands(int slot, byte has, byte pending, byte ack, byte golden, float goldenTime)
        {
            DiscHands[slot] = new HandsSlotState { Has = has, Pending = pending, Ack = ack, Golden = golden, GoldenTime = goldenTime, Seq = 1 };
        }

        public void SendDiscState(DiscState[] discs, int count)
        {
            if (Role != NetRole.Host || !Connected || _remote == null || discs == null)
            {
                return;
            }
            int n = Math.Min(count, discs.Length);
            var packet = NetProtocol.Build(PacketType.DiscState, w =>
            {
                w.Write(_room);
                w.Write(PendingLevelPathStamp);
                w.Write(++_discTick);
                foreach (var hand in DiscHands)
                {
                    w.Write((byte)(hand.Has | (hand.Pending << 2) | (hand.Golden << 4)));
                    w.Write(hand.Ack);
                    w.Write(hand.GoldenTime);
                }
                w.Write((byte)n);
                for (int i = 0; i < n; i++)
                {
                    var d = discs[i];
                    w.Write(d.NetId);
                    w.Write(d.OwnerId);
                    w.Write(d.X);
                    w.Write(d.Y);
                    w.Write(d.RotZ);
                    w.Write(d.VX);
                    w.Write(d.VY);
                    w.Write(d.Visible);
                    w.Write(d.Movement);
                    w.Write(d.Flags);
                    w.Write(d.Powerup);
                    w.Write((byte)Mathf.Clamp(Mathf.RoundToInt(d.Color.r * 255f), 0, 255));
                    w.Write((byte)Mathf.Clamp(Mathf.RoundToInt(d.Color.g * 255f), 0, 255));
                    w.Write((byte)Mathf.Clamp(Mathf.RoundToInt(d.Color.b * 255f), 0, 255));
                    w.Write((byte)Mathf.Clamp(Mathf.RoundToInt(d.Color.a * 255f), 0, 255));
                }
            });
            SendAll(packet);
        }

        /// <summary>客机回报自己的大厅状态。</summary>
        public void SendLobbySelf(int charType, bool ready, int local = 0)
        {
            if (Role != NetRole.Client || !Connected || _remote == null)
            {
                return;
            }
            var packet = NetProtocol.Build(PacketType.LobbySelf, w =>
            {
                WriteSeat(w, local);
                int chosen = ChooseCharacter(charType);
                w.Write(chosen);
                w.Write(ReadHat?.Invoke(local, chosen) ?? (byte)0);
                w.Write(ready);
                w.Write(LocalCharacters);
            });
            SendAll(packet);
        }

        /// <summary>主机下发大厅状态，客机照这个显示同一份名单。</summary>
        public void SendLobbyState(LobbySlot[] slots, int count)
        {
            if (Role != NetRole.Host || !Connected || _remote == null || slots == null)
            {
                return;
            }
            int n = Math.Min(count, slots.Length);
            var packet = NetProtocol.Build(PacketType.LobbyState, w =>
            {
                w.Write(_rosterVersion);
                w.Write(CommonCharacters());
                w.Write((byte)n);
                for (int i = 0; i < n; i++)
                {
                    w.Write(slots[i].PlayerId);
                    w.Write(slots[i].PlayerType);
                    w.Write(slots[i].CharType);
                    w.Write(slots[i].Hat);
                    w.Write(slots[i].Ready);
                    w.Write(slots[i].Name ?? string.Empty);
                }
            });
            SendAll(packet);
        }

        /// <summary>告诉对端"我准备好了"。</summary>
        public void SendReady(bool ready)
        {
            LocalReady = ready;
            if (Role != NetRole.None && Connected && _remote != null)
            {
                SendAll(NetProtocol.Build(PacketType.Ready, w => w.Write(ready)));
            }
        }

        /// <summary>主机下令：开始比赛。</summary>
        public void SendStartMatch()
        {
            if (Role != NetRole.Host || !Connected || _remote == null)
            {
                return;
            }
            QueueReliable(NetProtocol.Build(PacketType.StartMatch, null));
        }

        public void ResetReady()
        {
            LocalReady = false;
            RemoteReady = false;
        }

        public void PumpQuick() => PumpInbox();
    }
}
