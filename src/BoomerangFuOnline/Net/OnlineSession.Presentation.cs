using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using UnityEngine;

namespace BoomerangFuOnline.Net
{
    public sealed partial class OnlineSession
    {
        public struct DecoyNet
        {
            public byte OwnerSlot, Flags, Hands;
            public uint Life;
            public float X, Y, Rot;
        }

        public readonly List<DecoyNet> PeerDecoys = new List<DecoyNet>(SlotMap.MaxSlots);
        public uint PeerDecoySeq { get; private set; }
        public byte CrownSlots { get; private set; }
        private uint _decoyTick, _scoreTick, _scoreReceived, _decoyReceived;
        private uint _powerTick, _powerReceived;
        internal bool HasPowerupFrame => _powerReceived != 0;
        private readonly Dictionary<int, Vector2> _respawns = new Dictionary<int, Vector2>();

        private readonly HashSet<int> _rescues = new HashSet<int>();
        internal bool IsRescue(int slot) => _rescues.Contains(slot);

        internal bool PeekRespawn(int slot, out Vector2 pos) => _respawns.TryGetValue(slot, out pos);

        internal bool TakeRespawn(int slot, out Vector2 pos)
        {
            if (!_respawns.TryGetValue(slot, out pos)) return false;
            _respawns.Remove(slot);
            _rescues.Remove(slot);
            return true;
        }

        // 大厅切新比赛时，旧回合的状态不能再参与新比赛。
        internal void EndPresentation()
        {
            LoadedRound = 0;
            ResetPresentation();
        }

        internal readonly Dictionary<byte, ScoreEntry> BeforeTally = new Dictionary<byte, ScoreEntry>();

        private void ResetPresentation()
        {
            _decoyTick = _scoreTick = _scoreReceived = _decoyReceived = 0;
            _powerTick = _powerReceived = 0;
            _respawns.Clear();
            _rescues.Clear();
            PowerupCount = 0;
            PeerDecoySeq = 0;
            PeerDecoys.Clear();
            BeforeTally.Clear();
            PeerScoreCount = 0;
            CrownSlots = 0;
            Array.Clear(PeerScores, 0, PeerScores.Length);
        }

        private void WritePresentationHeader(BinaryWriter w, uint tick, int count)
        {
            w.Write(_room);
            w.Write(PendingLevelPathStamp);
            w.Write(tick);
            w.Write((byte)count);
        }

        // 在替换现有列表前检查整包长度。空列表同样有序，表示已经全部消失。
        private int ReadPresentationHeader(IPEndPoint from, BinaryReader r, ref uint last, int stride, int extra, int limit = SlotMap.MaxSlots)
        {
            if (!Equals(_remote, from) || !ReadWorldHeader(r)) return -1;
            uint tick = r.ReadUInt32();
            int count = r.ReadByte();
            if (count > limit || r.BaseStream.Length - r.BaseStream.Position != count * stride + extra ||
                !NetworkClock.Advance(ref last, tick)) return -1;
            _lastRecvTime = Time.realtimeSinceStartup;
            return count;
        }

        public void SendDecoyStates(List<DecoyNet> list)
        {
            if (Role != NetRole.Host || !Connected || !WorldReady || list == null) return;
            int count = Math.Min(list.Count, SlotMap.MaxSlots);
            SendAll(NetProtocol.Build(PacketType.DecoyState, w =>
            {
                WritePresentationHeader(w, ++_decoyTick, count);
                for (int i = 0; i < count; i++)
                {
                    var d = list[i];
                    w.Write(d.OwnerSlot); w.Write(d.Life);
                    w.Write(d.Flags); w.Write(d.Hands);
                    w.Write(d.X); w.Write(d.Y); w.Write(d.Rot);
                }
            }));
            PacketsSent++;
        }

        private void ReadDecoys(IPEndPoint from, BinaryReader r)
        {
            int count = ReadPresentationHeader(from, r, ref _decoyReceived, 19, 0);
            if (count < 0) return;
            PeerDecoys.Clear();
            for (int i = 0; i < count; i++)
            {
                var d = new DecoyNet
                {
                    OwnerSlot = r.ReadByte(), Life = r.ReadUInt32(),
                    Flags = r.ReadByte(), Hands = r.ReadByte(),
                    X = r.ReadSingle(), Y = r.ReadSingle(), Rot = r.ReadSingle()
                };
                if (d.OwnerSlot < SlotMap.MaxSlots) PeerDecoys.Add(d);
            }
            PeerDecoySeq = _decoyReceived;
        }

        public void SendScores(ScoreEntry[] entries, int count, byte crownSlots, bool final = false)
        {
            if (Role != NetRole.Host || !Connected || !WorldReady || entries == null) return;
            int n = Math.Min(SlotMap.MaxSlots, Math.Min(count, entries.Length));
            var packet = NetProtocol.Build(PacketType.Scores, w =>
            {
                WritePresentationHeader(w, ++_scoreTick, n);
                w.Write(crownSlots);
                for (int i = 0; i < n; i++)
                {
                    var row = entries[i];
                    w.Write(row.Id); w.Write(row.Points); w.Write(row.Suicides);
                    w.Write(row.TeamKills); w.Write(row.Total);
                }
            });
            // 结算表与普通比分共用递增序号，旧的无序包无法再覆盖它。
            if (final) QueueReliable(packet);
            else SendAll(packet);
        }

        private void ReadScores(IPEndPoint from, BinaryReader r)
        {
            int count = ReadPresentationHeader(from, r, ref _scoreReceived, 17, 1);
            if (count < 0) return;
            CrownSlots = r.ReadByte();
            PeerScoreCount = count;
            for (int i = 0; i < count; i++)
                PeerScores[i] = new ScoreEntry
                {
                    Id = r.ReadByte(), Points = r.ReadInt32(), Suicides = r.ReadInt32(),
                    TeamKills = r.ReadInt32(), Total = r.ReadInt32()
                };
            ScoreSeq++;
        }
    }
}
