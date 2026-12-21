using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using UnityEngine;

namespace BoomerangFuOnline.Net
{
    public sealed partial class OnlineSession
    {
        private bool OpenUdp(int port)
        {
            var udp = new UdpPeer();
            if (!udp.Start(port)) return false;
            _peer = udp;
            return true;
        }

        public bool StartHost(int port, string localName)
        {
            StopInternal();
            if (!OpenUdp(port))
            {
                return false;
            }
            Plugin.Log.LogInfo($"已开设主机，监听 UDP {port}");
            return BeginHost(localName);
        }

        internal bool StartSteam(SteamPeer peer, string localName, int? udpPort = null, bool localTest = false)
        {
            if (Role != NetRole.None) return false;
            StopInternal();
            if (udpPort.HasValue && !peer.OpenUdp(udpPort.Value, localTest)) return false;
            _peer = peer;
            Plugin.Log.LogInfo(peer.Host == null ? "[Steam] 已开设好友房" : "[Steam] 正在加入好友房");
            return peer.Host == null ? BeginHost(localName) : BeginClient(peer.Host, localName);
        }

        private bool BeginHost(string localName)
        {
            _room = (uint)(Guid.NewGuid().GetHashCode() & 0x7fffffff) | 1u;
            Role = NetRole.Host;
            _width[0] = (byte)LocalCount;
            SlotMap.Configure(LocalCount, 0, LocalCount);
            LocalPlayerId = 0;
            RemotePlayerId = LocalCount;
            LocalName = localName ?? string.Empty;
            _remote = null;
            Connected = false;
            return true;
        }

        public bool StartClient(string address, int port, string localName)
        {
            if (Role == NetRole.Client && (Connected || _remote != null))
            {
                Plugin.Log.LogInfo("[联机] 已经是客机（连接中/已连接），忽略重复的「加入主机」");
                return false;
            }
            StopInternal();
            if (!IPAddress.TryParse(address, out var ip))
            {
                try
                {
                    var addresses = Dns.GetHostAddresses(address);
                    if (addresses.Length == 0)
                    {
                        Plugin.Log.LogError("解析不到主机地址：" + address);
                        return false;
                    }
                    ip = addresses[0];
                }
                catch (Exception ex)
                {
                    Plugin.Log.LogError("解析主机地址失败：" + ex.Message);
                    return false;
                }
            }
            if (!OpenUdp(0)) return false;
            return BeginClient(new IPEndPoint(ip, port), localName);
        }

        private bool BeginClient(IPEndPoint remote, string localName)
        {
            _sessionStartedAt = Time.realtimeSinceStartup;
            _clientId = (uint)(Guid.NewGuid().GetHashCode() & 0x7fffffff) | 1u;
            Role = NetRole.Client;
            LocalPlayerId = 1;
            RemotePlayerId = 0;
            LocalName = localName ?? string.Empty;
            _remote = remote;
            Connected = false;
            _helloRetryTimer = 0f;
            Plugin.Log.LogInfo($"正在连接 {_remote} ……");
            return true;
        }

        public void Stop()
        {
            if (Connected)
            {
                try { SendGoodbye(); } catch { }
            }
            StopInternal();
        }

        private void StopInternal()
        {
            RequiredMaps = null;
            MapJoinRejected = false;
            CharacterJoinRejected = false;
            RequiredCharacters = 0;
            _roomCharacters = AllCharacters;
            _hatCharacters = 0;
            _clientSlots.Clear();   // 2.25.94：会话 id 映射跟着会话一起清
            _peer.Stop();
            if (Steam != null) _peer = new UdpPeer();
            ResetDelivery();
            Role = NetRole.None;
            Connected = false;
            _remote = null;
            LatestSnapshot = null;
            // 2.25.12：断开就把房间人数复位成 2 人局，
            // 否则下一局没客机时 QuickMatch 还会按上一次的人数建出幽灵槽。
            SlotMap.Configure(2, 0, 1);
            SeatsRejected = false;
            _departed.Clear();
            Array.Clear(_width, 0, _width.Length);
            FirstSlot = 0;
            HasRemoteLobby = false;
            _peerLobbyChars.Clear();
            _peerHats.Clear();
            _joinOrder.Clear();
            CpuCount = 0;
            Array.Clear(_cpu, 0, _cpu.Length);
            Array.Clear(_matchHats, 0, _matchHats.Length);
            _peerNames.Clear();

            _peerSlotMap.Clear();
            _peerInputs.Clear();
            _peerInputSeqs.Clear();
            _peerLastRecv.Clear();
            _extraRemotes.Clear();
            for (int i = 0; i < _handsLastSent.Length; i++)
            {
                _handsLastSent[i] = default(HandsSlotState);
            }
            MatchChars.Clear();
            MatchMode = -1;
            MatchModeSeq++;
            HasTeamTable = false;
            ClearTeams();
            LobbySlotCount = 0;
            HasLobbyState = false;
            PendingLevelPath = null;
            PendingLevelPathStamp = 0;
            PendingLevelList = null;
            PendingLevelListStamp = 0;
            _listStamp = -1;
            _listBuf = null;
            _listGot = null;
            _listTotal = 0;
            SnapshotSeq = 0;
            LastSnapshotAt = -1f;   // 2.25.118：跨会话不能留旧值（旧值会让停滞检测立刻误判）
            ScoreSeq = 0;
            PeerScoreCount = 0;
        }

