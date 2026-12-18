using System;
using System.Collections.Generic;
using System.Globalization;
using System.Net;
using UnityEngine;

namespace BoomerangFuOnline.Net
{
    internal interface ISessionPeer
    {
        int LocalPort { get; }
        void Send(IPEndPoint target, byte[] data);
        bool TryDequeue(out ReceivedPacket packet);
        void Stop();
    }

    // 仅由原版 Steam 回调和收包接口提供账号。协议正文里的名字、槽号均不用于识别账号。
    internal interface ISteamPackets
    {
        bool IsFriend(ulong user);
        bool Accept(ulong user);
        bool Read(int channel, byte[] buffer, out int length, out ulong user);
        bool Send(int channel, ulong user, byte[] data, bool reliable);
        void Close(int channel, ulong user);
        void EndRoom();
    }

    internal readonly struct SteamRoom
    {
        internal const string Prefix = "+bfo_join ";
        internal readonly ulong Host;
        internal readonly int Channel;
        internal SteamRoom(ulong host, int channel) { Host = host; Channel = channel; }
        internal string Connect => FormattableString.Invariant($"{Prefix}{Host}-{Channel}-{PluginInfo.Version}");

        internal static bool TryParse(string text, ulong from, out SteamRoom room)
        {
            room = default;
            if (text == null || text.Length > 96 || !text.StartsWith(Prefix, StringComparison.Ordinal)) return false;
            var parts = text.Substring(Prefix.Length).Split('-');
            if (parts.Length != 3 || parts[2] != PluginInfo.Version ||
                !ulong.TryParse(parts[0], NumberStyles.None, CultureInfo.InvariantCulture, out ulong host) ||
                host == 0 || (from != 0 && host != from) ||
                !int.TryParse(parts[1], NumberStyles.None, CultureInfo.InvariantCulture, out int channel) ||
                channel <= 0) return false;
            var parsed = new SteamRoom(host, channel);
            if (parsed.Connect != text) return false;
            room = parsed;
            return true;
        }
    }

    internal sealed class SteamPeer : ISessionPeer
    {
        private readonly ISteamPackets _api;
        private readonly Dictionary<ulong, IPEndPoint> _users = new Dictionary<ulong, IPEndPoint>();
        private readonly Dictionary<IPEndPoint, ulong> _addresses = new Dictionary<IPEndPoint, ulong>();
        private readonly Dictionary<ulong, float> _pending = new Dictionary<ulong, float>();
        private readonly byte[] _buffer = new byte[NetProtocol.MaxPayload + NetProtocol.HeaderSize];
        private int _serial;
        private bool _closed;
        private float _nextWarning;
        internal readonly SteamRoom Room;
        internal readonly IPEndPoint Host;
        internal IEnumerable<ulong> Users => _users.Keys;
        private UdpPeer _udp;
        private bool _udpFirst;
        public int LocalPort => _udp?.LocalPort ?? 0;

        internal bool OpenUdp(int port, bool localTest)
        {
            if (_closed || Host != null || _udp != null || port < 0 || port > 65535) return false;
            var udp = new UdpPeer();
            if (!udp.Start(port, localTest)) return false;
            _udp = udp;
            Plugin.Log.LogInfo($"[Steam] 混合房 UDP 端口={LocalPort} 仅本机={localTest}");
            return true;
        }

        // UdpPeer 仅使用 IPv4。Steam 内部编号使用 IPv6 回环，避免与真实 UDP 来源重合。
        internal static bool IsSteamEndpoint(IPEndPoint ep) => ep.Address.Equals(IPAddress.IPv6Loopback);

        internal SteamPeer(ISteamPackets api, SteamRoom room, bool hosting)
        {
            _api = api;
            Room = room;
            if (!hosting) Host = Bind(room.Host);
        }

        // 仅作为会话字典的键，不绑定系统端口，也不把账号写到日志里。
        private IPEndPoint Bind(ulong user)
        {
            IPEndPoint ep;
            do { ep = new IPEndPoint(IPAddress.IPv6Loopback, _serial = _serial % 65535 + 1); }
            while (_addresses.ContainsKey(ep));
            _users.Add(user, ep);
            _addresses.Add(ep, user);
            return ep;
        }

