using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using UnityEngine;

namespace BoomerangFuOnline.Net
{
    public sealed partial class OnlineSession
    {
        private void ReceiveConnection(IPEndPoint from, PacketType type, System.IO.BinaryReader body)
        {
            switch (type)
            {
                case PacketType.Ack:
                case PacketType.Ordered:
                    ReadDelivery(from, type, body);
                    break;
                case PacketType.DoorState:
                    ReadDoors(body);
                    break;
                case PacketType.MapMismatch:
                    if (Role == NetRole.Client && !Connected && body.ReadUInt32() == _clientId)
                    {
                        bool characters = body.ReadBoolean();
                        bool full = body.ReadBoolean();
                        StopInternal();
                        CharacterJoinRejected = characters;
                        SeatsRejected = full;
                        MapJoinRejected = !characters && !full;
                        Plugin.Log.LogWarning(full ? "房间剩余席位不足" : characters ? "[共同角色] 房间角色不兼容" : "[共同地图] 本场含未解锁地图，请等房主返回设置后再加入");
                    }
                    break;
                case PacketType.Hello:
                {
                    if (Role != NetRole.Host)
                    {
                        return;
                    }
                    string version = body.ReadString();
                    string name = body.ReadString();
                    if (version != PluginInfo.Version)
                    {
                        Plugin.Log.LogWarning($"客户端版本不一致：{version} != {PluginInfo.Version}");
                        return;
                    }
                    uint peerId = body.ReadUInt32();
                    uint route = body.ReadUInt32();
                    var maps = (MapPacks)body.ReadByte() & MapPacks.All;
                    if (peerId == 0) return;
                    int characters = body.ReadInt32() & AllCharacters;
                    byte size = body.ReadByte();
                    if (LocalCharacters == 0 || size < 1 || size >= SlotMap.MaxSlots || _departed.Contains(peerId)) return;
                    var selection = new int[size];
                    var hats = new byte[size];
                    for (int i = 0; i < size; i++)
                    {
                        selection[i] = body.ReadInt32();
                        hats[i] = body.ReadByte();
                    }
                    bool known = _clientSlots.TryGetValue(peerId, out var allocated);
                    if (known && _width[allocated] != size) return;
                    int replacing = _peerSlotMap.TryGetValue(from, out var prior) ? _width[prior] : 0;
                    bool full = !known && (ActivePlayers - replacing + size > SlotMap.MaxSlots ||
                        WorldReady && InMatchSettings?.Invoke() != true && FindBlock(size, from) == 0);
                    bool incompatible = (RequiredCharacters & ~characters) != 0 || (CommonCharacters() & characters) == 0;
                    if (!known && (full || incompatible || !CanJoinWith(maps)))
                    {
                        _peer.Send(from, NetProtocol.Build(PacketType.MapMismatch, w =>
                        {
                            w.Write(peerId);
                            w.Write(incompatible);
                            w.Write(full);
                        }));
                        return;
                    }
                    bool isNew = !_peerSlotMap.ContainsKey(from);
                    if (known)
                    {
                        if (!ObserveRoute(peerId, route, from)) return;
                    }
                    else if (_links.TryGetValue(from, out var existing) && existing.Id != peerId)
                        RemovePeer(from, "同一端点重新加入", true);

                    // ★ 2.25.8：**给这个客机分配一个主机视角槽位。**
                    bool joining = !_peerSlotMap.TryGetValue(from, out byte mySlot);
                    if (joining)
                    {
                        if ((!WorldReady || InMatchSettings?.Invoke() == true) && SeatEnd != ActivePlayers) CompactPeerSlots();
                        mySlot = FindBlock(size, from);
                        if (mySlot == 0) return;
                        Steam?.Confirm(from);
                        _joinOrder.Add(mySlot);
                        _width[mySlot] = size;
                        for (byte i = mySlot; i < mySlot + size; i++)
                        {
                            ForgetSlot(i);
                            if (!WorldReady || InMatchSettings?.Invoke() == true) Teams[i] = 0;
                            _peerNames[i] = name ?? string.Empty;
                        }
                        _links[from] = new OrderedChannel(peerId, ++_connectionSerial, _room) { Maps = maps, Characters = characters };
                        _peerSlotMap[from] = mySlot;
                        _clientSlots[peerId] = mySlot;
                        for (int i = 0; i < size; i++)
                        {
                            if (selection[i] == 0) continue;
                            byte slot = (byte)(mySlot + i);
                            int chosen = ChooseCharacter(selection[i]);
                            _peerLobbyChars[slot] = chosen;
                            _peerHats[slot] = chosen == selection[i] ? FilterHat(hats[i]) : (byte)0;
                        }
                        if (_remote != null && !_extraRemotes.Contains(from) && !from.Equals(_remote))
                        {
                            _extraRemotes.Add(from);
                        }
                        Plugin.Log.LogInfo($"[握手] {name}@{from} → 分配首槽 P{mySlot + 1} 人数={size}");
                    }

                    // 首个端点单独保存在 _remote，其余端点进入广播列表。
                    if (_remote == null || from.Equals(_remote))
                    {
                        _remote = from;
                        _extraRemotes.Remove(from);
                        RemoteName = name ?? string.Empty;
                    }
                    if (isNew || joining)
                    {
                        Plugin.Log.LogInfo($"客户端 {name} @ {from} 请求加入（槽 P{mySlot + 1}）");
                    }
                    if (joining) PublishRoster(false);
                    else SendWelcome(from);
                    SlotMap.Configure(_participants, 0, LocalCount);
                    if (joining)
                    {
                        _lastRoute[peerId] = route;
                        if (InMatchSettings?.Invoke() == true) SyncSettingsRoster(from);
                        else if (WorldReady) SendBaseline(from);
                        else if (Connected)
                        {
                            if (MatchMode >= 0) SendMatchMode((byte)MatchMode);
                            if (HasTeamTable) BroadcastTeams();
                        }
                    }
                    _peerLastRecv[from] = Time.realtimeSinceStartup;
                    _lastRecvTime = Time.realtimeSinceStartup;
                    SetConnected(true);
                    break;
                }
                case PacketType.Welcome:
                {
                    if (Role != NetRole.Client || _remote == null || !_remote.Equals(from))
                    {
                        return;
                    }
                    string version = body.ReadString();
                    byte remoteId = body.ReadByte();
                    if (body.ReadByte() != 0) return;
                    if (version != PluginInfo.Version)
                    {
                        Plugin.Log.LogError("主机版本不一致，拒绝连接");
                        return;
                    }
                    byte participants = body.ReadByte();
                    uint room = body.ReadUInt32();
                    if (body.ReadUInt32() != _clientId) return;
                    if (_room != 0 && _room != room)
                    {
                        Plugin.Log.LogWarning("[联机] 主机已重建房间，请重新加入");
                        DropConnection();
                        return;
                    }
                    uint epoch = body.ReadUInt32();
                    if (_links.TryGetValue(from, out var current) && current.Epoch > epoch) return;
                    uint revision = body.ReadUInt32();
                    if (!InstallRoster(revision, participants, remoteId, body.ReadInt32(), body)) return;
                    _room = room;
                    if (current == null || current.Epoch != epoch)
                        _links[from] = new OrderedChannel(_clientId, epoch, _room);
                    // 大厅依靠握手恢复，对局内须等到有效快照才结束退避。
                    if (!WorldReady) _nextPortRetry = 0f;
                    if (!Connected) _sessionStartedAt = Time.realtimeSinceStartup;
                    if (!WorldReady || Singleton<GameManager>.Instance?.gameState != GameManager.GameState.Playing)
                        _reconnecting = false;

                    LocalPlayerId = 0;
                    RemotePlayerId = LocalCount;
                    Plugin.Log.LogInfo(
                        $"[握手] 主机视角我是 P{remoteId + 1}（房间人数 {participants}），" +
                        $"本机槽 {LocalPlayerId}，主机代理槽 {RemotePlayerId}");
                    RemoteName = string.Empty;  // 客机侧拿不到主机名字，名牌用默认的"主机"
                    _lastRecvTime = Time.realtimeSinceStartup;
                    Plugin.Log.LogInfo($"已连上主机 {from}（本机玩家槽 {LocalPlayerId}，远端槽 {RemotePlayerId}）");
                    SetConnected(true);
                    break;
                }
                case PacketType.Input:
                {
                    if (body.ReadUInt32() != _room || body.ReadInt32() != PendingLevelPathStamp) return;
                    uint sender = body.ReadUInt32();
                    uint route = body.ReadUInt32();
                    uint version = body.ReadUInt32();
                    byte inSlot = body.ReadByte();
                    if (version != _rosterVersion) return;
                    if (Role == NetRole.Host)
                    {
                        if (!ObserveRoute(sender, route, from)) return;
                        if (!BelongsTo(from, inSlot) ||
                            !_links.TryGetValue(from, out var link) || link.Id != sender) return;
                    }
                    else
                    {
                        if (!_links.ContainsKey(from) || inSlot >= _width[0]) return;
                        // 房主玩家位于客机本地真人之后。
                        inSlot += (byte)LocalCount;
                    }
                    var frameIn = InputFrame.Read(body);
                    RemoteInput = frameIn;
                    InputSeq++;
                    _lastRecvTime = Time.realtimeSinceStartup;

                    // 2.25.76：主帧后面可能还跟着「序号 + 前两帧」，有就读、没有就按老行为走
                    var stream = body.BaseStream;
                    if (stream.Length - stream.Position >= 2)
                    {
                        ushort seqIn = body.ReadUInt16();
                        EnqueuePeerFrame(inSlot, seqIn, frameIn);
                        int guard = 0;
                        while (guard++ < 2 && stream.Length - stream.Position >= 6)
                        {
                            ushort prevSeq = body.ReadUInt16();
                            InputFrame prevFrame = InputFrame.Read(body);
                            EnqueuePeerFrame(inSlot, prevSeq, prevFrame);
                        }

                    }
                    else
                    {
                        // 老端（≤2.25.75）：没有序号，给一个本地单调序号照常进队列，
                        // 行为等价于 2.25.75 的「每包覆盖一次」。混版本本来就被握手挡住，这条只是保险。
                        _legacyInputSeq++;
                        if (_legacyInputSeq == 0)
                        {
                            _legacyInputSeq = 1;
                        }
                        EnqueuePeerFrame(inSlot, _legacyInputSeq, frameIn);
                        _peerInputSeqs[inSlot] = InputSeq;
                    }
                    break;
                }
                case PacketType.Snapshot:
                {
                    if (Role != NetRole.Client)
                    {
                        return;
                    }
                    if (!_links.ContainsKey(from) || body.ReadUInt32() != _room ||
                        body.ReadInt32() != PendingLevelPathStamp) return;
                    var snapshot = WorldSnapshot.Read(body);
                    // 空帧不能驱动回放，也不能让正在等待有效画面的客机提前结束重连。
                    if (WorldReady && snapshot.PlayerCount == 0) return;
                    if (!NetworkClock.Advance(ref _receivedSnapshot, snapshot.Tick)) return;
                    LatestSnapshot = snapshot;
                    SnapshotReceived?.Invoke(snapshot);
                    _gapSince = 0;
                    _nextPortRetry = 0f;
                    if (_reconnecting)
                    {
                        _reconnecting = false;
                        Plugin.Log.LogInfo($"[掉线自愈] 快照恢复，耗时 {Time.realtimeSinceStartup - _reconnectSince:F1} 秒");
                    }
                    SnapshotSeq++;
                    LastSnapshotAt = Time.realtimeSinceStartup;   // 2.25.91
                    _lastRecvTime = Time.realtimeSinceStartup;
                    SnapshotRecv++;
                    break;
                }
                case PacketType.Ping:
                {
                    // ★ 2.25.72：探针 Ping 带 12 字节（seq + 发送时刻），原样回显给**发起方**。
                    // 以前是「等于 _remote 才单发，否则整拨 SendAll」—— 主机有多个端点时
                    // 那样会把 A 的时间戳回给 B，RTT 直接串味；现在谁问的答谁。
                    // 老端的空 Ping 照旧回空 Pong（回显字段缺失就不写），行为不变。
                    bool hasStamp = body != null && body.BaseStream.Length >= 12;
                    if (from == null)
                    {
                        break;
                    }
                    byte[] pong;
                    if (hasStamp)
                    {
                        int seq = body.ReadInt32();
                        long sentMs = body.ReadInt64();
                        pong = NetProtocol.Build(PacketType.Pong, w =>
                        {
                            w.Write(seq);
                            w.Write(sentMs);
                            w.Write(_room);
                            w.Write(PendingLevelPathStamp);
                            w.Write(_sentSnapshot);
                            w.Write(Role == NetRole.Host && WorldReady &&
                                Singleton<GameManager>.Instance?.gameState == GameManager.GameState.Playing);
                        });
                    }
                    else
                    {
                        pong = NetProtocol.Build(PacketType.Pong, null);
                    }
                    if (hasStamp)
                    {
                        if (body.ReadUInt32() != _room) return;
                        uint id = body.ReadUInt32();
                        uint route = body.ReadUInt32();
                        if (Role == NetRole.Host && !ObserveRoute(id, route, from)) return;
                        if (Role == NetRole.Host && body.BaseStream.Position < body.BaseStream.Length &&
                            body.ReadUInt32() != _rosterVersion) SendWelcome(from);
                    }
                    else if (!_links.ContainsKey(from)) return;
                    _lastRecvTime = Time.realtimeSinceStartup;
                    if (Connected)
                    {
                        _peer.Send(from, pong);
                    }
                    break;
                }
            }
        }
    }
}
