using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using UnityEngine;

namespace BoomerangFuOnline.Net
{
    public sealed partial class OnlineSession
    {
        public void Update()
        {
            if (Role == NetRole.None)
            {
                return;
            }
            PumpInbox();
            RecoverSilentPath();
            if (Role == NetRole.Client && (!Connected || _reconnecting) && _remote != null)
            {
                _helloRetryTimer -= Time.unscaledDeltaTime;
                if (_helloRetryTimer <= 0f)
                {
                    _helloRetryTimer = 1f;
                    // 原版角色表尚未就绪时等下一次握手，不把临时空集当作角色不兼容。
                    int characters = LocalCharacters;
                    if (characters != 0) SendAll(NetProtocol.Build(PacketType.Hello, w =>
                    {
                        w.Write(PluginInfo.Version);
                        w.Write(Steam == null ? Environment.MachineName : LocalName);
                        WriteRoute(w);
                        w.Write((byte)(ReadMapPacks?.Invoke() ?? MapPacks.Base));
                        w.Write(characters);
                        w.Write((byte)LocalCount);
                        for (int i = 0; i < LocalCount; i++)
                        {
                            int type = ReadSelection?.Invoke(i) ?? 0;
                            w.Write(type);
                            w.Write(ReadHat?.Invoke(i, type) ?? (byte)0);
                        }
                    }));
                }
            }
            // ★ 2.25.42：主机先做**按端点**的掉线判定 —— 一个客机没了不该影响其他人。
            if (Role == NetRole.Host && Connected)
            {
                // ★ 2.25.43：只要局状态一变（尤其是进 Loading），就给所有端点续命 3 秒。
                // 换场景那几秒主线程是卡住的、谁都没发包，不能用它去判掉线。
                string st = HostStateName();
                if (st != _lastHostState)
                {
                    _lastHostState = st;
                    _silenceGraceUntil = Time.realtimeSinceStartup + 3f;
                    RefreshAllPeerStamps();
                    Plugin.Log.LogInfo("[掉线清理] 局状态 → " + st + "，静默检测顺延 3 秒");
                }
                TickPeerSilence();
            }
            // 读图时主机不清槽。客机保留真实收包时间，等待新地图时仍可修复失效线路。
            if (Connected && Role == NetRole.Host && HostIsLoadingOrTransition())
                _lastRecvTime = Time.realtimeSinceStartup;
            // 真人客机由 TickPeerSilence 逐端清理。房主本机的人机不会发包，不能因此关闭房间。
            bool hostTimeout = Role == NetRole.Host && ActivePeerCount == 0 && CpuCount == 0 &&
                LastRecvAgo > NetProtocol.HostTimeoutSeconds;
            bool clientTimeout = Role == NetRole.Client && LastRecvAgo > NetProtocol.ClientTimeoutSeconds;
            if (Connected && (hostTimeout || clientTimeout))
            {
                if (Role == NetRole.Client && _remote != null)
                {
                    // ★ 2.25.87：**客机超时不再散局，改成「重连中」。**
                    // 不动 Connected（不触发 OnDisconnected / 不回主菜单），只把静默计时重新起算，
                    // 然后靠 Hello 每秒重试 —— 同一个 socket = 同一个端点，主机的槽位还在，
                    // 恢复后不用重新分配（重连不串号）。
                    if (!_reconnecting)
                    {
                        _reconnecting = true;
                        _reconnectSince = Time.realtimeSinceStartup;
                        _reconnectCount++;
                        Plugin.Log.LogWarning(string.Format(
                            "[掉线自愈] 客机侧 {0:F1} 秒没收到包 → 进入重连（第 {1} 次，不回主菜单）",
                            LastRecvAgo, _reconnectCount));
                    }
                    // 保留真实静默时长，握手频率由上面的定时器控制。
                }
                else
                {
                    Plugin.Log.LogWarning("对端超时，断开连接");
                    DropConnection();
                }
            }
            // 心跳
            if (Connected && Time.realtimeSinceStartup - _lastSendTime > 1f)
            {
                _lastSendTime = Time.realtimeSinceStartup;
                SendAll(NetProtocol.Build(PacketType.Ping, null));
            }
            if (Role == NetRole.Client && Connected && !_reconnecting && WorldReady &&
                Singleton<GameManager>.Instance?.gameState == GameManager.GameState.Playing)
            {
                float nowT = Time.realtimeSinceStartup;
                if (_playingSince <= 0f) _playingSince = nowT;
                // 大厅和读图期间没有可用的对战快照。仅从本次进入对战起计算停滞。
                float since = nowT - Math.Max(_playingSince, LastSnapshotAt);
                float threshold = LastSnapshotAt >= _playingSince ? 3f : 8f;
                if (since > threshold)
                {
                    if (Time.realtimeSinceStartup - _stallNoticedAt > 5f)
                    {
                        _stallNoticedAt = Time.realtimeSinceStartup;
                        Plugin.Log.LogWarning($"[掉线自愈] 快照已停 {since:F1} 秒，回合={LoadedRound} 主机对战={_hostPlaying} 主机帧={_hostTick} 本机帧={_receivedSnapshot} 收包间隔={LastRecvAgo:F1}");
                        _reconnecting = true;
                        _reconnectSince = Time.realtimeSinceStartup;
                        _reconnectCount++;
                        _helloRetryTimer = 0f;
                    }
                }
            }

            // ★ 2.25.85：一次性事件的重发（跨时间，跨过突发丢包窗口）
            if (!WorldReady || HostIsLoadingOrTransition()) _playingSince = 0f;
            if (Connected)
            {
                TickReliable();
            }

            // ★ 2.25.72：质量探针（10 Hz 带时间戳的 Ping + 5 秒窗口统计）
            if (Connected)
            {
                TickQuality();
            }
        }

