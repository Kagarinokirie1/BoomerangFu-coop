using System;
using System.Collections.Generic;
using System.Net;
using System.Text;
using UnityEngine;

namespace BoomerangFuOnline.Net
{
    public enum NetRole
    {
        None = 0,
        Host = 1,
        Client = 2,
    }

    /// <summary>
    /// 联机会话：只管网络与状态机，不碰游戏对象。
    /// 主线程每帧调用 Update() 收包。
    /// </summary>
    public sealed partial class OnlineSession : IDisposable
    {
        internal SteamPeer Steam => _peer as SteamPeer;
        private ISessionPeer _peer = new UdpPeer();
        private IPEndPoint _remote;

        /// <summary>
        /// 2.25.7：主机侧的**额外**远端端点（第 2、3… 个客机）。
        /// `_remote` 仍然代表「第一个对端」（2 人局就是它），所以现有逻辑完全不变；
        /// 发送统一走 SendAll()，多人时把同一个包也发给这些端点。
        /// 接收侧暂时只认 `_remote`（多端点的输入分发是下一步）。
        /// </summary>
        private readonly System.Collections.Generic.List<IPEndPoint> _extraRemotes
            = new System.Collections.Generic.List<IPEndPoint>();

        /// <summary>
        /// 端点对应的主机起始槽。房主先占 LocalCount 席，后续每组宽度见 _width。
        /// </summary>
        private readonly System.Collections.Generic.Dictionary<IPEndPoint, byte> _peerSlotMap
            = new System.Collections.Generic.Dictionary<IPEndPoint, byte>();

        // ★ 2.25.42：每个端点各自的最后收包时间（掉线清理用）。
        //
        // 以前只有一个全局 _lastRecvTime：任意一个客机发包都会刷新它，
        // 于是「一个客机掉线、另一个还在发心跳」永远判不出超时（八期遗留）。
        /// <summary>2.25.88：已经冻结的端点（避免每帧重复推空输入）。</summary>
        private readonly System.Collections.Generic.HashSet<IPEndPoint> _peerFrozen
            = new System.Collections.Generic.HashSet<IPEndPoint>();

        private readonly System.Collections.Generic.Dictionary<IPEndPoint, float> _peerLastRecv
            = new System.Collections.Generic.Dictionary<IPEndPoint, float>();

        /// <summary>2.25.42：某个客机掉线了（参数是它的主机视角槽）。主机侧用来把代理交回 AI。</summary>
        public event Action<byte> OnPeerLost;
        /// <summary>2.25.88：某槽静默到 PeerFreezeSeconds → 让表现层把这个代理冻在原地（不交 AI）。</summary>
        public event Action<byte> OnPeerFrozen;

        /// <summary>2.25.42：当前还在线的客机数（主机侧）。</summary>
        internal int ListenPort => _peer.LocalPort;
        public int ActivePeerCount => _peerSlotMap.Count;

        public string PeerSlotLabels() => PeerSlotLabels(false);

        internal string PeerSlotLabels(bool showTransport)
        {
            if (_peerSlotMap.Count == 0)
            {
                return string.Empty;
            }
            var list = new System.Collections.Generic.List<byte>();
            foreach (byte first in _peerSlotMap.Values)
                for (byte i = first; i < first + _width[first]; i++) list.Add(i);
            list.Sort();
            var sb = new System.Text.StringBuilder();
            for (int i = 0; i < list.Count; i++)
            {
                if (i > 0)
                {
                    sb.Append('/');
                }
                sb.Append('P').Append(list[i] + 1);
                if (showTransport)
                {
                    foreach (var endpoint in _peerSlotMap)
                        if (BelongsTo(endpoint.Key, list[i]))
                            sb.Append(SteamPeer.IsSteamEndpoint(endpoint.Key) ? " Steam" : " UDP");
                }
            }
            return sb.ToString();
        }

        public const float PeerSilenceSeconds = 90f;
        public const float PeerSuspectSeconds = 6f;
        /// <summary>2.25.88：静默到这个秒数就冻结（保留槽位、不交 AI）。</summary>
        public const float PeerFreezeSeconds = 20f;

