using System;
using System.IO;
using System.Net;
using System.Collections.Generic;
using UnityEngine;

namespace BoomerangFuOnline.Net
{
    public sealed partial class OnlineSession
    {
        private readonly Dictionary<IPEndPoint, OrderedChannel> _links = new Dictionary<IPEndPoint, OrderedChannel>();

        private uint _room;
        private uint _discTick;
        private readonly Dictionary<IPEndPoint,uint> _discReceived = new Dictionary<IPEndPoint,uint>();
        private uint _sentSnapshot, _receivedSnapshot;
        internal int LoadedRound { get; set; }
        internal int LoadingRound { get; set; }
        internal int Generation { get; private set; }
        internal int PendingConfirmations
        {
            get
            {
                int count = 0;
                foreach (var link in _links.Values) count += link.Outstanding;
                return count;
            }
        }
        internal bool WorldReady => LoadedRound > 0 && LoadedRound == PendingLevelPathStamp;

        private void QueueReliable(byte[] packet, bool fastRetry = false)
        {
            foreach (var pair in _links)
            {
                _peer.Send(pair.Key, pair.Value.Enqueue(packet, PendingLevelPathStamp, Time.realtimeSinceStartup, fastRetry));
            }
        }

        private void TickReliable()
        {
            float now = Time.realtimeSinceStartup;
            foreach (var pair in _links)
            {
                if (pair.Value.Outstanding == 0) continue;
                var ep = pair.Key;
                pair.Value.Tick(now, data => _peer.Send(ep, data));
            }
        }

        private void ReadDelivery(IPEndPoint from, PacketType type, BinaryReader body)
        {
            if (!_links.TryGetValue(from, out var link) || body.ReadUInt32() != _room || body.ReadUInt32() != link.Id) return;
            _lastRecvTime = Time.realtimeSinceStartup;
            uint epoch = body.ReadUInt32();
            if (epoch != link.Epoch)
            {
                if (Role == NetRole.Client && epoch > link.Epoch && !_reconnecting)
                {
                    _reconnecting = true;
                    _helloRetryTimer = 0;
                    _reconnectSince = Time.realtimeSinceStartup;
                }
                return;
            }
            uint seq = body.ReadUInt32();
            if (type == PacketType.Ack)
            {
                link.Ack(seq);
                return;
            }
            if (link.Receive(seq, body, (round, inner, data) =>
            {
                if (inner == PacketType.LevelPath && Role == NetRole.Client)
                {
                    var path = data.ReadString();
                    int seed = data.ReadInt32();
                    if (round <= PendingLevelPathStamp || seed <= 0 || string.IsNullOrEmpty(path)) return;
                    BeginRound(round, path, seed);
                    OnLevelPathChanged?.Invoke(path);
                    return;
                }
                if (inner == PacketType.SettingsRoster)
                {
                    if (Role == NetRole.Client && round >= PendingLevelPathStamp) ReadSettingsRoster(round, data);
                    return;
                }
                if (round != PendingLevelPathStamp && inner != PacketType.StartMatch && inner != PacketType.MatchQuit) return;
                switch (inner)
                {
                    case PacketType.HideSeekSeeker:
                    case PacketType.MatchMode:
                        if (Role == NetRole.Client) ReceiveRound(from, inner, data);
                        return;
                    case PacketType.TeamPick:
                        ReceiveRound(from, inner, data);
                        return;
                    case PacketType.Clash:
                        if (Role == NetRole.Client && WorldReady) ReadClash(data);
                        return;
                    case PacketType.ClientTeleport:
                        if (Role == NetRole.Host && WorldReady && ReadSeat(from, data, out var slot))
                            ReceiveTeleport(slot, data);
                        return;
                    case PacketType.FloorFall:
                        if (Role == NetRole.Client) ReceiveFloor(data);
                        return;
                    case PacketType.HideLayout:
                        if (Role == NetRole.Client) ReceiveLayout(data);
                        return;
                    case PacketType.SceneReady:
                        if (Role == NetRole.Host) _prepared.Add(link.Id);
                        return;
                    case PacketType.RoundGo:
                        if (Role == NetRole.Client) Released = true;
                        return;
                    case PacketType.DiscThrow:
                    case PacketType.DiscRecycled:
                        if (Role != NetRole.Host) return;
                        break;
                    case PacketType.Shrink:
                        if (Role == NetRole.Client) ReceiveGameEvents(from, inner, data);
                        return;
                    case PacketType.SwitchFlip:
                    case PacketType.ObstacleBreak:
                    case PacketType.DiscLife:
                    case PacketType.StartMatch:
                    case PacketType.Scores:
                    case PacketType.RoundEnd:
                    case PacketType.MatchEnd:
                    case PacketType.MatchQuit:
                    case PacketType.MatchSettings:
                    case PacketType.MatchConfig:
                    case PacketType.HandsState:
                    case PacketType.RespawnPos:
                    case PacketType.SpawnBase:
                        if (Role != NetRole.Client) return;
                        break;
                    case PacketType.PlayerDied:
                        break;
                    default: return;
                }
                HandlePacket(from, inner, data, ordered: true);
            }))
            {
                _peer.Send(from, NetProtocol.Build(PacketType.Ack, w => { w.Write(_room); w.Write(link.Id); w.Write(link.Epoch); w.Write(seq); }));
            }
        }

        internal void SendLevel(string path, int seed)
        {
            BeginRound(PendingLevelPathStamp + 1, path, seed);
            QueueReliable(LevelPacket());
        }

        private void BeginRound(int round, string path, int seed)
        {
            PendingLevelPathStamp = round;
            PendingLevelPath = path;
            PendingLevelSeed = seed;
            ResetWorld();
            Plugin.Log.LogInfo($"[关卡同步] 回合={round} 路径={path} 种子={seed}");
        }

