using System;
using System.IO;

namespace BoomerangFuOnline.Net
{
    internal static class WorldCodec
    {
        // 4 字节包头，房间、回合、帧号各 4 字节，计数 1 字节，每项 14 字节。
        internal const int Batch = (1200 - 17) / 14;
        internal static uint Key(string path)
        {
            uint hash = 2166136261;
            foreach (char c in path) hash = unchecked((hash ^ c) * 16777619);
            return hash;
        }

        internal static byte[] Pack(uint room, int round, uint tick, uint[] keys, float[] data, int start, int count)
        {
            if (count < 1 || count > Batch) throw new ArgumentOutOfRangeException(nameof(count));
            return NetProtocol.Build(PacketType.ObstacleState, w =>
            {
                w.Write(room);
                w.Write(round);
                w.Write(tick);
                w.Write((byte)count);
                for (int i = start; i < start + count; i++)
                {
                    w.Write(keys[i]);
                    w.Write((short)Math.Round(data[i * 3 + 2] * 10));
                    w.Write(data[i * 3]);
                    w.Write(data[i * 3 + 1]);
                }
            });
        }
    }
}