        private int PeerCountForProbe()
        {
            int n = _remote != null ? 1 : 0;
            return n + _extraRemotes.Count;
        }

        private static long NowMs()
        {
            return (long)(Time.realtimeSinceStartupAsDouble * 1000.0);
        }

        /// <summary>2.25.72：发探针 + 每 5 秒结算一次窗口（只打数值，不打判断）。</summary>
        private void TickQuality()
        {
            float dt = Time.unscaledDeltaTime;

            _probeTimer -= dt;
            if (_probeTimer <= 0f)
            {
                _probeTimer = ProbeInterval;
                int seq = ++_pingSeq;
                long now = NowMs();
                SendAll(NetProtocol.Build(PacketType.Ping, w =>
                {
                    w.Write(seq);
                    w.Write(now);
                    w.Write(_room);
                    WriteRoute(w);
                    w.Write(_rosterVersion);
                }));
                _winPingsOut += PeerCountForProbe();
            }

            if (!_qualityStarted)
            {
                _qualityStarted = true;
                _qualityTimer = 0f;
                _winSnapStart = SnapshotRecv;
            }

            _qualityTimer += dt;
            if (_qualityTimer < QualityWindow)
            {
                return;
            }

            float sec = _qualityTimer;
            _qualityTimer = 0f;
            ProbePingsOut = _winPingsOut;
            ProbePongsIn = _winPongsIn;
            if (_winPingsOut > 0)
            {
                float loss = (_winPingsOut - _winPongsIn) * 100f / _winPingsOut;
                if (loss < 0f)
                {
                    loss = 0f;
                }
                if (loss > 100f)
                {
                    loss = 100f;
                }
                LossPercent = loss;
            }
            SnapshotRate = sec > 0.01f ? (SnapshotRecv - _winSnapStart) / sec : 0f;
            _winSnapStart = SnapshotRecv;
            JitterPeakMs = _winJitterPeak;
            _winJitterPeak = 0f;

            // ★ 2.25.77 收口：统计仍是 5 秒一窗（面板/自动档要用实时值），但**日志 30 秒才写一行**。
            // 窗口统计和日志频率本来就不该绑在一起 —— 绑在一起的结果是一局打下来几百行噪音。
            _qualityLogTick++;
            if (_qualityLogTick >= 6)
            {
                _qualityLogTick = 0;
                Plugin.Log.LogInfo(string.Format(
                    "[网络质量] rtt={0:0}ms jitter={1:0.0}ms peak={2:0.0}ms loss={3:0.0}% 快照={4:0}/s 探针={5}/{6}",
                    RttMs, JitterMs, JitterPeakMs, LossPercent, SnapshotRate, ProbePongsIn, ProbePingsOut));
            }

            _winPingsOut = 0;
            _winPongsIn = 0;
        }