        private void ResetWorld()
        {
            LoadedRound = 0;
            SeekerSlot = -1;
            HideWinners = 0;
            _prepared.Clear();
            ResetLayout();
            Released = false;
            _switchFlips.Clear();
            _obstacleBreaks.Clear();
            _broken.Clear();
            HasShrink = false;
            _floors.Clear();
            _dirtyFloors.Clear();
            LastSnapshotAt = -1f;
            _throws.Clear();
            DiscLifeEvents.Clear();
            BoomEvents.Clear();
            ResetPresentation();
            PeerDiscCount = 0;
            _obstacles.Clear();
            _doors.Clear();
            _doorTick = 0;
            _discReceived.Clear();
            _discTick = 0;
            _receivedSnapshot = _sentSnapshot = 0;
            _playingSince = _lastProgressAt = _gapSince = 0f;
            _hostPlaying = false;
            _hostTick = 0;
            _obstacleTick = 0;
            _lastRecycleEvent.Clear();
            _peerInputBacklog.Clear();
            _peerInputLastSeq.Clear();
            _peerInputConsumed.Clear();
            _peerInputs.Clear();
            _peerInputSeqs.Clear();
            foreach (var input in _streams)
            {
                input.Count = 0;
                input.Walk.Reset();
            }
            HasSpawnBase = false;
            Runtime.DiscSync.ResetRound();
            LatestSnapshot = null;
            Array.Clear(_handsLastSent, 0, _handsLastSent.Length);
            Array.Clear(HandsBySlot, 0, HandsBySlot.Length);
            Array.Clear(DiscHands, 0, DiscHands.Length);
            Array.Clear(_throwAck, 0, _throwAck.Length);
            Array.Clear(PeerHasPosBySlot, 0, PeerHasPosBySlot.Length);
            Runtime.ObstacleSync.Reset();
            Patches.SwitchSync.Reset();
        }

        private void ResetDelivery()
        {
            Generation++;
            _links.Clear();
            _room = _clientId = _routeSerial = 0;
            _lastRoute.Clear();
            _progressProbe = 0;
            _nextPortRetry = 0f;
            _peerFrozen.Clear();
            _peerSuspectLogged.Clear();
            _connectionSerial = _rosterVersion = 0;
            _participants = 0;
            _reconnecting = false;
            _stallNoticedAt = _reconnectSince = 0;
            _reconnectCount = 0;
            _qualityStarted = false;
            _winPingsOut = _winPongsIn = 0;
            _qualityTimer = _probeTimer = _winJitterPeak = 0;
            _rttEma = -1f;
            _jitterEma = RttMs = JitterMs = JitterPeakMs = LossPercent = 0;
            HasMatchSettings = false;
            HideRules = 0;
            LoadingRound = 0;
            PendingLevelSeed = -1;
            ResetReady();
            ResetWorld();
        }

        private void ForgetSlot(byte slot)
        {
            _peerInputBacklog.Remove(slot);
            _peerInputLastSeq.Remove(slot);
            _peerInputConsumed.Remove(slot);
            _lastRecycleEvent.Remove(slot);
            _peerInputs.Remove(slot);
            _peerInputSeqs.Remove(slot);
            _throwAck[slot] = 0;
            _handsLastSent[slot] = default;
            PeerHasPosBySlot[slot] = false;
            foreach (var id in new List<uint>(_clientSlots.Keys))
                if (_clientSlots[id] == slot)
                {
                    _clientSlots.Remove(id);
                    _lastRoute.Remove(id);
                }
        }

        private void RemapInputs(Dictionary<byte, byte> remap)
        {
            RemapKeys(_peerInputLastSeq, remap);
            RemapKeys(_peerInputBacklog, remap);
            RemapKeys(_peerInputConsumed, remap);
            RemapKeys(_lastRecycleEvent, remap);
            foreach (var id in new List<uint>(_clientSlots.Keys))
                if (remap.TryGetValue(_clientSlots[id], out var slot)) _clientSlots[id] = slot;
            if (remap.Count > 0)
            {
                Array.Clear(PeerHasPosBySlot, 0, PeerHasPosBySlot.Length);
                Array.Clear(HandsBySlot, 0, HandsBySlot.Length);
                Array.Clear(DiscHands, 0, DiscHands.Length);
                MatchChars.Clear();
                HasLobbyState = false;
            }
            var acks = (int[])_throwAck.Clone();
            Array.Clear(_throwAck, 0, _throwAck.Length);
            foreach (var pair in _peerSlotMap)
                for (int i = pair.Value; i < pair.Value + _width[pair.Value]; i++) _throwAck[i] = acks[i];
            foreach (var pair in remap) _throwAck[pair.Value] = acks[pair.Key];
            Array.Clear(_handsLastSent, 0, _handsLastSent.Length);
        }

        private struct ThrowEvent
        {
            internal uint Sender;
            internal byte Index;
            internal Vector2 From, Dir;
            internal float Power;
            internal int Id;
        }
        private readonly Queue<ThrowEvent> _throws = new Queue<ThrowEvent>();
        internal bool NextThrow()
        {
            while (_throws.Count > 0)
            {
                var evt = _throws.Dequeue();
                if (!_clientSlots.TryGetValue(evt.Sender, out var slot)) continue;
                if (evt.Index >= _width[slot]) continue;
                ThrowFromSlot = slot + evt.Index;
                ThrowFrom = evt.From;
                ThrowDir = evt.Dir;
                ThrowAimPower = evt.Power;
                ThrowEventId = evt.Id;
                return true;
            }
            return false;
        }
    }
}