        private readonly System.Collections.Generic.Dictionary<IPEndPoint, bool> _peerSuspectLogged
            = new System.Collections.Generic.Dictionary<IPEndPoint, bool>();

        /// <summary>
        /// 2.25.9：**每个槽位最近一帧输入**（主机侧）。
        /// 以前只有一个 `RemoteInput`，所有代理都吃同一份；多客机时必须按槽分开。
        /// slot 就是主机视角的 playerID（1..5），和代理的 playerID 一一对应。
        /// </summary>
        private readonly System.Collections.Generic.Dictionary<byte, InputFrame> _peerInputs
            = new System.Collections.Generic.Dictionary<byte, InputFrame>();
        private readonly System.Collections.Generic.Dictionary<byte, int> _peerInputSeqs
            = new System.Collections.Generic.Dictionary<byte, int>();

        // ─────────── 2.25.76：输入补帧（每包带前 2 帧 + 序号）───────────
        //
        // 为什么只补「一次性边缘」：主机的代理是「每帧读最新一帧」的模型（RemoteInputSource.Push
        // 整帧覆盖，然后把自己的 Dash/Attack/Throw 吃掉一帧就清）。所以：
        //   · 电平量（Move / ThrowHeld / HasDisc / 着火 …）丢一帧完全无所谓，下一帧就覆盖回来；
        //   · 一次性边缘（挥刀 / 扔镖 / 冲刺 / 招手）丢一帧就**永久丢了**，人按下的那一下白按。
        // 同一帧按下的组合键一起交付。不同帧的瞬时动作依次交付，避免两次按下合成一次。
        private struct PeerFrameEntry
        {
            public ushort Seq;
            public InputFrame Frame;
        }

        private readonly System.Collections.Generic.Dictionary<byte, System.Collections.Generic.List<PeerFrameEntry>>
            _peerInputBacklog = new System.Collections.Generic.Dictionary<byte, System.Collections.Generic.List<PeerFrameEntry>>();
        private readonly System.Collections.Generic.Dictionary<byte, ushort> _peerInputLastSeq
            = new System.Collections.Generic.Dictionary<byte, ushort>();
        /// <summary>2.25.76：每个槽「已经喂给代理过的最大序号」。**这是防重复触发的唯一闸门。**</summary>
        private readonly System.Collections.Generic.Dictionary<byte, ushort> _peerInputConsumed
            = new System.Collections.Generic.Dictionary<byte, ushort>();
        private ushort _legacyInputSeq;
        private int _peerInputConsume;
        private int _patchFrameEvents;
        private int _patchLogNext = 50;

        /// <summary>序号比较（ushort 会绕圈，用有符号差判新旧）。</summary>
        private static bool SeqNewer(ushort a, ushort b)
        {
            return (short)(a - b) > 0;
        }

        private System.Collections.Generic.List<PeerFrameEntry> BacklogOf(byte slot)
        {
            System.Collections.Generic.List<PeerFrameEntry> list;
            if (!_peerInputBacklog.TryGetValue(slot, out list))
            {
                list = new System.Collections.Generic.List<PeerFrameEntry>(8);
                _peerInputBacklog[slot] = list;
            }
            return list;
        }

