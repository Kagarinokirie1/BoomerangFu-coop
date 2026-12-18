using System;
using System.IO;

namespace BoomerangFuOnline.Net
{
    // 只传影响本场对战的设置，不传玩家本地偏好和地图列表。
    [Flags]
    public enum MatchFlags : ushort
    {
        Survival = 1, Throw = 2, Retrieve = 4, Steal = 8, DashDisarm = 16, Swap = 32,
        PublicOnDeath = 64, Knockback = 128, Homing = 256, AutoBalance = 512
    }

    public struct MatchModifiers
    {
        public MatchFlags Flags;
        public byte Frequency, EdgeProtection;
        public float SuddenDeath;

        internal void Write(BinaryWriter w)
        {
            w.Write((ushort)Flags);
            w.Write(Frequency);
            w.Write(EdgeProtection);
            w.Write(SuddenDeath);
        }

        internal static MatchModifiers Read(BinaryReader r)
        {
            var value = new MatchModifiers
            {
                Flags = (MatchFlags)r.ReadUInt16(),
                Frequency = r.ReadByte(),
                EdgeProtection = r.ReadByte(),
                SuddenDeath = r.ReadSingle()
            };
            if ((ushort)value.Flags > 1023 || value.Frequency > 2 || value.EdgeProtection > 2 ||
                float.IsNaN(value.SuddenDeath) || float.IsInfinity(value.SuddenDeath))
                throw new InvalidDataException("对战规则无效");
            return value;
        }
    }
}
