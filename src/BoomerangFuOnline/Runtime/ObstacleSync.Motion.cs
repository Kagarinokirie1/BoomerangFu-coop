using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    internal static partial class ObstacleSync
    {
        // 仅滚木和移动平台附带一项。共用原版机关包的分片、回合隔离和逐键去旧。
        private sealed class Motion
        {
            private readonly uint _id;
            private readonly MovingFloor _floor;
            private readonly Transform _roller;
            private readonly Vector3 _axis, _reference;
            private float _lastVelocityAt;

            internal static Motion For(Transform root, string key)
            {
                var floor = root.GetComponent<MovingFloor>();
                var obstaclePin = root.GetComponent<MovingObstacleRollingPin>();
                var floorPin = root.GetComponent<MovingFloorRollingPin>();
                var roller = obstaclePin ? obstaclePin.roller : floorPin ? floorPin.roller : null;
                return floor || roller ? new Motion(key, floor, roller) : null;
            }

            private Motion(string key, MovingFloor floor, Transform roller)
            {
                _id = WorldCodec.Key(key + "/@motion");
                _floor = floor;
                _roller = roller;
                if (!roller) return;
                // 原版两种滚木都绕模型自身 forward 转。以父空间里的固定轴建立零点，
                // 避免歪放的模型跨过欧拉角奇点，也不依赖两端加载时的初始转角。
                _axis = roller.localRotation * Vector3.forward;
                _reference = Vector3.Cross(_axis, Mathf.Abs(_axis.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
            }

            internal void Collect(uint[] keys, float[] data, int index)
            {
                keys[index] = _id;
                Vector2 velocity = _floor ? _floor.velocity : Vector2.zero;
                data[index * 3] = velocity.x;
                data[index * 3 + 1] = velocity.y;
                data[index * 3 + 2] = _roller
                    ? Vector3.SignedAngle(_reference, _roller.localRotation * Vector3.up, _axis) : 0f;
            }

            private uint _tick;
            internal void Apply(OnlineSession session)
            {
                if (session.TryPose(_id, out var pose) && pose.Tick != _tick)
                {
                    _tick = pose.Tick;
                    if (_floor)
                    {
                        _floor.velocity = new Vector2(pose.X, pose.Y);
                        _lastVelocityAt = Time.realtimeSinceStartup;
                    }
                    if (_roller)
                        _roller.localRotation = Quaternion.LookRotation(_axis, Quaternion.AngleAxis(pose.Angle, _axis) * _reference);
                }
                // 网络中断时平台已停止回放，冲刺预判也应停止沿用旧速度。
                if (_floor && Time.realtimeSinceStartup - _lastVelocityAt > 0.25f)
                    _floor.velocity = Vector2.zero;
            }
        }
    }
}