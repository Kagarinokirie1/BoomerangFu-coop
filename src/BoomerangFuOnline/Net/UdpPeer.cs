using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Collections.Concurrent;

namespace BoomerangFuOnline.Net
{
    /// <summary>收到的一个 UDP 包（附带来源地址）。</summary>
    public struct ReceivedPacket
    {
        public IPEndPoint From;
        public byte[] Data;
        public int Length;
    }

    /// <summary>
    /// 极简 UDP 端点：一个接收线程 + 一个收包队列，发送直接 SendTo。
    /// 只做收发，不懂游戏；上层负责区分主机/客户端。
    /// </summary>
    public sealed class UdpPeer : IDisposable, ISessionPeer
    {
        private Socket _socket;
        private Thread _thread;
        private volatile bool _running;
        private readonly ConcurrentQueue<ReceivedPacket> _inbox = new ConcurrentQueue<ReceivedPacket>();
        private readonly byte[] _buffer = new byte[NetProtocol.MaxPayload + NetProtocol.HeaderSize];

        // ★ 2.25.73：网络模拟器的落点。开启时所有包先在这里「等一会儿」再交给上层，
        // 相当于把「对端 → 我」那段路变慢。结构是 List 而不是 Queue，因为抖动会让
        // 后到的包先到期（抖动 > 帧间隔时就会出现），Queue 只能按 FIFO 出会让它多等一帧。
        private sealed class DelayedPacket
        {
            public ReceivedPacket Data;
            public int DueMs;
        }

        private readonly List<DelayedPacket> _delayed = new List<DelayedPacket>();
        private readonly object _delayedLock = new object();
        private const int DelayedCap = 2000;   // 兜底上限，防止把延迟设成天文数字后无限堆积

        public int LocalPort { get; private set; }
        public bool IsRunning => _running;

        public bool Start(int port) => Start(port, false);

        internal bool Start(int port, bool loopbackOnly)
        {
            try
            {
                _socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
                _socket.EnableBroadcast = true;
                _socket.Bind(new IPEndPoint(loopbackOnly ? IPAddress.Loopback : IPAddress.Any, port));
                _socket.ReceiveTimeout = 200;
                LocalPort = ((IPEndPoint)_socket.LocalEndPoint).Port;
                _running = true;
                _thread = new Thread(ReceiveLoop) { IsBackground = true, Name = "BFO.UdpReceive" };
                _thread.Start();
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError($"UDP 绑定端口 {port} 失败：{ex.Message}");
                Stop();
                return false;
            }
        }

        private void ReceiveLoop()
        {
            EndPoint remote = new IPEndPoint(IPAddress.Any, 0);
            while (_running)
            {
                try
                {
                    int n = _socket.ReceiveFrom(_buffer, ref remote);
                    if (n <= 0 || NetSim.Offline)
                    {
                        continue;
                    }
                    var data = new byte[n];
                    Buffer.BlockCopy(_buffer, 0, data, 0, n);
                    var packet = new ReceivedPacket
                    {
                        From = new IPEndPoint(((IPEndPoint)remote).Address, ((IPEndPoint)remote).Port),
                        Data = data,
                        Length = n,
                    };
                    // ★ 2.25.73：模拟器开着时走「延迟队列」，并且按概率丢包
                    if (NetSim.Enabled)
                    {
                        if (NetSim.ShouldDrop())
                        {
                            continue;
                        }
                        lock (_delayedLock)
                        {
                            if (_delayed.Count >= DelayedCap)
                            {
                                _delayed.RemoveAt(0);
                            }
                            _delayed.Add(new DelayedPacket
                            {
                                Data = packet,
                                DueMs = Environment.TickCount + NetSim.DelayMs(),
                            });
                        }
                        continue;
                    }
                    _inbox.Enqueue(packet);
                }
                catch (SocketException)
                {
                    // ReceiveTimeout 到点，正常
                }
                catch (ObjectDisposedException)
                {
                    return;
                }
                catch (Exception ex)
                {
                    if (_running)
                    {
                        Plugin.Log.LogWarning("接收线程异常：" + ex.Message);
                    }
                    Thread.Sleep(10);
                }
            }
        }

        public bool TryDequeue(out ReceivedPacket packet)
        {
            if (NetSim.Enabled)
            {
                // 先放走已经到期的（扫描而不是取队首：抖动会让到期顺序和到达顺序不一致）
                int now = Environment.TickCount;
                lock (_delayedLock)
                {
                    for (int i = 0; i < _delayed.Count; i++)
                    {
                        if (_delayed[i].DueMs <= now)
                        {
                            packet = _delayed[i].Data;
                            _delayed.RemoveAt(i);
                            return true;
                        }
                    }
                }
                packet = default(ReceivedPacket);
                return false;
            }
            return _inbox.TryDequeue(out packet);
        }

        private static int _bigPacketWarnAtMs;

        public void Send(IPEndPoint target, byte[] data)
        {
            if (!_running || target == null || NetSim.Offline)
            {
                return;
            }
            // ★ 2.25.45：**大包告警**。
            // 公网 UDP 报文超过 ~1200 字节很容易被中间设备丢掉，本机回环却完全没事 ——
            // 「本地好好的、一上穿透就卡住」十次有九次是这个。这里是唯一能抓到它的地方。
            if (data != null && data.Length > 1200
                && System.Environment.TickCount - _bigPacketWarnAtMs > 60000)
            {
                _bigPacketWarnAtMs = System.Environment.TickCount;
                Plugin.Log.LogWarning(
                    "[网络] 发出了 " + data.Length + " 字节的大包（超 1200 的 UDP 报文过公网容易被丢）");
            }
            // ★ 2.25.83：双向模拟 —— 发出去的包也按同样概率丢。
            //   单向注入（只延迟收包）永远撞不到「一次性事件包丢失」这类问题，
            //   而异地那两条症状恰恰是事件包丢了没人补。
            if (NetSim.Enabled && NetSim.BothDirections && NetSim.ShouldDrop())
            {
                return;
            }
            try
            {
                _socket.SendTo(data, target);
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"发送到 {target} 失败：{ex.Message}");
            }
        }

        public void Stop()
        {
            _running = false;
            try { _socket?.Close(); } catch { }
            if (_thread != null && _thread.IsAlive) _thread.Join();
            _socket = null;
            _thread = null;
            while (_inbox.TryDequeue(out _)) { }
            lock (_delayedLock) _delayed.Clear();
        }

        public void Dispose() => Stop();
    }
}
