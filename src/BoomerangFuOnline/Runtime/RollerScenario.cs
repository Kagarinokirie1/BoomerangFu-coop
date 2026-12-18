using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 仅用于三人滚筒演练。直接检查渲染前两端轴盖的朝向，不用可能跳变的欧拉角分量。
    internal static class RollerScenario
    {
        private sealed class Cap
        {
            internal AutoRotate Spin;
            internal MeshRenderer Mesh;
            internal Transform Arm;
            internal float LastAngle, Clockwise;
        }

        private static readonly Cap[] Ends = new Cap[2];
        private static AutoRotate _center;
        private static float _elapsed;
        private static int _frames, _errors, _shot;
        private static bool _ready, _done;

        internal static void Tick(float time)
        {
            _elapsed = time;
            if (_ready || _done) return;
            int active = 0;
            foreach (var spin in Object.FindObjectsOfType<AutoRotate>())
            {
                if (spin.enabled) active++;
                if (!spin.name.StartsWith("Pivoter")) continue;
                var arm = spin.GetComponentInParent<MovingObstacle>();
                if (arm == null) { _center = spin; continue; }
                var child = spin.GetComponentInChildren<Collider2D>(true);
                Plugin.Log.LogInfo($"[滚筒演练] 机关={arm.name} 顶盖子碰撞={child?.name} 启用={child?.enabled}");
                int end = arm.name == "Rollers1" ? 0 : arm.name == "Rollers2" ? 1 : -1;
                if (end < 0) continue;
                Ends[end] = new Cap { Spin = spin, Mesh = spin.GetComponent<MeshRenderer>(),
                    Arm = arm.transform, LastAngle = arm.transform.localEulerAngles.z };
            }
            _ready = Ends[0] != null && Ends[1] != null && _center != null;
            Plugin.Log.LogInfo($"[滚筒演练] 两端齐全={_ready} 原版自转={active}");
            if (!_ready) _done = true;
        }

        internal static void BeforeRender()
        {
            if (!_ready || _done) return;
            _frames++;
            if (!_center || !_center.isActiveAndEnabled || _center.transform.up.z > -0.999f) _errors++;
            foreach (var cap in Ends)
            {
                if (!cap.Arm || !cap.Spin || !cap.Mesh || !cap.Spin.isActiveAndEnabled ||
                    !cap.Mesh.enabled || cap.Spin.transform.up.z > -0.999f ||
                    cap.Mesh.bounds.center.z >= cap.Spin.transform.position.z)
                {
                    if (++_errors <= 3) Plugin.Log.LogWarning($"[滚筒演练] 轴盖异常 帧={_frames} 秒={_elapsed:F2}");
                }
                if (!cap.Arm) continue;
                float angle = cap.Arm.localEulerAngles.z;
                cap.Clockwise += Mathf.DeltaAngle(angle, cap.LastAngle);
                cap.LastAngle = angle;
            }
            if (_elapsed >= _shot && Ends[0].Spin)
            {
                if (Mathf.Abs(Ends[0].Spin.transform.position.y) < 13f)
                    VoyageScenario.Capture("滚筒-" + _shot.ToString("00"));
                _shot++;
            }
            if (_elapsed < 63f) return;
            _done = true;
            Plugin.Log.LogInfo($"[滚筒结果] 帧={_frames} 异常={_errors} 顺时针角度={Ends[0].Clockwise:F1}/{Ends[1].Clockwise:F1}");
        }
    }
}