        /// <summary>
        /// 收下一帧（带序号）。
        ///
        /// 两条独立规则，缺一条就出错（离线仿真验过，见交接文档 §17）：
        ///   1) _peerInputLastSeq 只管「最新状态」：只有更新的帧才覆盖 _peerInputs；
        ///   2) _peerInputConsumed 是**补帧队列的唯一闸门**：喂给代理过的序号一律不再进队列。
        /// 第一版把两件事混在一起（旧的直接 return），结果包尾补回来的帧全被挡在门外，补帧等于没做；
        /// 反过来只放开不设闸门，又会把已经触发过的挥刀再触发一遍（仿真里 900 次按下变成 2600 次）。
        /// </summary>
        private void EnqueuePeerFrame(byte slot, ushort seq, InputFrame frame)
        {
            ushort last;
            bool hasLast = _peerInputLastSeq.TryGetValue(slot, out last);
            if (!hasLast || SeqNewer(seq, last))
            {
                if (hasLast && (ushort)(seq - last) > 1)
                {
                    _patchFrameEvents++;
                }
                _peerInputLastSeq[slot] = seq;
                _peerInputs[slot] = frame;
            }

            ushort consumed;
            bool hasConsumed = _peerInputConsumed.TryGetValue(slot, out consumed);
            if (hasConsumed && !SeqNewer(seq, consumed))
            {
                return;   // 已经喂过代理了，再进队列就会重复触发
            }

            var list = BacklogOf(slot);
            for (int k = 0; k < list.Count; k++)
            {
                if (list[k].Seq == seq)
                {
                    return;
                }
            }
            // **升序**插入：跳过比它新的那些，插在更旧的后面
            int i = list.Count;
            while (i > 0 && SeqNewer(list[i - 1].Seq, seq))
            {
                i--;
            }
            list.Insert(i, new PeerFrameEntry { Seq = seq, Frame = frame });
            InputQueued?.Invoke(slot, seq, list.Count);
            if (list.Count > 8)
            {
                list.RemoveAt(0);
            }
        }

        /// <summary>
        /// 取某个槽位「这一帧要喂给代理的输入」。
        /// 每次只确认已交付的部分。冗余历史包不能重复触发已消费或仍在队列中的按键。
        /// </summary>
        public bool TryGetPeerInput(int slot, out InputFrame frame, out int seq)
        {
            frame = default(InputFrame);
            seq = -1;
            if (slot < 0 || slot > 255)
            {
                return false;
            }
            byte key = (byte)slot;
            System.Collections.Generic.List<PeerFrameEntry> list;
            if (!_peerInputBacklog.TryGetValue(key, out list) || list.Count == 0)
            {
                return false;
            }

            int n = list.Count;
            bool action = false;
            for (int i = 0; i < list.Count; i++)
            {
                var f = list[i].Frame;
                if (!f.Attack && !f.Dash && !f.Throw) continue;
                if (action) { n = i; break; }
                action = true;
            }
            var merged = list[n - 1].Frame;
            // 合并积压的按键时保留最后一次冲刺的方向，下份输入继续用实时摇杆。
            for (int i = n - 2; i >= 0; i--)
            {
                if (!merged.Dash && list[i].Frame.Dash) merged.Move = list[i].Frame.Move;
                merged.Dash |= list[i].Frame.Dash;
                merged.Attack |= list[i].Frame.Attack;
                merged.Throw |= list[i].Frame.Throw;
                merged.Wave |= list[i].Frame.Wave;
            }
            _peerInputConsumed[key] = list[n - 1].Seq;
            list.RemoveRange(0, n);

            frame = merged;
            seq = ++_peerInputConsume;

            if (n > 1 && _patchFrameEvents >= _patchLogNext)
            {
                _patchLogNext = _patchFrameEvents + 50;
                Plugin.Log.LogInfo(string.Format(
                    "[输入补帧] 槽 P{0} 这次合并 {1} 帧（累计补帧事件 {2} 次）", slot + 1, n, _patchFrameEvents));
            }
            return true;
        }

        /// <summary>把包发给当前所有对端（2 人时就是 `_remote` 一个）。</summary>
        // 同机按键演练按真实线路序号配对。正常游戏不注册观察器。
        internal Action<int, ushort, int> InputQueued;
        internal Action<ushort> InputSent;
        internal Action<WorldSnapshot> SnapshotReceived;

        private void SendAll(byte[] packet)
        {
            if (packet == null)
            {
                return;
            }
            if (_remote != null)
            {
                _peer.Send(_remote, packet);
            }
            for (int i = 0; i < _extraRemotes.Count; i++)
            {
                var ep = _extraRemotes[i];
                if (ep != null)
                {
                    _peer.Send(ep, packet);
                }
            }
        }
        private float _lastRecvTime;
        private float _lastSendTime;
        private float _helloRetryTimer;

        /// <summary>
        /// 2.25.87：客机「重连中」。异地隧道抽风十几秒是常态，以前 25 秒没包就
        /// DropConnection → OnDisconnected → **回主菜单整局废**。
        /// 现在只标记重连：不动 Connected（游戏不散）、每秒重发 Hello，收到任何包就恢复。
        /// </summary>
        internal bool IsReconnecting => _reconnecting;
        private bool _reconnecting;

