using System.Collections.Generic;
using System.IO;

namespace BoomerangFuOnline.Net
{
    public sealed partial class OnlineSession
    {
        // 通道已保证回合隔离、有序、去重。收齐尾包才允许改动场景。
        private readonly List<byte[]> _layoutPackets = new List<byte[]>();
        private readonly HashSet<uint> _layoutKeys = new HashSet<uint>();
        internal HashSet<uint> HideLayout { get; private set; }
        internal ushort HideRoots { get; private set; }

        private void ResetLayout()
        {
            _layoutPackets.Clear();
            _layoutKeys.Clear();
            HideLayout = null;
            HideRoots = 0;
        }

        internal void PublishLayout(ushort roots, List<uint> keys)
        {
            ResetLayout();
            for (int i = 0; ; i += 240)
            {
                int count = System.Math.Min(240, keys.Count - i);
                var part = NetProtocol.Build(PacketType.HideLayout, w =>
                {
                    w.Write(i == 0);
                    w.Write(i + count == keys.Count);
                    w.Write(roots);
                    w.Write((byte)count);
                    for (int j = 0; j < count; j++) w.Write(keys[i + j]);
                });
                _layoutPackets.Add(part);
                QueueReliable(part);
                if (i + count == keys.Count) break;
            }
        }

        private void ReceiveLayout(BinaryReader r)
        {
            if (r.ReadBoolean()) ResetLayout();
            bool last = r.ReadBoolean();
            HideRoots = r.ReadUInt16();
            int count = r.ReadByte();
            for (int i = 0; i < count; i++) _layoutKeys.Add(r.ReadUInt32());
            if (last) HideLayout = new HashSet<uint>(_layoutKeys);
        }
    }
}
