using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using UnityEngine;

namespace BoomerangFuOnline.Net
{
    public sealed partial class OnlineSession
    {
        /// <summary>2.25.43：主机是不是正处在加载/过场（这段时间不能判客机掉线）。</summary>
        private static bool HostIsLoadingOrTransition()
        {
            try
            {
                var gm = Singleton<GameManager>.Instance;
                if (gm == null)
                {
                    return false;
                }
                return gm.gameState == GameManager.GameState.Loading
                    || gm.gameState == GameManager.GameState.TransitionIn;
            }
            catch
            {
                return false;
            }
        }

        /// <summary>2.25.43：局状态名（只打名字，不打判断）。</summary>
        private static string HostStateName()
        {
            try
            {
                var gm = Singleton<GameManager>.Instance;
                return gm != null ? gm.gameState.ToString() : "无";
            }
            catch
            {
                return "?";
            }
        }

        /// <summary>2.25.43：把所有端点的收包时间顶到现在（这一段不算静默）。</summary>
        private void RefreshAllPeerStamps()
        {
            if (_peerLastRecv.Count == 0)
            {
                return;
            }
            float now = Time.realtimeSinceStartup;
            var keys = new System.Collections.Generic.List<IPEndPoint>(_peerLastRecv.Keys);
            for (int i = 0; i < keys.Count; i++)
            {
                _peerLastRecv[keys[i]] = now;
            }
        }

        /// <summary>主机：扫一遍每个端点的静默时间，超时就单独清掉那一个。</summary>
        private void TickPeerSilence()
        {
            if (_peerLastRecv.Count == 0)
            {
                return;
            }
            float now = Time.realtimeSinceStartup;
            if (HostIsLoadingOrTransition() || now < _silenceGraceUntil)
            {
                RefreshAllPeerStamps();
                return;
            }
            // ★ 2.25.65：先给「可疑但还没死」的端点打一条日志（穿透抽风时能对上时序）。
            foreach (var kv in _peerLastRecv)
            {
                float gap = now - kv.Value;
                bool logged;
                _peerSuspectLogged.TryGetValue(kv.Key, out logged);
                if (gap > PeerSuspectSeconds && gap <= PeerSilenceSeconds && !logged)
                {
                    _peerSuspectLogged[kv.Key] = true;
                    Plugin.Log.LogWarning(
                        "[掉线清理] 端点 " + kv.Key + " 已静默 " + gap.ToString("F1") +
                        " 秒（>=" + PeerSuspectSeconds.ToString("F0") + " 秒，暂不判死；到 " +
                        PeerSilenceSeconds.ToString("F0") + " 秒才交回 AI）");
                }
                else if (gap <= PeerSuspectSeconds && logged)
                {
                    _peerSuspectLogged[kv.Key] = false;   // 恢复通信，允许下次再报
                }
            }

            // ★ 2.25.88：先冻结，别急着判死 —— 静默满 20 秒就让代理原地不动（槽保留、不交 AI）
            foreach (var kv in _peerLastRecv)
            {
                float gap = now - kv.Value;
                if (gap <= PeerFreezeSeconds || _peerFrozen.Contains(kv.Key))
                {
                    continue;
                }
                _peerFrozen.Add(kv.Key);
                byte fslot;
                if (_peerSlotMap.TryGetValue(kv.Key, out fslot))
                {
                    Plugin.Log.LogWarning(string.Format(
                        "[掉线清理] 槽 P{0} 静默 {1:F1} 秒 → 冻结（不交 AI，等它回来；{2:F0} 秒才判死）",
                        fslot + 1, gap, PeerSilenceSeconds));
                    if (OnPeerFrozen != null)
                    {
                        for (int i = 0; i < _width[fslot]; i++) OnPeerFrozen((byte)(fslot + i));
                    }
                }
            }

            System.Collections.Generic.List<IPEndPoint> dead = null;
            foreach (var kv in _peerLastRecv)
            {
                if (now - kv.Value <= PeerSilenceSeconds)
                {
                    continue;
                }
                if (dead == null)
                {
                    dead = new System.Collections.Generic.List<IPEndPoint>();
                }
                dead.Add(kv.Key);
            }
            if (dead == null)
            {
                return;
            }
            for (int i = 0; i < dead.Count; i++)
            {
                var ep = dead[i];
                if (_peerSlotMap.ContainsKey(ep))
                {
                    RemovePeer(ep, "静默 " + PeerSilenceSeconds.ToString("F0") + " 秒", allowReconnect: true);
                }
                else
                {
                    _peerLastRecv.Remove(ep);   // 不认识的端点，只把记录清掉
                }
            }
        }