        internal void Request(ulong user)
        {
            if (_closed || (Host != null && user != Room.Host) || !_api.IsFriend(user)) return;
            if (!_users.ContainsKey(user) && _users.Count >= SlotMap.MaxSlots - 1) return;
            if (_api.Accept(user) && !_users.ContainsKey(user))
            {
                Bind(user);
                _pending[user] = Time.realtimeSinceStartup + 15f;
            }
        }

        internal void Confirm(IPEndPoint ep)
        {
            if (_addresses.TryGetValue(ep, out ulong user)) _pending.Remove(user);
        }

        internal void Forget(IPEndPoint ep)
        {
            if (!_addresses.TryGetValue(ep, out ulong user)) return;
            _addresses.Remove(ep);
            _users.Remove(user);
            _pending.Remove(user);
            _api.Close(Room.Channel, user);
        }

        internal void CheckGuests(Action<IPEndPoint> removed)
        {
            foreach (ulong user in new List<ulong>(_users.Keys))
            {
                var ep = _users[user];
                if (_pending.TryGetValue(user, out float until))
                {
                    if (Time.realtimeSinceStartup >= until) Forget(ep);
                }
                else if (!_api.IsFriend(user)) removed(ep);
            }
        }

        internal bool Reconnect()
        {
            if (_closed || Host == null || !_addresses.ContainsKey(Host)) return false;
            _api.Close(Room.Channel, Room.Host);
            Plugin.Log.LogInfo("[Steam] 重新建立好友线路，保留原槽位与待确认事件");
            return true;
        }

        public void Send(IPEndPoint target, byte[] data)
        {
            if (_closed || target == null) return;
            if (!IsSteamEndpoint(target))
            {
                _udp?.Send(target, data);
                return;
            }
            if (!_addresses.TryGetValue(target, out ulong user)) return;
            // 旧版接口的非可靠消息上限为 1200 字节。大包由 Steam 拆分，正常快照不排队等确认。
            if (!_api.Send(Room.Channel, user, data, data.Length > 1200) && Time.realtimeSinceStartup >= _nextWarning)
            {
                _nextWarning = Time.realtimeSinceStartup + 5f;
                Plugin.Log.LogWarning("[Steam] 发送失败，等待线路恢复");
            }
        }

        public bool TryDequeue(out ReceivedPacket packet)
        {
            packet = default;
            if (_closed) return false;
            if (_udp == null) return TrySteam(out packet);
            // 两条线路轮流优先，单侧积压时另一侧仍可使用每帧的收包预算。
            _udpFirst = !_udpFirst;
            return _udpFirst
                ? _udp.TryDequeue(out packet) || TrySteam(out packet)
                : TrySteam(out packet) || _udp.TryDequeue(out packet);
        }

        private bool TrySteam(out ReceivedPacket packet)
        {
            packet = default;
            for (int i = 0; i < 16 && _api.Read(Room.Channel, _buffer, out int size, out ulong user); i++)
            {
                if (size < NetProtocol.HeaderSize || size > _buffer.Length || _buffer[0] != NetProtocol.Version) continue;
                bool hello = _buffer[1] == (byte)PacketType.Hello;
                if (!_users.TryGetValue(user, out var ep))
                {
                    // Steam 可能复用已接受的会话，重新加入时不保证再次触发请求回调。
                    if (Host != null || !hello || _users.Count >= SlotMap.MaxSlots - 1 || !_api.IsFriend(user)) continue;
                    ep = Bind(user);
                    _pending[user] = Time.realtimeSinceStartup + 15f;
                }
                if (_pending.ContainsKey(user) && !hello) continue;
                // PumpInbox 在下一次读包前完成解析。
                packet = new ReceivedPacket { From = ep, Data = _buffer, Length = size };
                return true;
            }
            return false;
        }

        public void Stop()
        {
            if (_closed) return;
            _closed = true;
            _udp?.Stop();
            _udp = null;
            foreach (var ep in new List<IPEndPoint>(_addresses.Keys)) Forget(ep);
            _api.EndRoom();
        }
    }
}