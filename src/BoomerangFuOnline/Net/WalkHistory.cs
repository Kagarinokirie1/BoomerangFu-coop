using System;
using UnityEngine;
namespace BoomerangFuOnline.Net
{
    // 仅积累尚未获主机确认的普通行走输入，遇到动作或长时间没有快照就放弃预测。
    internal sealed class WalkHistory
    {
        private struct Sample
        {
            public ushort Seq;
            public float Time;
            public Vector2 Move;
        }
        private readonly Sample[] _samples = new Sample[16];
        private int _head, _count;
        internal void Reset() { _count = _head = 0; }
        internal void Add(ushort seq, InputFrame frame, float time)
        {
            if (frame.Dash || frame.Attack || frame.Throw || frame.ThrowHeld || frame.Retrieving)
            {
                Reset();
                return;
            }
            _samples[_head] = new Sample { Seq = seq, Move = frame.Move, Time = time };
            _head = (_head + 1) % _samples.Length;
            if (_count < _samples.Length) _count++;
        }

        internal Vector2 Integrate(ushort ack, float now, float inputInterval = 0f)
        {
            float x = 0, y = 0, end = now;
            for (int i = 1; i <= _count; i++)
            {
                var sample = _samples[(_head + _samples.Length - i) % _samples.Length];
                if (unchecked((short)(sample.Seq - ack)) <= 0) break;
                if (end - sample.Time > 0.07f || now - sample.Time > 0.12f) break;
                float dt = Math.Max(0, end - sample.Time);
                // 发送当帧的时间差接近零，低延迟下下一帧就可能已经收到确认。
                // 只为最新的未确认输入计入一个发送间隔，旧帧仍按各自的真实时长累计。
                if (i == 1) dt = Math.Max(dt, inputInterval);
                x += sample.Move.x * dt;
                y += sample.Move.y * dt;
                end = sample.Time;
            }
            return new Vector2(x, y);
        }
    }
}