        /// <summary>
        /// 主机：把一个客机从房间里摘掉（**只动这一个端点**）。
        ///
        /// 三条底线：
        ///   1. 会话不断 —— 其他客机照常收快照，主机照常打；
        ///   2. 本局槽位形状不变 —— 掉线那个人这一局由 AI 接管（代理交回 PlayerAI），
        ///      所以 SlotMap.PlayerCount / 编号 / Mirror 全都不用改，客机那边不会错位；
        ///   3. 只有下一局开始时才把槽位压紧（见 CompactPeerSlots）。
        /// </summary>
        private void RemovePeer(IPEndPoint ep, string why, bool reuse = false, bool allowReconnect = false)
        {
            if (Role != NetRole.Host || ep == null)
            {
                return;
            }
            byte slot;
            bool known = _peerSlotMap.TryGetValue(ep, out slot);
            int size = known ? _width[slot] : 0;
            _peerLastRecv.Remove(ep);
            if (!known && (_remote == null || !_remote.Equals(ep)))
            {
                return;
            }
            if (known)
            {
                if (!reuse) Steam?.Forget(ep);
                if (_links.TryGetValue(ep, out var link))
                {
                    _prepared.Remove(link.Id);
                    if (!allowReconnect) _departed.Add(link.Id);
                }
                _width[slot] = 0;
                _joinOrder.Remove(slot);
                for (byte i = slot; i < slot + size; i++)
                {
                    ForgetSlot(i);
                    _peerNames.Remove(i);
                    _peerLobbyChars.Remove(i);
                    _peerHats.Remove(i);
                }
                _links.Remove(ep);
                _peerSuspectLogged.Remove(ep);
                _discReceived.Remove(ep);
                _peerFrozen.Remove(ep);
                _peerSlotMap.Remove(ep);

                Plugin.Log.LogWarning(
                    "[掉线清理] 槽 P" + (slot + 1) + " 的端点 " + ep + " 掉线（" + why + "）" +
                    " → 本局该槽交回 AI，其他客机不受影响；在线客机 " + _peerSlotMap.Count + " 个");
            }
            if (_remote != null && _remote.Equals(ep))
            {
                _remote = _extraRemotes.Count > 0 ? _extraRemotes[0] : null;
                if (_extraRemotes.Count > 0)
                {
                    _extraRemotes.RemoveAt(0);
                }
                Plugin.Log.LogInfo(
                    "[掉线清理] 主对端切换为 " + (_remote != null ? _remote.ToString() : "（已无客机）"));
            }
            else
            {
                _extraRemotes.Remove(ep);
            }
            if (known)
            {
                try
                {
                    for (int i = 0; i < size; i++) OnPeerLost?.Invoke((byte)(slot + i));
                    if (!reuse)
                    {
                        if (InMatchSettings?.Invoke() == true)
                        {
                            CompactPeerSlots();
                            SyncSettingsRoster(null);
                        }
                        else if (!WorldReady && SeatEnd != ActivePlayers) CompactPeerSlots();
                        else PublishRoster(false);
                    }
                }
                catch (System.Exception ex)
                {
                    Plugin.Log.LogWarning("[掉线清理] 代理回收回调出错：" + ex.Message);
                }
            }
        }

