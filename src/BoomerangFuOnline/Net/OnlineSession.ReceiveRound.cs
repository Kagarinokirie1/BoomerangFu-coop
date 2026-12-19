using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using UnityEngine;

namespace BoomerangFuOnline.Net
{
    public sealed partial class OnlineSession
    {
        private void ReceiveRound(IPEndPoint from, PacketType type, System.IO.BinaryReader body)
        {
            switch (type)
            {
                case PacketType.RoundEnd:
                {
                    if (Role != NetRole.Client)
                    {
                        return;
                    }
                    int winner = body.ReadSByte();
                    bool won = body.ReadBoolean();
                    byte winners = body.ReadByte();
                    byte hide = body.ReadByte();
                    if (hide >= 1 << SlotMap.MaxSlots || (hide != 0 && (winner >= 0 || winners != 0))) return;
                    if (winners > 3 || (winner >= 0 && winners != 0)) return;
                    if (winner < -1 || winner >= SlotMap.MaxSlots || (winner < 0 && won)) return;
                    int count = body.ReadByte();
                    if (count > SlotMap.MaxSlots || body.BaseStream.Length - body.BaseStream.Position != count * 17) return;
                    BeforeTally.Clear();
                    for (int i = 0; i < count; i++)
                    {
                        byte id = body.ReadByte();
                        BeforeTally[id] = new ScoreEntry
                        {
                            Id = id, Points = body.ReadInt32(), Suicides = body.ReadInt32(),
                            TeamKills = body.ReadInt32(), Total = body.ReadInt32()
                        };
                    }
                    WinningTeams = winners;
                    HideWinners = hide;
                    GoldenWinner = winner;
                    GoldenMatchWon = won;
                    RoundEndSeq++;
                    _lastRecvTime = Time.realtimeSinceStartup;
                    break;
                }
                case PacketType.Scores:
                    ReadScores(from, body);
                    break;

                case PacketType.HideSeekSeeker:
                {
                    if (Role != NetRole.Client)
                    {
                        return;
                    }
                    int seeker = body.ReadByte();
                    if (seeker >= SlotMap.MaxSlots) return;
                    SeekerSlot = seeker;
                    _lastRecvTime = Time.realtimeSinceStartup;
                    break;
                }
                case PacketType.TeamPick:
                {
                    if (Role == NetRole.Host)
                    {
                        // 客机报自己那一队 → 落到来源端点对应的槽，再把整表广播回去。
                        byte want = body.ReadByte();
                        if (want > 2)
                        {
                            want = 0;
                        }
                        byte tSlot;
                        if (_peerSlotMap.TryGetValue(from, out tSlot) && tSlot > 0 && tSlot < SlotMap.MaxSlots)
                        {
                            Teams[tSlot] = want;
                            TeamSeq++;
                            HasTeamTable = true;
                            Plugin.Log.LogInfo("[组队] 槽 P" + (tSlot + 1) + " 选队 = " + TeamName(want) + "，广播队表");
                            BroadcastTeams();
                        }
                        _lastRecvTime = Time.realtimeSinceStartup;
                        break;
                    }
                    // 客机：收到主机下发的整张 6 槽队表
                    for (int i = 0; i < SlotMap.MaxSlots; i++)
                    {
                        Teams[i] = body.ReadByte();
                    }
                    TeamSeq++;
                    HasTeamTable = true;
                    Runtime.QuickMatch.ApplyTeamsToLobby(this);
                    _lastRecvTime = Time.realtimeSinceStartup;
                    break;
                }
                case PacketType.MatchMode:
                {
                    if (Role != NetRole.Client)
                    {
                        return;
                    }
                    MatchMode = body.ReadByte();
                    MatchModeSeq++;
                    _lastRecvTime = Time.realtimeSinceStartup;
                    break;
                }
                case PacketType.ObstacleBreak:
                {
                    if (Role != NetRole.Client)
                    {
                        return;
                    }
                    ObstacleBreakPos = new Vector2(body.ReadSingle(), body.ReadSingle());
                    ObstacleBreakForce = new Vector2(body.ReadSingle(), body.ReadSingle());
                    string brkPath = body.ReadString();
                    if (!_broken.Add(brkPath)) break;
                    _obstacleBreaks.Enqueue(new ObstacleBreakEvt { Pos = ObstacleBreakPos, Force = ObstacleBreakForce, Path = brkPath });
                    ObstacleBreakSeq++;
                    _lastRecvTime = Time.realtimeSinceStartup;
                    break;
                }
                case PacketType.MatchSettings:
                {
                    if (Role != NetRole.Client)
                    {
                        return;
                    }
                    Set_Seq = body.ReadInt32();
                    Set_Lives = body.ReadInt32();
                    Set_AvailablePowerups = body.ReadInt32();
                    Set_ScoreGoal = body.ReadInt32();
                    Set_MatchLength = body.ReadInt32();
                    Set_GoldenRule = body.ReadByte();
                    Set_TeamRules = (TeamRules)body.ReadByte();
                    if ((Set_TeamRules & TeamRules.Enabled) != 0)
                    {
                        for (int i = 0; i < Teams.Length; i++) Teams[i] = body.ReadByte();
                        TeamSeq++;
                        HasTeamTable = true;
                    }
                    byte rules = body.ReadByte();
                    if (rules != 0 && ((rules & 0xc0) != 0x80 || (rules & 3) == 3 ||
                        (rules & 12) == 12 || (rules & 48) == 48 || Set_GoldenRule != 0 || Set_TeamRules != 0))
                        throw new System.IO.InvalidDataException("躲猫猫规则无效");
                    HideRules = rules;
                    Modifiers = MatchModifiers.Read(body);
                    HasMatchSettings = true;
                    _lastRecvTime = Time.realtimeSinceStartup;
                    Plugin.Log.LogInfo(
                        $"[设置同步] 收到主机设置：命数={Set_Lives} 道具池={Set_AvailablePowerups}");
                    break;
                }
                case PacketType.PowerupPos:
                {
                    if (Role != NetRole.Client)
                    {
                        return;
                    }
                    int pn = ReadPresentationHeader(from, body, ref _powerReceived, 13, 0, 40);
                    if (pn < 0) return;
                    if (PowerupPositions.Length < pn * 2)
                    {
                        PowerupPositions = new float[Mathf.Max(pn * 2, 80)];
                    }
                    if (PowerupStates.Length < pn)
                    {
                        PowerupStates = new byte[Mathf.Max(pn, 40)];
                        PowerupTypes = new int[Mathf.Max(pn, 40)];
                    }
                    for (int i = 0; i < pn; i++)
                    {
                        PowerupPositions[i * 2] = body.ReadSingle();
                        PowerupPositions[i * 2 + 1] = body.ReadSingle();
                        PowerupStates[i] = body.ReadByte();
                        PowerupTypes[i] = body.ReadInt32();
                    }
                    PowerupCount = pn;
                    PowerupSeq++;
                    _lastRecvTime = Time.realtimeSinceStartup;
                    break;
                }
                case PacketType.ObstacleState:
                {
                    ReadObstacles(body);
                    break;
                }
                case PacketType.RespawnPos:
                {
                    if (Role != NetRole.Client)
                    {
                        return;
                    }
                    int player = body.ReadByte();
                    if (player >= SlotMap.MaxSlots) return;
                    var pos = new Vector2(body.ReadSingle(), body.ReadSingle());
                    if (body.ReadBoolean()) _rescues.Add(player);
                    else _rescues.Remove(player);
                    _respawns[player] = pos;
                    RespawnSeq++;
                    _lastRecvTime = Time.realtimeSinceStartup;
                    break;
                }
                case PacketType.DiscThrow:
                {
                    if (Role != NetRole.Host)
                    {
                        return;
                    }
                    // 2.25.21：这个投掷事件来自哪个主机视角槽（下面 ApplyPeerThrow 用它找代理）
                    if (!_peerSlotMap.ContainsKey(from)) return;
                    _throws.Enqueue(new ThrowEvent
                    {
                        Sender = _links[from].Id, From = new Vector2(body.ReadSingle(), body.ReadSingle()),
                        Dir = new Vector2(body.ReadSingle(), body.ReadSingle()),
                        Power = body.ReadSingle(), Id = body.ReadInt32()
                    });
                    ThrowSeq++;
                    _lastRecvTime = Time.realtimeSinceStartup;
                    break;
                }
                case PacketType.SpawnBase:
                {
                    if (Role != NetRole.Client)
                    {
                        return;
                    }
                    SpawnBase = body.ReadInt32();
                    HasSpawnBase = true;
                    _lastRecvTime = Time.realtimeSinceStartup;
                    break;
                }
                case PacketType.DiscState:
                {
                    if (Role != NetRole.Client || !_links.ContainsKey(from) || body.ReadUInt32() != _room ||
                        body.ReadInt32() != PendingLevelPathStamp) return;
                    _discReceived.TryGetValue(from, out var lastDisc);
                    if (!NetworkClock.Advance(ref lastDisc, body.ReadUInt32())) return;
                    _discReceived[from] = lastDisc;
                    for (int slot = 0; slot < DiscHands.Length; slot++)
                    {
                        byte pair = body.ReadByte();
                        SetDiscHands(slot, (byte)(pair & 3), (byte)((pair >> 2) & 3), body.ReadByte(), (byte)((pair >> 4) & 3), body.ReadSingle());
                    }
                    int n = Math.Min((int)body.ReadByte(), PeerDiscs.Length);
                    for (int i = 0; i < n; i++)
                    {
                        PeerDiscs[i].NetId = body.ReadUInt16();
                        PeerDiscs[i].OwnerId = body.ReadByte();
                        PeerDiscs[i].X = body.ReadSingle();
                        PeerDiscs[i].Y = body.ReadSingle();
                        PeerDiscs[i].RotZ = body.ReadSingle();
                        PeerDiscs[i].VX = body.ReadSingle();
                        PeerDiscs[i].VY = body.ReadSingle();
                        PeerDiscs[i].Visible = body.ReadByte();
                        PeerDiscs[i].Movement = body.ReadByte();
                        PeerDiscs[i].Flags = body.ReadUInt16();
                        PeerDiscs[i].Powerup = body.ReadInt32();
                        PeerDiscs[i].Color = new Color(
                            body.ReadByte() / 255f,
                            body.ReadByte() / 255f,
                            body.ReadByte() / 255f,
                            body.ReadByte() / 255f);
                    }
                    PeerDiscCount = n;
                    PeerDiscSeq++;
                    _lastRecvTime = Time.realtimeSinceStartup;
                    break;
                }
            }
        }
    }
}
