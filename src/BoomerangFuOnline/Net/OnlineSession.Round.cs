using System.Collections.Generic;
using System.Net;
using UnityEngine;

namespace BoomerangFuOnline.Net
{
    public sealed partial class OnlineSession
    {
        // 过期的两人 Welcome 不能把已经进入三人局的客机改回双人映射。
        // 对战中暂时离线的槽仍由 AI 占用，直到下一次正式压紧槽位。
        private uint _rosterVersion;
        private byte _participants;
        internal System.Func<bool> InMatchSettings;
        internal event System.Action SettingsRosterChanged;

        // 已连接客机可能漏收单次 Welcome，可靠名单必须排在开局配置之前。
        private void SyncSettingsRoster(IPEndPoint newcomer)
        {
            foreach (var pair in _links)
            {
                byte[] packet = NetProtocol.Build(PacketType.SettingsRoster, w =>
                {
                    w.Write(_rosterVersion);
                    w.Write(CommonCharacters());
                    w.Write(_participants);
                    w.Write(_peerSlotMap[pair.Key]);
                    WriteRoster(w);
                    w.Write(pair.Key.Equals(newcomer));
                    w.Write(MatchMode);
                });
                _peer.Send(pair.Key, pair.Value.Enqueue(packet, PendingLevelPathStamp, Time.realtimeSinceStartup));
            }
            SettingsRosterChanged?.Invoke();
            if (HasTeamTable) BroadcastTeams();
        }

        private void ReadSettingsRoster(int round, System.IO.BinaryReader data)
        {
            uint version = data.ReadUInt32();
            int mask = data.ReadInt32();
            int count = data.ReadByte(), slot = data.ReadByte();
            if (!InstallRoster(version, count, slot, mask, data)) return;
            bool enter = data.ReadBoolean();
            int mode = data.ReadInt32();
            if (mode == -2) return;
            if (round > PendingLevelPathStamp)
            {
                PendingLevelPathStamp = round;
                PendingLevelPath = null;
                ResetWorld();
            }
            if (mode >= 0 && MatchMode != mode) { MatchMode = mode; MatchModeSeq++; }
            Plugin.Log.LogInfo($"[设置补入] 人数={count} 槽={slot} 进入={enter} 模式={mode} 前回合={round}");
            if (enter) OnStartMatchSignal?.Invoke();
            else SettingsRosterChanged?.Invoke();
        }
        private void PublishRoster(bool compact)
        {
            int count = SeatEnd;
            if (!compact && WorldReady) count = Mathf.Max(count, _participants);
            _participants = (byte)count;
            SlotMap.Configure(count, 0, LocalCount);
            RemotePlayerId = _remote != null && _peerSlotMap.TryGetValue(_remote, out var first) ? first : LocalCount;
            HasRemoteLobby = _peerLobbyChars.TryGetValue((byte)RemotePlayerId, out int firstChar);
            RemoteLobbyChar = firstChar;
            ++_rosterVersion;
            foreach (var ep in _peerSlotMap.Keys)
            {
                SendWelcome(ep);
                var packet = NetProtocol.Build(PacketType.SettingsRoster, w =>
                {
                    w.Write(_rosterVersion);
                    w.Write(CommonCharacters());
                    w.Write(_participants);
                    w.Write(_peerSlotMap[ep]);
                    WriteRoster(w);
                    w.Write(false);
                    w.Write(-2); // 仅安装名单，不能触发设置页或改变回合
                });
                _peer.Send(ep, _links[ep].Enqueue(packet, PendingLevelPathStamp, Time.realtimeSinceStartup));
            }
        }

        private void SendWelcome(IPEndPoint ep)
        {
            var link = _links[ep];
            _peer.Send(ep, NetProtocol.Build(PacketType.Welcome, w =>
            {
                w.Write(PluginInfo.Version);
                w.Write(_peerSlotMap[ep]);
                w.Write((byte)LocalPlayerId);
                w.Write(_participants);
                w.Write(_room);
                w.Write(link.Id);
                w.Write(link.Epoch);
                w.Write(_rosterVersion);
                w.Write(CommonCharacters());
                WriteRoster(w);
            }));
        }
        private uint _connectionSerial;
        private readonly HashSet<uint> _prepared = new HashSet<uint>();
        internal bool Released { get; private set; }
        internal bool AllPrepared
        {
            get
            {
                foreach (var link in _links.Values)
                    if (!_prepared.Contains(link.Id)) return false;
                return true;
            }
        }

        // 在主机确认消息到达前，三端已拿到同一份回合种子。保持偶数基准和原版坐标排序。
        internal int ResolveSpawnBase(int pointCount)
        {
            if (HasSpawnBase && SpawnBase >= 0 && SpawnBase < pointCount) return SpawnBase;
            int pairs = System.Math.Max(1, pointCount / 2);
            return PendingLevelSeed > 0 ? (PendingLevelSeed % pairs) * 2 : 0;
        }

        internal void ReportPrepared()
        {
            if (Role == NetRole.Client) QueueReliable(NetProtocol.Build(PacketType.SceneReady, null));
        }

        internal void ReleaseRound()
        {
            Released = true;
            QueueReliable(NetProtocol.Build(PacketType.RoundGo, null));
        }

        private byte[] LevelPacket() => NetProtocol.Build(PacketType.LevelPath, w =>
        {
            w.Write(PendingLevelPath);
            w.Write(PendingLevelSeed);
        });

        // 短暂换端点保留原队列。主机已回收连接时，新队列从本回合的状态开始。
        private void SendBaseline(IPEndPoint ep)
        {
            if (!WorldReady || !_links.TryGetValue(ep, out var channel)) return;
            var gm = Singleton<GameManager>.Instance;
            if (gm == null || gm.gameState != GameManager.GameState.Playing) return;
            void Send(byte[] data)
            {
                _peer.Send(ep, channel.Enqueue(data, PendingLevelPathStamp, Time.realtimeSinceStartup));
            }
            Send(LevelPacket());
            foreach (var part in _layoutPackets) Send(part);
            if (HasSpawnBase) Send(NetProtocol.Build(PacketType.SpawnBase, w => w.Write(SpawnBase)));
            foreach (var floor in _floors) Send(FloorPacket(floor.Key, floor.Value));
            foreach (var key in _broken)
                Send(NetProtocol.Build(PacketType.ObstacleBreak, w =>
                {
                    w.Write(0f); w.Write(0f);
                    w.Write(0f); w.Write(1f);
                    w.Write(key);
                }));
            if (Released) Send(NetProtocol.Build(PacketType.RoundGo, null));
            Plugin.Log.LogInfo($"[状态恢复] 回合={PendingLevelPathStamp} 破坏记录={_broken.Count}");
        }
    }
}