        /// <summary>
        /// 按加入顺序整组压紧。局中补位不改现有编号，回到大厅后再恢复顺序。
        /// </summary>
        public void CompactPeerSlots()
        {
            if (Role != NetRole.Host) return;
            var remap = new Dictionary<byte, byte>();
            var widths = (byte[])_width.Clone();
            var levels = (byte[])_cpu.Clone();
            Array.Clear(_width, LocalCount, _width.Length - LocalCount);
            Array.Clear(_cpu, 0, _cpu.Length);
            byte next = (byte)LocalCount;
            for (int i = 0; i < _joinOrder.Count; i++)
            {
                byte old = _joinOrder[i];
                _joinOrder[i] = next;
                _width[next] = widths[old];
                _cpu[next] = levels[old];
                if (old != next)
                    for (byte j = 0; j < widths[old]; j++) remap[(byte)(old + j)] = (byte)(next + j);
                next += widths[old];
            }
            if (remap.Count != 0)
            {
                foreach (var ep in new List<IPEndPoint>(_peerSlotMap.Keys))
                    if (remap.TryGetValue(_peerSlotMap[ep], out var moved)) _peerSlotMap[ep] = moved;
                MoveCpuAppearance?.Invoke(remap);
            }
            // 与名字和角色一起迁移原槽队伍，避免空槽保留上任玩家的选择。
            if (HasTeamTable)
            {
                var previous = (byte[])Teams.Clone();
                Array.Clear(Teams, next, Teams.Length - next);
                foreach (var pair in remap) Teams[pair.Value] = previous[pair.Key];
                TeamSeq++;
            }
            RemapKeys(_peerNames, remap);
            RemapKeys(_peerLobbyChars, remap);
            RemapKeys(_peerHats, remap);
            RemapKeys(_peerInputs, remap);
            RemapKeys(_peerInputSeqs, remap);
            RemapInputs(remap);

            PublishRoster(true);
            if (HasTeamTable) BroadcastTeams();
            Plugin.Log.LogInfo(
                "[掉线清理] 槽位已压紧：在线客机 " + _peerSlotMap.Count + " 个，房间人数 " + _participants +
                (remap.Count > 0 ? "，重排 " + remap.Count + " 个槽，已补发 Welcome" : "，槽号无变化"));
        }

        /// <summary>按 {旧槽 → 新槽} 重排字典的 key。</summary>
        private static void RemapKeys<T>(System.Collections.Generic.Dictionary<byte, T> d,
                                         System.Collections.Generic.Dictionary<byte, byte> remap)
        {
            if (d == null || d.Count == 0 || remap.Count == 0)
            {
                return;
            }
            var copy = new System.Collections.Generic.Dictionary<byte, T>(d);
            d.Clear();
            foreach (var kv in copy)
            {
                byte nk;
                if (remap.TryGetValue(kv.Key, out nk))
                {
                    d[nk] = kv.Value;
                }
                else
                {
                    d[kv.Key] = kv.Value;
                }
            }
        }

        private void SetConnected(bool value)
        {
            if (Connected == value)
            {
                return;
            }
            Connected = value;
            if (value)
            {
                OnConnected?.Invoke();
            }
            else
            {
                OnDisconnected?.Invoke();
            }
        }

        internal void CheckSteamGuests()
        {
            if (Role == NetRole.Host) Steam?.CheckGuests(ep => RemovePeer(ep, "已解除好友关系"));
        }

        internal void DropConnection()
        {
            SetConnected(false);
            StopInternal();
        }

        public void Dispose() => StopInternal();

        /// <summary>新一局开始前清空对端位置，别让上一局的残留位置被当成这一局的。</summary>
        public void ResetRemoteState()
        {
            HasRemotePlayerPos = false;
            RemotePlayerPos = Vector2.zero;
            LatestSnapshot = null;
        }
    }
}
