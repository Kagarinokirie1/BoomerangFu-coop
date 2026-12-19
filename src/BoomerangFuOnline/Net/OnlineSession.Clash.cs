using System;
using System.IO;
using UnityEngine;

namespace BoomerangFuOnline.Net
{
    internal enum ClashKind : byte { None, Melee, Disc, ChargedDisc }

    public sealed partial class OnlineSession
    {
        internal event Action<ClashKind, Vector2, float, Color, bool> OnClash;

        // 只发送原版确认的主光线。沿用有序消息的房间、连接、轮次和序号，不纳入重连状态。
        internal void SendClash(ClashKind kind, Vector2 point, float angle, Color color, bool freeze)
        {
            if (Role != NetRole.Host || !Connected || !WorldReady) return;
            QueueReliable(NetProtocol.Build(PacketType.Clash, w =>
            {
                w.Write((byte)kind);
                w.Write(point.x);
                w.Write(point.y);
                w.Write(angle);
                w.Write((byte)Mathf.Clamp(Mathf.RoundToInt(color.r * 255f), 0, 255));
                w.Write((byte)Mathf.Clamp(Mathf.RoundToInt(color.g * 255f), 0, 255));
                w.Write((byte)Mathf.Clamp(Mathf.RoundToInt(color.b * 255f), 0, 255));
                w.Write((byte)Mathf.Clamp(Mathf.RoundToInt(color.a * 255f), 0, 255));
                w.Write(freeze);
            }), fastRetry: true);
        }

        private void ReadClash(BinaryReader r)
        {
            if (r.BaseStream.Length - r.BaseStream.Position != 18) return;
            var kind = (ClashKind)r.ReadByte();
            float x = r.ReadSingle(), y = r.ReadSingle(), angle = r.ReadSingle();
            if (kind < ClashKind.Melee || kind > ClashKind.ChargedDisc ||
                !(Math.Abs(x) < 10000 && Math.Abs(y) < 10000 && Math.Abs(angle) <= 360)) return;
            var color = new Color(r.ReadByte() / 255f, r.ReadByte() / 255f, r.ReadByte() / 255f, r.ReadByte() / 255f);
            OnClash?.Invoke(kind, new Vector2(x, y), angle, color, r.ReadBoolean());
        }
    }
}
