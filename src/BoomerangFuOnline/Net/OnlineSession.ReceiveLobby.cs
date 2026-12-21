using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using UnityEngine;

namespace BoomerangFuOnline.Net
{
    public sealed partial class OnlineSession
    {
        private void ReceiveLobby(IPEndPoint from, PacketType type, System.IO.BinaryReader body)
        {
            switch (type)
            {
                case PacketType.LobbySelf:
                {
                    if (Role != NetRole.Host)
                    {
                        return;
                    }
                    if (!ReadSeat(from, body, out byte lobbySlot)) return;
                    int lobbyChar = body.ReadInt32();
                    byte hat = body.ReadByte();
                    bool lobbyReady = body.ReadBoolean();
                    int mask = body.ReadInt32() & AllCharacters;
                    if (!_links.TryGetValue(from, out var link)) return;
                    // 大厅定期更新，兼顾结算新解锁与当前许可变化。空集合表示原版尚未就绪。
                    if (mask == 0) return;
                    link.Characters = mask;
                    _peerHats[lobbySlot] = Allows(CommonCharacters(), lobbyChar) ? FilterHat(hat) : (byte)0;
                    lobbyChar = ChooseCharacter(lobbyChar);

                    _peerLobbyChars[lobbySlot] = lobbyChar;
                    Plugin.Log.LogInfo($"[大厅] 槽 P{lobbySlot + 1} 上报角色 {(CharacterType)lobbyChar} ready={lobbyReady}");
                    if (lobbySlot == RemotePlayerId)
                    {
                        RemoteLobbyChar = lobbyChar;
                        RemoteLobbyReady = lobbyReady;
                    }
                    HasRemoteLobby = true;
                    _lastRecvTime = Time.realtimeSinceStartup;
                    break;
                }
                case PacketType.LobbyState:
                {
                    if (Role != NetRole.Client)
                    {
                        return;
                    }
                    if (body.ReadUInt32() != _rosterVersion) return;
                    _roomCharacters = body.ReadInt32() & AllCharacters;
                    int n = Math.Min((int)body.ReadByte(), LobbySlots.Length);
                    for (int i = 0; i < n; i++)
                    {
                        LobbySlots[i].PlayerId = body.ReadByte();
                        LobbySlots[i].PlayerType = body.ReadByte();
                        LobbySlots[i].CharType = body.ReadInt32();
                        LobbySlots[i].Hat = FilterHat(body.ReadByte());
                        LobbySlots[i].Ready = body.ReadByte();
                        LobbySlots[i].Name = body.ReadString();   // 2.25.16
                    }
                    LobbySlotCount = n;
                    HasLobbyState = true;
                    _lastRecvTime = Time.realtimeSinceStartup;
                    break;
                }
                case PacketType.MatchConfig:
                {
                    if (Role != NetRole.Client)
                    {
                        return;
                    }
                    int n = body.ReadByte();
                    if (n > SlotMap.MaxSlots || body.BaseStream.Length - body.BaseStream.Position != 6 * n) return;
                    var next = new Dictionary<byte, int>();
                    var hats = new byte[SlotMap.MaxSlots];
                    for (int i = 0; i < n; i++)
                    {
                        byte id = body.ReadByte();
                        if (id >= SlotMap.MaxSlots || next.ContainsKey(id)) return;
                        next[id] = body.ReadInt32();
                        hats[id] = FilterHat(body.ReadByte());
                    }
                    Array.Copy(hats, _matchHats, hats.Length);
                    MatchChars.Clear();
                    foreach (var pair in next) MatchChars.Add(pair.Key, pair.Value);
                    Plugin.Log.LogInfo($"收到主机阵容：{string.Join(" ", System.Linq.Enumerable.Select(MatchChars, kv => kv.Key + "=" + kv.Value))}");
                    // 【只读诊断】2.4.68：原文 + 本端槽号，方便和主机侧下发的那行对齐
                    Plugin.Log.LogInfo(
                        $"[槽位诊断] 客机收到 MatchConfig n={n} " +
                        $"ids=[{string.Join(",", System.Linq.Enumerable.Select(MatchChars, kv => kv.Key.ToString()))}] " +
                        $"types=[{string.Join(",", System.Linq.Enumerable.Select(MatchChars, kv => kv.Value.ToString()))}] " +
                        $"名=[{string.Join(",", System.Linq.Enumerable.Select(MatchChars, kv => ((CharacterType)kv.Value).ToString()))}] " +
                        $"localSlot={LocalPlayerId} remoteSlot={RemotePlayerId}");
                    _lastRecvTime = Time.realtimeSinceStartup;
                    break;
                }
                case PacketType.MatchEnd:
                {
                    if (Role != NetRole.Client)
                    {
                        return;
                    }
                    byte winner = body.ReadByte();
                    byte hideWinners = body.ReadByte();
                    var awards = body.ReadBytes(AwardBytes);
                    if (winner >= SlotMap.MaxSlots || awards.Length != AwardBytes) return;
                    HideWinners = hideWinners;
                    Plugin.Log.LogInfo($"[整场结束] 收到主机通知：赢家槽={winner}");
                    OnMatchEnd?.Invoke(winner, awards);
                    break;
                }
                case PacketType.PlayerDied:
                {
                    if (body.ReadUInt32() != _rosterVersion) return;
                    byte id = body.ReadByte();
                    int deathType = body.ReadByte();
                    _lastRecvTime = Time.realtimeSinceStartup;
                    byte killer = body.ReadByte(), kind = body.ReadByte();
                    if (id >= SlotMap.MaxSlots || (Role == NetRole.Host &&
                        !BelongsTo(from, id))) return;
                    OnPlayerDied?.Invoke(id, deathType, killer, kind);
                    break;
                }
                case PacketType.ClientPos:
                {
                    if (Role != NetRole.Host)
                    {
                        return;
                    }
                    if (!ReadSeat(from, body, out byte posSlot))
                    {
                        return;   // 不认识的来源
                    }
                    var reportedPos = new Vector2(body.ReadSingle(), body.ReadSingle());
                    if (posSlot < SlotMap.MaxSlots)
                    {
                        PeerPosBySlot[posSlot] = reportedPos;
                        PeerHasPosBySlot[posSlot] = true;
                    }
                    // 旧字段保留给"槽 1 那个客机"的诊断/纠偏代码
                    if (posSlot == 1)
                    {
                        RemotePlayerPos = reportedPos;
                        HasRemotePlayerPos = true;
                    }
                    ClientPosSeq++;
                    _lastRecvTime = Time.realtimeSinceStartup;
                    break;
                }
                case PacketType.Ready:
                {
                    bool ready = body.ReadBoolean();
                    RemoteReady = ready;
                    _lastRecvTime = Time.realtimeSinceStartup;
                    break;
                }
                case PacketType.StartMatch:
                {
                    _lastRecvTime = Time.realtimeSinceStartup;
                    OnStartMatchSignal?.Invoke();
                    break;
                }
                case PacketType.Pong:
                case PacketType.Bye:
                {
                    // ★ 2.25.72：带时间戳的 Pong → 算 RTT；空 Pong（老端/心跳）只当收到包。
                    if (type == PacketType.Pong)
                    {
                        if (body != null && body.BaseStream.Length >= 12)
                        {
                            int probe = body.ReadInt32();
                            long sent = body.ReadInt64();
                            if (body.ReadUInt32() != _room) return;
                            OnProbePong(sent);
                            if (Role == NetRole.Client)
                                ObserveHostProgress(probe, body.ReadInt32(), body.ReadUInt32(), body.ReadBoolean());
                        }
                        _lastRecvTime = Time.realtimeSinceStartup;
                        break;
                    }
                    if (type == PacketType.Bye)
                    {
                        if (!CurrentGoodbye(from, body)) return;
                        // ★ 2.25.42：**主机侧收到某个客机的 Bye 只清这一个端点。**
                        //
                        // 以前不管来源、不管还剩几个客机，直接 DropConnection() ——
                        // 三人局里 P3 一关窗口（客户端退出会补发 Bye），
                        // P1、P2 的会话跟着一起断，`OnDisconnected` 再把所有代理 Detach，
                        // 于是"其他两个人全变成 AI 自己在动"。
                        if (Role == NetRole.Host)
                        {
                            RemovePeer(from, "对端 Bye（主动退出）");
                            _lastRecvTime = Time.realtimeSinceStartup;
                            break;
                        }
                        Plugin.Log.LogInfo("对端主动断开");
                        DropConnection();
                        return;
                    }
                    _lastRecvTime = Time.realtimeSinceStartup;
                    break;
                }
            }
        }

        // ─────────────── 2.25.42：掉线清理（一个客机走了，其他人接着打）───────────────

        // ★ 2.25.43：加载/过场期间静默检测要顺延，这两个字段是它的状态。
        private float _silenceGraceUntil;
        private string _lastHostState = string.Empty;
    }
}
