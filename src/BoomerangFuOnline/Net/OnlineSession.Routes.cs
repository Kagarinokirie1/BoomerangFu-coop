using System.Collections.Generic;
using System.IO;
using System.Net;
using UnityEngine;

namespace BoomerangFuOnline.Net
{
    public sealed partial class OnlineSession
    {
        // 输入、探针、握手共享一个发送顺序，换关时继续计数。只允许更新的消息迁移回包地址。
        private uint _routeSerial;
        private readonly Dictionary<uint, uint> _lastRoute = new Dictionary<uint, uint>();

        private float _nextPortRetry;
        private float _playingSince;

        // 以客机的探针序号过滤乱序回显。只有主机同回合持续发送而本端没有新快照，
        // 才把“有心跳、没画面”视作可能的线路故障。主机读图或停发时保留当前线路。
        private uint _progressProbe, _hostTick;
        private float _lastProgressAt, _gapSince;
        private bool _hostPlaying;

        private void ObserveHostProgress(int probe, int round, uint tick, bool playing)
        {
            if (!NetworkClock.Advance(ref _progressProbe, unchecked((uint)probe))) return;
            _hostPlaying = playing && round == PendingLevelPathStamp;
            if (!_hostPlaying || !WorldReady)
            {
                _gapSince = 0;
                return;
            }
            if (!NetworkClock.Advance(ref _hostTick, tick)) return;
            float now = Time.realtimeSinceStartup;
            if (_gapSince == 0 || now - _lastProgressAt > 2f) _gapSince = now;
            _lastProgressAt = now;
        }

        private void RecoverSilentPath()
        {
            if (Role != NetRole.Client || !Connected || _remote == null) return;
            float now = Time.realtimeSinceStartup;
            if (now < _nextPortRetry) return;
            bool silent = LastRecvAgo >= 8f;
            bool missing = _hostPlaying && WorldReady && _playingSince > 0 && _gapSince > 0 &&
                Singleton<GameManager>.Instance?.gameState == GameManager.GameState.Playing &&
                now - _lastProgressAt < 2f && now - _gapSince >= 8f &&
                now - _playingSince >= 8f && now - LastSnapshotAt >= 8f &&
                unchecked((int)(_hostTick - _receivedSnapshot)) > 0;
            if (!silent && !missing) return;
            _nextPortRetry = now + 15f;
            Plugin.Log.LogWarning($"[线路诊断] 回合={LoadedRound} 收包间隔={LastRecvAgo:F1} 主机帧={_hostTick} 本机帧={_receivedSnapshot} 全静默={silent}");
            if (!RebindClient()) return;
            _helloRetryTimer = 0f;
            if (!_reconnecting) _reconnectSince = now;
            _reconnecting = true;
        }
        internal bool RebindClient()
        {
            if (Role != NetRole.Client || !Connected) return false;
            if (Steam != null) return Steam.Reconnect();
            var next = new UdpPeer();
            if (!next.Start(0)) return false;
            var old = _peer;
            _peer = next;
            old.Stop();
            Plugin.Log.LogInfo($"[线路恢复] 客机更换本地端口 {old.LocalPort} → {next.LocalPort}，保留原槽位与待确认事件");
            return true;
        }

        private void WriteRoute(BinaryWriter writer)
        {
            writer.Write(_clientId);
            writer.Write(++_routeSerial);
        }

        private bool ObserveRoute(uint id, uint serial, IPEndPoint from)
        {
            if (Role != NetRole.Host || id == 0 || !_clientSlots.ContainsKey(id)) return false;
            bool known = _links.TryGetValue(from, out var link);
            if (!known && Steam != null)
            {
                // 混合房只允许 UDP 客机在 UDP 地址之间迁移，不能靠会话号认领好友槽位。
                if (Steam.LocalPort == 0 || SteamPeer.IsSteamEndpoint(from)) return false;
                bool udpOwner = false;
                foreach (var entry in _peerSlotMap)
                    if (entry.Value == _clientSlots[id] && !SteamPeer.IsSteamEndpoint(entry.Key)) udpOwner = true;
                if (!udpOwner) return false;
            }
            if (known && link.Id != id) return false;
            if (_lastRoute.TryGetValue(id, out uint previous) && !NetworkClock.Advance(ref previous, serial))
                return known;
            _lastRoute[id] = serial;
            if (!known) FollowEndpointByClientId(id, from);
            return _links.TryGetValue(from, out link) && link.Id == id;
        }

        // 明确退出只结束当前连接。隧道复用同一个端口时，上一局的告别消息可能迟到。
        private void SendGoodbye()
        {
            foreach (var pair in _links)
            {
                var link = pair.Value;
                _peer.Send(pair.Key, NetProtocol.Build(PacketType.Bye, w =>
                {
                    w.Write(_room);
                    w.Write(link.Id);
                    w.Write(link.Epoch);
                }));
            }
        }

        private bool CurrentGoodbye(IPEndPoint from, BinaryReader body)
        {
            return _links.TryGetValue(from, out var link) &&
                body.BaseStream.Length - body.BaseStream.Position == 12 &&
                body.ReadUInt32() == _room && body.ReadUInt32() == link.Id && body.ReadUInt32() == link.Epoch;
        }

        private void FollowEndpointByClientId(uint peerId, IPEndPoint from)
        {
            if (peerId == 0 || from == null || Role != NetRole.Host)
            {
                return;
            }
            if (_peerSlotMap.ContainsKey(from))
            {
                return;   // 端点没变
            }
            byte slot;
            if (!_clientSlots.TryGetValue(peerId, out slot))
            {
                return;   // 不认识的会话（还没 Hello 过）
            }
            IPEndPoint old = null;
            foreach (var kv in _peerSlotMap)
            {
                if (kv.Value == slot && !kv.Key.Equals(from))
                {
                    old = kv.Key;
                    break;
                }
            }
            if (old != null)
            {
                if (_links.TryGetValue(old, out var link))
                {
                    _links.Remove(old);
                    if (_discReceived.TryGetValue(old, out var tick))
                    {
                        _discReceived.Remove(old);
                        _discReceived[from] = tick;
                    }
                    _links[from] = link;
                }

                _peerSlotMap.Remove(old);
                _extraRemotes.Remove(old);
                _peerLastRecv.Remove(old);
                _peerFrozen.Remove(old);
                _peerSuspectLogged.Remove(old);
                if (_remote != null && _remote.Equals(old))
                {
                    _remote = from;
                }
            }
            _peerSlotMap[from] = slot;
            _peerLastRecv[from] = Time.realtimeSinceStartup;
            if (_remote == null || _remote.Equals(from))
            {
                _remote = from;
            }
            else if (!_extraRemotes.Contains(from))
            {
                _extraRemotes.Add(from);
            }
            float now = Time.realtimeSinceStartup;
            if (now - _followLogAt > 1f)
            {
                _followLogAt = now;
                Plugin.Log.LogWarning(string.Format(
                    "[端点跟随] 会话 {0} 换到 {1} → 槽 P{2}（快照改发新端点）", peerId, from, slot + 1));
            }
        }

    }
}