        /// <summary>2.25.72：收到回显的 Pong → 算 RTT（EMA 平滑）+ 抖动（RTT 一阶差）。</summary>
        private void OnProbePong(long sentMs)
        {
            long rtt = NowMs() - sentMs;
            if (rtt < 0 || rtt > 5000)
            {
                return;
            }
            _winPongsIn++;
            if (_rttEma < 0f)
            {
                _rttEma = rtt;
                _jitterEma = 0f;
            }
            else
            {
                float prev = _rttEma;
                _rttEma = prev + 0.25f * (rtt - prev);
                float diff = Mathf.Abs(rtt - prev);
                _jitterEma = _jitterEma + 0.25f * (diff - _jitterEma);
                if (diff > _winJitterPeak)
                {
                    _winJitterPeak = diff;
                }
            }
            RttMs = _rttEma;
            JitterMs = _jitterEma;
        }

        private void PumpInbox()
        {
            int budget = 512;
            while (budget-- > 0 && _peer.TryDequeue(out var packet))
            {
                if (!NetProtocol.TryParse(packet.Data, packet.Length, out var type, out var body))
                {
                    continue;
                }
                PacketsRecv++;
                using (body)
                {
                    try { HandlePacket(packet.From, type, body); }
                    catch (System.IO.IOException ex) { Plugin.Log.LogWarning("[网络] 消息读取失败 " + type + " " + ex.Message); }
                }
            }
        }

        private void HandlePacket(IPEndPoint from, PacketType type, System.IO.BinaryReader body, bool ordered = false)
        {
            // 可靠动作只允许经过校验房间、连接、代次、回合与顺序的交付通道。
            if (!ordered && (type == PacketType.DiscThrow || type == PacketType.DiscRecycled ||
                type == PacketType.PlayerDied || type == PacketType.StartMatch || type == PacketType.MatchConfig)) return;
            // ★ 2.25.42：按端点记收包时间（掉线判定用，见 TickPeerSilence）。
            if (Role == NetRole.Client && !Equals(from, _remote)) return;
            if (Role == NetRole.Host && !_peerSlotMap.ContainsKey(from) && type != PacketType.Hello &&
                type != PacketType.Ping && type != PacketType.Input) return;
            if (Role == NetRole.Host && from != null && _peerSlotMap.ContainsKey(from))
            {
                _peerLastRecv[from] = Time.realtimeSinceStartup;
            // ★ 2.25.88：这个端点回来了 → 解冻（代理恢复正常吃输入）
            if (_peerFrozen.Remove(from))
            {
                Plugin.Log.LogWarning("[掉线清理] 端点 " + from + " 恢复发包 → 已解冻");
            }
            }
            switch (type)
            {
                case PacketType.Ack:
                case PacketType.Ordered:
                case PacketType.DoorState:
                case PacketType.Hello:
                case PacketType.MapMismatch:
                case PacketType.Welcome:
                case PacketType.Input:
                case PacketType.Snapshot:
                case PacketType.Ping:
                    ReceiveConnection(from, type, body);
                    break;
                case PacketType.LevelList:
                case PacketType.MatchQuit:
                case PacketType.CellFire:
                case PacketType.DecoyState:
                case PacketType.SwitchFlip:
                case PacketType.DiscRecycled:
                case PacketType.DiscBoom:
                case PacketType.DiscLife:
                case PacketType.HandsState:
                    ReceiveGameEvents(from, type, body);
                    break;
                case PacketType.RoundEnd:
                case PacketType.Scores:
                case PacketType.ObstacleBreak:
                case PacketType.MatchSettings:
                case PacketType.PowerupPos:
                case PacketType.ObstacleState:
                case PacketType.RespawnPos:
                case PacketType.DiscThrow:
                case PacketType.SpawnBase:
                case PacketType.DiscState:
                    ReceiveRound(from, type, body);
                    break;
                case PacketType.LobbySelf:
                case PacketType.LobbyState:
                case PacketType.MatchConfig:
                case PacketType.MatchEnd:
                case PacketType.PlayerDied:
                case PacketType.ClientPos:
                case PacketType.Ready:
                case PacketType.StartMatch:
                case PacketType.Pong:
                case PacketType.Bye:
                    ReceiveLobby(from, type, body);
                    break;
            }
        }
    }
}
