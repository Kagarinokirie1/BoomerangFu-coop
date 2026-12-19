using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace BoomerangFuOnline.Net
{
    public sealed partial class OnlineSession
    {
        // 引用最近的主机时间，不比较两台机器的本地时钟。长断流恢复后不补做陈旧动作。
        internal bool SendClientTeleport(ushort id, int local = 0)
        {
            if (Role != NetRole.Client || !Connected || !WorldReady || id == 0 || LatestSnapshot == null) return false;
            QueueReliable(NetProtocol.Build(PacketType.ClientTeleport, w =>
            {
                WriteSeat(w, local);
                w.Write(id);
                w.Write(LatestSnapshot.SentTime);
            }));
            return true;
        }

        private void ReceiveTeleport(byte slot, BinaryReader data)
        {
            ushort id = data.ReadUInt16();
            float age = Time.realtimeSinceStartup - data.ReadSingle();
            if (id == 0 || !(age >= 0f && age <= 1.5f)) return;
            Runtime.NetSyncBehaviour.OnPeerTeleport(slot, id);
        }

        // 一个回合内只前进。积压的同一块直接追到最新阶段，不同块互不覆盖。
        internal enum FloorPhase : byte { Idle, Warning, Falling, Fallen }
        private readonly Dictionary<string, FloorPhase> _floors = new Dictionary<string, FloorPhase>();
        private readonly Queue<string> _dirtyFloors = new Queue<string>();

        private static byte[] FloorPacket(string key, FloorPhase phase) =>
            NetProtocol.Build(PacketType.FloorFall, w => { w.Write(key); w.Write((byte)phase); });

        private bool AdvanceFloor(string key, FloorPhase phase)
        {
            if (string.IsNullOrEmpty(key) || phase <= FloorPhase.Idle || phase > FloorPhase.Fallen ||
                _floors.TryGetValue(key, out var previous) && previous >= phase) return false;
            _floors[key] = phase;
            return true;
        }

        internal void SendFloorFall(string key, FloorPhase phase)
        {
            if (Role == NetRole.Host && Connected && WorldReady && AdvanceFloor(key, phase))
                QueueReliable(FloorPacket(key, phase));
        }

        private void ReceiveFloor(BinaryReader data)
        {
            var key = data.ReadString();
            if (AdvanceFloor(key, (FloorPhase)data.ReadByte()) && !_dirtyFloors.Contains(key))
                _dirtyFloors.Enqueue(key);
        }

        internal bool NextFloor(out string key, out FloorPhase phase)
        {
            key = null;
            phase = default;
            if (!WorldReady || _dirtyFloors.Count == 0) return false;
            key = _dirtyFloors.Dequeue();
            phase = _floors[key];
            return true;
        }
    }
}