        private sealed class InputStream
        {
            internal InputFrame Last, Previous;
            internal ushort Sequence;
            internal int Count;
            internal readonly WalkHistory Walk = new WalkHistory();
        }
        private readonly InputStream[] _streams = Array.ConvertAll(new byte[SlotMap.MaxSlots], _ => new InputStream());
        internal WalkHistory WalkFor(int local) => _streams[local].Walk;

        public void SendInput(InputFrame frame, int local = 0)
        {
            if (!Connected || _remote == null || !IsLocal(local)) return;
            var input = _streams[local];
            ushort seq = ++input.Sequence;
            if (Role == NetRole.Client) input.Walk.Add(seq, frame, Time.realtimeSinceStartup);
            InputFrame h1 = input.Last;
            InputFrame h2 = input.Previous;
            ushort s1 = (ushort)(seq - 1);
            ushort s2 = (ushort)(seq - 2);
            int have = input.Count;

            SendAll(NetProtocol.Build(PacketType.Input, w =>
            {
                w.Write(_room);
                w.Write(PendingLevelPathStamp);
                WriteRoute(w);
                WriteSeat(w, local);
                frame.Write(w);
                w.Write(seq);
                if (have >= 1)
                {
                    w.Write(s1);
                    h1.Write(w);
                }
                if (have >= 2)
                {
                    w.Write(s2);
                    h2.Write(w);
                }
            }));
            PacketsSent++;

            InputSent?.Invoke(seq);
            input.Previous = input.Last;
            input.Last = frame;
            if (input.Count < 2)
            {
                input.Count++;
            }
        }

        public void SendSnapshot(WorldSnapshot snapshot)
        {
            if (Role != NetRole.Host || !Connected)
            {
                return;
            }
            // ★ 2.25.13：**快照必须广播给所有客机。**
            //
            // 以前只发给 _remote（= 槽 1 的那个端点），于是第二个客机永远收不到快照：
            // 面板上就是"已连接但还没收到快照 / 快照 0"，画面停在出生点（七期 4.1 的现象之一）。
            if (_remote == null && _extraRemotes.Count == 0)
            {
                return;
            }
            for (int i = 0; i < snapshot.PlayerCount; i++)
                if (_peerInputConsumed.TryGetValue(snapshot.Players[i].Id, out var ack))
                    snapshot.Players[i].InputAck = ack;
            snapshot.Tick = ++_sentSnapshot;
            snapshot.SentTime = Time.realtimeSinceStartup;
            SendAll(NetProtocol.Build(PacketType.Snapshot, w =>
            {
                w.Write(_room);
                w.Write(PendingLevelPathStamp);
                snapshot.Write(w);
            }));
            PacketsSent++;
        }

        /// <summary>主机把整局的关卡顺序发给客机（连发几次防丢包）。</summary>
        public void BroadcastLevelList(string[] names)
        {
            if (Role != NetRole.Host || !Connected || _remote == null || names == null)
            {
                return;
            }
            // 上限原来是 64，可实际关卡池有 79 张，会被截断成半边列表。
            // count 是 byte，取 255 封顶。
            int count = Mathf.Min(names.Length, 255);
            int stamp = ++_levelListSeq;

            // ★ 2.25.45（协议 v14）：**分块**。
            //
            // 整张表 78 张约 2.3 KB，一个 UDP 报文发出去：本机回环没问题，
            // 一过内网穿透（公网 MTU 1500、节点还会丢大包）就必丢 ——
            // 客机等不到关卡信息、主机等不到客机发包，两边几乎同时超时断开。
            // 预算 900 字节，留出包头与网络层余量。
            const int Budget = 900;
            int offset = 0;
            int chunks = 0;
            while (offset < count)
            {
                int start = offset;
                int used = 10;          // stamp(4) + total(2) + offset(1) + n(1) + 余量
                int n = 0;
                while (start + n < count)
                {
                    string nm = names[start + n] ?? string.Empty;
                    int need = 1 + System.Text.Encoding.UTF8.GetByteCount(nm);   // BinaryWriter 的 7-bit 长度前缀
                    if (n > 0 && used + need > Budget)
                    {
                        break;
                    }
                    used += need;
                    n++;
                }
                if (n <= 0)
                {
                    n = 1;
                }
                int startIdx = start;
                int take = n;
                var packet = NetProtocol.Build(PacketType.LevelList, w =>
                {
                    w.Write(stamp);
                    w.Write((ushort)count);
                    w.Write((byte)startIdx);
                    w.Write((byte)take);
                    for (int i = 0; i < take; i++)
                    {
                        w.Write(names[startIdx + i] ?? string.Empty);
                    }
                });
                for (int i = 0; i < 3; i++)
                {
                    SendAll(packet);
                }
                chunks++;
                offset += take;
            }
            Plugin.Log.LogInfo("[关卡同步] 关卡表已分块下发：" + count + " 张 / " + chunks + " 块");
        }
    }
}
