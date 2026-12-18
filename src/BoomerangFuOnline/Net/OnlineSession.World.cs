using System.Collections.Generic;
using System.IO;
using UnityEngine;

namespace BoomerangFuOnline.Net
{
    public sealed partial class OnlineSession
    {
        private readonly HashSet<string> _broken = new HashSet<string>();
        private uint _obstacleTick, _doorTick;
        internal bool HasSwitchEvents => _switchFlips.Count > 0;
        internal struct Pose
        {
            public uint Tick;
            public float X, Y, Angle;
        }
        private readonly Dictionary<uint, Pose> _obstacles = new Dictionary<uint, Pose>();
        internal bool TryPose(uint id, out Pose pose) => _obstacles.TryGetValue(id, out pose);

        internal void SendObstacleState(uint[] keys, float[] data, int count)
        {
            ++_obstacleTick;
            for (int i = 0; i < count; i += WorldCodec.Batch)
                SendAll(WorldCodec.Pack(_room, PendingLevelPathStamp, _obstacleTick,
                    keys, data, i, System.Math.Min(WorldCodec.Batch, count - i)));
        }

        private bool ReadWorldHeader(BinaryReader r)
        {
            return Role == NetRole.Client && r.ReadUInt32() == _room &&
                   r.ReadInt32() == PendingLevelPathStamp && PendingLevelPathStamp > 0;
        }

        private void ReadObstacles(BinaryReader r)
        {
            if (!ReadWorldHeader(r)) return;
            uint tick = r.ReadUInt32();
            int n = r.ReadByte();
            for (int i = 0; i < n; i++)
            {
                uint key = r.ReadUInt32();
                float angle = r.ReadInt16() / 10f;
                float x = r.ReadSingle(), y = r.ReadSingle();
                _obstacles.TryGetValue(key, out var pose);
                if (!NetworkClock.Advance(ref pose.Tick, tick)) continue;
                pose.X = x;
                pose.Y = y;
                pose.Angle = angle;
                _obstacles[key] = pose;
            }
            ObstacleSeq++;
            _lastRecvTime = Time.realtimeSinceStartup;
        }

        internal struct DoorPose
        {
            internal uint Tick;
            internal bool Closed, Solid, Visible;
            internal float Z;
        }
        private readonly Dictionary<uint, DoorPose> _doors = new Dictionary<uint, DoorPose>();
        internal bool TryDoor(uint id, out DoorPose pose) => _doors.TryGetValue(id, out pose);

        internal void SendDoors(Dictionary<uint, MovingDoor> doors)
        {
            ++_doorTick;
            foreach (var pair in doors)
            {
                var door = pair.Value;
                if (door == null || !door.doorCollider || !door.doorRenderer) continue;
                SendAll(NetProtocol.Build(PacketType.DoorState, w =>
                {
                    w.Write(_room);
                    w.Write(PendingLevelPathStamp);
                    w.Write(_doorTick);
                    w.Write(pair.Key);
                    w.Write(door.isClosed);
                    w.Write(door.doorCollider.enabled);
                    w.Write(door.doorRenderer.enabled);
                    w.Write(door.transform.localPosition.z);
                }));
            }
        }

        private void ReadDoors(BinaryReader r)
        {
            if (!ReadWorldHeader(r)) return;
            uint tick = r.ReadUInt32(), id = r.ReadUInt32();
            _doors.TryGetValue(id, out var state);
            if (!NetworkClock.Advance(ref state.Tick, tick)) return;
            state.Closed = r.ReadBoolean();
            state.Solid = r.ReadBoolean();
            state.Visible = r.ReadBoolean();
            state.Z = r.ReadSingle();
            _doors[id] = state;
        }
    }
}
