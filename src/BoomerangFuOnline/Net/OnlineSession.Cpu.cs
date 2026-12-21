using System;
using System.Collections.Generic;
using System.IO;

namespace BoomerangFuOnline.Net
{
    public sealed partial class OnlineSession
    {
        // 每次加入记一个组首槽，同屏客机占连续多席，人机独占一席。
        private readonly List<byte> _joinOrder = new List<byte>();
        private readonly byte[] _cpu = new byte[SlotMap.MaxSlots];
        internal int CpuCount { get; private set; }
        internal bool CanEditSeat(int index) => IsLocal(index) || HostCpu(index);
        internal Action<Dictionary<byte, byte>> MoveCpuAppearance;

        private int SeatEnd
        {
            get
            {
                for (int i = _width.Length - 1; i >= 0; i--)
                    if (_width[i] != 0) return i + _width[i];
                return LocalCount;
            }
        }

        internal int Difficulty(int slot) => slot >= 0 && slot < _cpu.Length ? _cpu[slot] : 0;
        internal bool HostCpu(int local) => Role == NetRole.Host && Difficulty(local) != 0;
        internal static string CpuName(int level) =>
            level == 1 ? "CPU(简单)" : level == 2 ? "CPU(中等)" : "CPU(困难)";

        internal bool EditCpu(int slot, int level)
        {
            if (Role != NetRole.Host || WorldReady || InMatchSettings?.Invoke() == true ||
                level < 0 || level > 3 || slot < LocalCount || slot >= SlotMap.MaxSlots) return false;
            if (HostCpu(slot))
            {
                _cpu[slot] = (byte)level;
                if (level == 0)
                {
                    CpuCount--;
                    _width[slot] = 0;
                    _joinOrder.Remove((byte)slot);
                    CompactPeerSlots();
                }
                else PublishRoster(false);
            }
            else
            {
                // 不得把已加入的真人覆盖或挤到后面。
                if (level == 0 || slot != SeatEnd) return false;
                _joinOrder.Add((byte)slot);
                _cpu[slot] = (byte)level;
                _width[slot] = 1;
                Teams[slot] = 0;
                CpuCount++;
                PublishRoster(false);
                if (HasTeamTable) { TeamSeq++; BroadcastTeams(); }
            }
            if (ActivePeerCount == 0) SetConnected(CpuCount != 0);
            Plugin.Log.LogInfo($"[人机] P{slot + 1} 难度={level} 人机数={CpuCount} 房间人数={ActivePlayers}");
            return true;
        }

        internal int AppendCpu(int level)
        {
            if (level < 1 || level > 3 || Role != NetRole.Host || WorldReady ||
                InMatchSettings?.Invoke() == true || ActivePlayers >= SlotMap.MaxSlots) return -1;
            if (SeatEnd != ActivePlayers) CompactPeerSlots();
            int slot = SeatEnd;
            return EditCpu(slot, level) ? slot : -1;
        }

        private void WriteRoster(BinaryWriter writer)
        {
            writer.Write(_width);
            writer.Write(_cpu);
        }

        // 真人按个人进度选帽，人机由房主选帽，所有席位共用房间扩展包限制。
        internal Func<int, int, byte> ReadHat;
        internal Func<byte, int, bool> HatAllowed;
        private int _hatCharacters;
        internal byte FilterHat(byte hat) =>
            hat == 0 || HatAllowed == null || HatAllowed(hat, CommonCharacters()) ? hat : (byte)0;

        internal bool RefreshHatPermissions()
        {
            if (!Connected) { _hatCharacters = 0; return false; }
            int common = CommonCharacters();
            if (common == 0 || common == _hatCharacters) return false;
            _hatCharacters = common;
            for (byte i = 0; i < SlotMap.MaxSlots; i++)
            {
                if (_peerHats.TryGetValue(i, out byte hat) && FilterHat(hat) == 0) _peerHats.Remove(i);
                _matchHats[i] = FilterHat(_matchHats[i]);
                LobbySlots[i].Hat = FilterHat(LobbySlots[i].Hat);
            }
            return true;
        }
        private readonly Dictionary<byte, byte> _peerHats = new Dictionary<byte, byte>();
        private readonly byte[] _matchHats = new byte[SlotMap.MaxSlots];
        internal byte MatchHat(int slot) => slot >= 0 && slot < _matchHats.Length ? FilterHat(_matchHats[slot]) : (byte)0;

        internal byte LobbyHat(int slot, int type)
        {
            if (slot < 0 || slot >= SlotMap.MaxSlots) return 0;
            if (Role == NetRole.Host && CanEditSeat(slot))
                return FilterHat(ReadHat?.Invoke(slot, type) ?? 0);
            return TryGetPeerLobbyChar(slot, out int selected) && type == selected &&
                _peerHats.TryGetValue((byte)slot, out byte hat) ? FilterHat(hat) : (byte)0;
        }
    }
}