        private float _followLogAt;

        private uint _clientId;
        private readonly System.Collections.Generic.Dictionary<uint, byte> _clientSlots
            = new System.Collections.Generic.Dictionary<uint, byte>();
        private float _reconnectSince;
        private int _reconnectCount;


        // ─────────── 2.25.72：网络质量探针（只测，不改任何同步行为）───────────
        //
        // 异地联机最怕「感觉卡」却说不清卡在哪。这里把三件事变成数字：
        //   RTT  —— Ping/Pong 自带时间戳（Ping 以前是空包，现在多 12 字节：seq + 发送时刻）。
        //           旧端读 Ping 时压根不碰 body，多出来的字节对它无害 → 协议号不用升；
        //           混版本握手本来就按版本字符串拒，所以也不会出现半新半旧。
        //   抖动 —— RTT 一阶差的滑动平均。**这个数字直接决定 InterpDelay 能压到多低**。
        //   丢包 —— 5 秒窗口内「发出去的探针数」与「回来的 Pong 数」之比。
        // 顺手算快照到达速率（应有 ~60/s）—— 掉帧/丢包一眼看出来。
        public float RttMs { get; private set; }
        public float JitterMs { get; private set; }
        /// <summary>
        /// 2.25.74：**最近一个 5 秒窗口内 RTT 一阶差的最大值**（抖动峰值）。
        ///
        /// 选回放延迟要看峰值而不是均值 —— 回放缓冲要能盖住最坏的一次抖动，
        /// 均值小了但偶发大跳，照样追帧顿挫。而且峰值是「窗口量」，不会像 EMA 那样
        /// 在阈值上下游走（第一版自动档就是拿 EMA 判、结果 60/80 来回跳）。
        /// </summary>
        public float JitterPeakMs { get; private set; } = -1f;
        public float LossPercent { get; private set; }
        public float SnapshotRate { get; private set; }
        /// <summary>最近一个 5 秒窗口内：探针发出 / Pong 收回（含所有端点）。</summary>
        public int ProbePingsOut { get; private set; }
        public int ProbePongsIn { get; private set; }

        private const float ProbeInterval = 0.1f;    // 10 Hz
        private const float QualityWindow = 5f;
        private float _probeTimer;
        private float _qualityTimer;
        private int _pingSeq;
        private float _rttEma = -1f;
        private float _jitterEma;
        private int _winPingsOut;
        private int _winPongsIn;
        private int _winSnapStart;
        private bool _qualityStarted;
        /// <summary>2.25.77：日志限流计数（5 秒窗口 × 6 = 30 秒一行）。</summary>
        private int _qualityLogTick;
        private float _winJitterPeak;

        public NetRole Role { get; private set; }
        public bool Connected { get; private set; }
        public int LocalPlayerId { get; set; }
        public int RemotePlayerId { get; set; } = 1;

        /// <summary>对端的名字（握手包里带过来的机器名），大厅名牌用它替掉 "CPU"。</summary>
        public string RemoteName { get; private set; } = string.Empty;

        /// <summary>远端玩家当前输入（主机侧使用）。</summary>
        public InputFrame RemoteInput;

        /// <summary>主机发来的最新快照（客户端侧使用）。</summary>
        public WorldSnapshot LatestSnapshot { get; private set; }

        /// <summary>快照接收计数。每收到一个 Snapshot 包 +1，客户端靠它判断"来了新一帧"。</summary>
        public int SnapshotSeq { get; private set; }

        /// <summary>2.25.91：最近一次收到快照的时刻（客机侧）。用来发现「Pong 还在、快照却停了」这种半死状态。</summary>
        public float LastSnapshotAt { get; private set; } = -1f;
        private float _stallNoticedAt = -1f;

        /// <summary>2.25.118：本会话开始（点「加入」）的时刻。还没收到第一张快照时用它当基准，
        /// 否则 LastSnapshotAt 的 -1 哨兵会算出 999 秒 → 握手刚完成就误判「快照已停」并假重连。</summary>
        private float _sessionStartedAt;
    }
}
