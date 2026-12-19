using System;
using System.Collections.Generic;
using System.IO;

namespace BoomerangFuOnline.Net
{
    // 每位玩家独立确认。保留乱序包，补齐缺口后才按序交付，不让慢端拖住其他玩家。
    internal sealed class OrderedChannel
    {
        internal readonly uint Id, Epoch, Room;
        // 与会话一起迁移，避免端口切换、压紧槽位或复用旧槽时串用地图权限。
        internal MapPacks Maps;
        internal int Characters;
        private uint _sent, _received;
        private readonly Dictionary<uint, Pending> _pending = new Dictionary<uint, Pending>();
        private readonly Dictionary<uint, byte[]> _ahead = new Dictionary<uint, byte[]>();
        private sealed class Pending
        {
            internal byte[] Packet;
            internal float Next;
            internal float Delay;
        }
        internal OrderedChannel(uint id, uint epoch, uint room) { Room = room; Id = id; Epoch = epoch; }
        internal int Outstanding => _pending.Count;
        internal byte[] Enqueue(byte[] packet, int round, float now, bool fastRetry = false)
        {
            uint seq = ++_sent;
            var data = NetProtocol.Build(PacketType.Ordered, w =>
            {
                w.Write(Room);
                w.Write(Id);
                w.Write(Epoch);
                w.Write(seq);
                w.Write(round);
                w.Write(packet);
            });
            _pending.Add(seq, new Pending { Packet = data, Next = now + (fastRetry ? 1f / 30f : 0.10f), Delay = 0.10f });
            return data;
        }

        internal void Tick(float now, Action<byte[]> send)
        {
            int budget = 24;
            foreach (var entry in _pending.Values)
            {
                if (entry.Next > now) continue;
                entry.Delay = Math.Min(0.8f, entry.Delay * 1.5f);
                entry.Next = now + entry.Delay;
                send(entry.Packet);
                if (--budget == 0) break;
            }
        }

        internal void Ack(uint seq) => _pending.Remove(seq);

        internal bool Receive(uint seq, BinaryReader reader, Action<int, PacketType, BinaryReader> deliver)
        {
            int delta = unchecked((int)(seq - _received));
            if (delta <= 0) return true;
            if (delta > 512) return false;
            if (!_ahead.ContainsKey(seq))
            {
                var data = reader.ReadBytes((int)(reader.BaseStream.Length - reader.BaseStream.Position));
                if (data.Length < 4 + NetProtocol.HeaderSize) return false;
                _ahead.Add(seq, data);
            }
            while (_ahead.TryGetValue(_received + 1, out var next))
            {
                int round = BitConverter.ToInt32(next, 0);
                var inner = new byte[next.Length - 4];
                Buffer.BlockCopy(next, 4, inner, 0, inner.Length);
                if (!NetProtocol.TryParse(inner, inner.Length, out var type, out var body))
                    throw new InvalidDataException("有序消息格式错误");
                _ahead.Remove(++_received);
                using (body) deliver(round, type, body);
            }
            return true;
        }
    }

    internal static class NetworkClock
    {
        internal static bool Advance(ref uint last, uint next)
        {
            if (unchecked((int)(next - last)) <= 0) return false;
            last = next;
            return true;
        }

        // 保留不足一个周期的余量。卡顿后每帧最多发送一次，避免补发过期状态。
        internal static bool Due(ref float left, float dt, float interval)
        {
            left -= dt;
            if (left > 0.000001f) return false;
            left = interval + Math.Min(0f, left) % interval;
            return true;
        }
    }
}
