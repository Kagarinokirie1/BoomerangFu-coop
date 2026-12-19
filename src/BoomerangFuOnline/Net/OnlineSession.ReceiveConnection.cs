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
                        StopInternal();
                        CharacterJoinRejected = characters;
                        MapJoinRejected = !characters;
                        Plugin.Log.LogWarning(characters ? "[共同角色] 房间角色不兼容" : "[共同地图] 本场含未解锁地图，请等房主返回设置后再加入");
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
                    if (LocalCharacters == 0) return;
                    bool incompatible = (RequiredCharacters & ~characters) != 0 || (CommonCharacters() & characters) == 0;
                    if (!_clientSlots.ContainsKey(peerId) && (incompatible || !CanJoinWith(maps)))
                    {
                        _peer.Send(from, NetProtocol.Build(PacketType.MapMismatch, w =>
                        {
                            w.Write(peerId);
                            w.Write(incompatible);
                        }));
                        return;
                    }
                    bool isNew = !_peerSlotMap.ContainsKey(from);
                    bool slotChanged = isNew && _clientSlots.ContainsKey(peerId);
                    if (_clientSlots.ContainsKey(peerId))
                    {
                        if (!ObserveRoute(peerId, route, from)) return;
                    }
                    else if (_links.TryGetValue(from, out var existing) && existing.Id != peerId)
                        RemovePeer(from, "同一端点重新加入", true);

                    // ★ 2.25.8：**给这个客机分配一个主机视角槽位。**
                    // 以前这里写死发 RemotePlayerId(=1)，等于只支持一个客机。
                    // 现在按端点分配：第一个还是 1（行为不变），之后 2、3…
                    // 注：接收侧的「按端点分发输入」还没做，所以第二个客机暂时只登记、不生效。
                    byte mySlot;
                    bool joining = !_peerSlotMap.TryGetValue(from, out mySlot);
                    if (joining)
                    {
                        mySlot = 0;
                        for (byte cand = 1; cand < SlotMap.MaxSlots; cand++)
                        {
                            bool used = false;
                            foreach (var v in _peerSlotMap.Values)
                            {
                                if (v == cand)
                                {
                                    used = true;
                                    break;
                                }
                            }
                            if (!used)
                            {
                                mySlot = cand;
                                break;
                            }
                        }
                        if (mySlot == 0)
                        {
                            Plugin.Log.LogWarning("房间已满");
                            return;
                        }
                        Steam?.Confirm(from);
                        ForgetSlot(mySlot);
                        // 新加入大厅的玩家需要亲自选队，换端口沿用原会话，不走此分支。
                        if (!WorldReady || InMatchSettings?.Invoke() == true) Teams[mySlot] = 0;
                        _links[from] = new OrderedChannel(peerId, ++_connectionSerial, _room) { Maps = maps, Characters = characters };
                        _peerSlotMap[from] = mySlot;
                        if (peerId != 0)
                        {
                            _clientSlots[peerId] = mySlot;   // 2.25.94：记住会话 id 对应的槽
                        }
                        _peerNames[mySlot] = name ?? string.Empty;   // 2.25.16：名单要显示是谁
                        if (_remote != null && !_extraRemotes.Contains(from) && !from.Equals(_remote))
                        {
                            _extraRemotes.Add(from);
                        }
                        Plugin.Log.LogInfo($"[握手] {name}@{from} → 分配槽位 P{mySlot + 1}");
                    }

                    // ★ 2.25.9：**`_remote` 只代表「槽 1 的那个客机」。**
                    //
                    // 以前这里无条件 `_remote = from`：第二个客机一连上就把主对端抢过去，
                    // 之后所有 `_remote.Equals(from)` 的判断都会拒收第一个客机的包 ——
                    // 表现就是「后来的客机一进来，先来的那个直接掉线」。
                    // 现在只有分配到槽 1 的端点才更新 `_remote` 与 RemoteName。
                    if (_remote == null || from.Equals(_remote))
                    {
                        _remote = from;
                        _extraRemotes.Remove(from);
                        RemoteName = name ?? string.Empty;
                    }
                    if (isNew || slotChanged)
                    {
                        Plugin.Log.LogInfo($"客户端 {name} @ {from} 请求加入（槽 P{mySlot + 1}）");
                    }
                    if (joining) PublishRoster(false);
                    else SendWelcome(from);
                    SlotMap.MySlotInHostView = 0;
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
                    if (isNew || !Connected)
                    {
                        _lastRecvTime = Time.realtimeSinceStartup;
                        SetConnected(true);
                    }
                    else
                    {
                        _lastRecvTime = Time.realtimeSinceStartup;
                    }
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
                    byte hostId = body.ReadByte();
                    if (version != PluginInfo.Version)
                    {
                        Plugin.Log.LogError("主机版本不一致，拒绝连接");
                        return;
                    }
                    // ★ 2.25.8：Welcome 里的字节含义明确化：
                    //   remoteId = 我在**主机视角**的槽（1、2…）—— 2 人局就是 1，和以前一样；
                    //   本机自己的槽固定 0（本机 players[0] 永远是真人自己），
                    //   本机列表里「主机代理」固定 1。
                    // 以前把 remoteId 直接塞进 RemotePlayerId，2 人时碰巧等价，多人时会错。
                    byte participants = body.ReadByte();
                    uint room = body.ReadUInt32();
                    if (body.ReadUInt32() != _clientId) return;
                    if (_room != 0 && _room != room)
                    {
                        Plugin.Log.LogWarning("[联机] 主机已重建房间，请重新加入");
                        DropConnection();
                        return;
                    }
                    _room = room;
                    uint epoch = body.ReadUInt32();
                    if (_links.TryGetValue(from, out var current) && current.Epoch > epoch) return;
                    uint revision = body.ReadUInt32();
                    if (revision != _rosterVersion && !NetworkClock.Advance(ref _rosterVersion, revision)) return;
                    _roomCharacters = body.ReadInt32() & AllCharacters;
                    _participants = participants;
                    if (current == null || current.Epoch != epoch)
                        _links[from] = new OrderedChannel(_clientId, epoch, _room);
                    // 大厅依靠握手恢复，对局内须等到有效快照才结束退避。
                    if (!WorldReady) _nextPortRetry = 0f;
                    if (!Connected) _sessionStartedAt = Time.realtimeSinceStartup;
                    if (!WorldReady || Singleton<GameManager>.Instance?.gameState != GameManager.GameState.Playing)
                        _reconnecting = false;
                    SlotMap.MySlotInHostView = remoteId;
                    SlotMap.SetPlayerCount(participants);
                    LocalPlayerId = 0;
                    RemotePlayerId = 1;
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
                    byte inSlot = 1;
                    if (Role == NetRole.Host)
                    {
                        if (!ObserveRoute(sender, route, from)) return;
                        if (!_peerSlotMap.TryGetValue(from, out inSlot) ||
                            !_links.TryGetValue(from, out var link) || link.Id != sender) return;
                    }
                    else if (!_links.ContainsKey(from)) return;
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
