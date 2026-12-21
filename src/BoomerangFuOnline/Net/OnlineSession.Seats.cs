using System;
using System.IO;
using System.Net;
using System.Collections.Generic;

namespace BoomerangFuOnline.Net
{
    public sealed partial class OnlineSession
    {
        // 两张路由表仅保存每端的起始槽。宽度随连接迁移，绝不以端口为身份。
        internal int LocalCount { get; private set; } = 1;
        internal byte FirstSlot { get; private set; }
        internal bool SeatsRejected { get; private set; }
        internal uint RosterVersion => _rosterVersion;
        internal bool IsLocal(int id) => id >= 0 && id < LocalCount;
        internal bool Owns(int slot) => IsLocal(slot - FirstSlot);
        private readonly byte[] _width = new byte[SlotMap.MaxSlots];
        private readonly HashSet<uint> _departed = new HashSet<uint>();
        internal Func<int, int> ReadSelection;
        internal int ActivePlayers
        {
            get
            {
                int n = 0;
                foreach (var size in _width) n += size;
                return n;
            }
        }

        internal bool SetLocalCount(int count)
        {
            if (Role != NetRole.None || count < 1 || count >= SlotMap.MaxSlots) return false;
            LocalCount = count;
            return true;
        }

        private byte FindBlock(int size, IPEndPoint replacing)
        {
            // 大厅先压紧再追加。局中优先补原来的空位，不能把重连的客机放进不存在的新角色。
            for (int start = LocalCount; start + size <= SlotMap.MaxSlots; start++)
            {
                bool free = true;
                for (int i = start; i < start + size; i++)
                    if (_cpu[i] != 0) { free = false; break; }
                if (!free) continue;
                foreach (var pair in _peerSlotMap)
                    if (!pair.Key.Equals(replacing) && start < pair.Value + _width[pair.Value] &&
                        start + size > pair.Value) { free = false; break; }
                if (free) return (byte)start;
            }
            return 0;
        }

        private bool BelongsTo(IPEndPoint ep, int slot) =>
            _peerSlotMap.TryGetValue(ep, out var first) && slot >= first && slot < first + _width[first];

        private void WriteSeat(BinaryWriter w, int local)
        {
            w.Write(_rosterVersion);
            w.Write((byte)(FirstSlot + local));
        }

        private bool ReadSeat(IPEndPoint ep, BinaryReader r, out byte slot)
        {
            uint version = r.ReadUInt32();
            slot = r.ReadByte();
            return version == _rosterVersion && BelongsTo(ep, slot);
        }

        // 零表示同组后续座位或已下线的空位。按段读取，可区分两者。
        private bool InstallRoster(uint revision, int count, int first, int characters, BinaryReader r)
        {
            if (count > SlotMap.MaxSlots || first < 1 || first + LocalCount > count ||
                r.BaseStream.Length - r.BaseStream.Position < 2 * SlotMap.MaxSlots) return false;
            var widths = r.ReadBytes(SlotMap.MaxSlots);
            if (widths[0] == 0 || widths[first] != LocalCount) return false;
            var cpu = r.ReadBytes(SlotMap.MaxSlots);
            int bots = 0;
            for (int i = 0; i < cpu.Length; i++)
            {
                if (cpu[i] == 0) continue;
                if (cpu[i] > 3 || i < widths[0] || (i >= first && i < first + LocalCount) || widths[i] != 1) return false;
                bots++;
            }
            int end = 0;
            for (int i = 0; i < widths.Length; i++)
            {
                if (widths[i] == 0) continue;
                if (i < end || i + widths[i] > count) return false;
                end = i + widths[i];
            }
            if (revision != _rosterVersion && !NetworkClock.Advance(ref _rosterVersion, revision)) return false;
            Array.Copy(widths, _width, widths.Length);
            Array.Copy(cpu, _cpu, cpu.Length);
            CpuCount = bots;
            FirstSlot = (byte)first;
            _participants = (byte)count;
            _roomCharacters = characters & AllCharacters;
            SlotMap.Configure(count, first, LocalCount);
            return true;
        }

        internal int SeatNumber(int slot)
        {
            for (int i = 0; i <= slot && i < _width.Length; i++)
                if (i + _width[i] > slot) return slot - i + 1;
            return 0;
        }
    }
}
