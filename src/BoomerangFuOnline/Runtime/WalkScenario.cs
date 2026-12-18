using UnityEngine;
using BoomerangFuOnline.Net;

namespace BoomerangFuOnline.Runtime
{
    // 仅在 walk 演练运行。以实际写入控制器的时间为起点，观察客机自己的显示位置。
    internal static class WalkScenario
    {
        private static int _trial = -1;
        private static float _pressed, _first, _last, _back, _pause, _peak, _lastAdvance;
        private static Vector2 _origin, _axis;
        private static bool _done;

        internal static void Inject(OnlineSession s, PlayerInput input, float t)
        {
            if (s.Role != NetRole.Client || t < 0.8f || _done) return;
            int n = (int)((t - 0.8f) / 1.6f);
            if (n >= 4) return;
            if (n != _trial)
            {
                _trial = n;
                _origin = input.player.transform.position;
                if (n == 0) _axis = -_origin.normalized;
                _pressed = t;
                _first = -1;
                _back = _last = _peak = _pause = _lastAdvance = 0;
            }
            if (t - _pressed < 0.38f) input.inputMove = n % 2 == 0 ? _axis : -_axis;
        }

        internal static void Tick(OnlineSession s, GameManager gm, float t)
        {
            if (_done) return;
            if (t >= 7.2f)
            {
                _done = true;
                Plugin.Log.LogInfo($"[行走完成] 角色={s.Role} 次数={_trial + 1}");
                return;
            }
            if (_trial < 0) return;
            var p = gm.players.Find(a => a && a.playerID == s.LocalPlayerId);
            if (!p) return;
            float dt = t - _pressed;
            float x = Vector2.Dot((Vector2)p.transform.position - _origin, _trial % 2 == 0 ? _axis : -_axis);
            if (x >= 0.05f && _first == -1) _first = dt;
            if (dt <= 0.38f && _first >= 0)
            {
                if (_lastAdvance > 0) _pause = Mathf.Max(_pause, dt - _lastAdvance);
                if (x > _last + 0.005f) _lastAdvance = dt;
                _back = Mathf.Max(_back, _peak - x);
                _peak = Mathf.Max(_peak, x);
            }
            if (dt < 0.75f)
                Plugin.Log.LogInfo($"[行走采样] 次={_trial} 毫秒={dt*1000:F0} 位移={x:F3} 帧位移={x-_last:F3}");
            if (dt >= 1.1f && _first != -2)
            {
                Plugin.Log.LogInfo($"[行走核对] 次={_trial} 首动={_first*1000:F0} 停顿={_pause*1000:F0} 回退={_back:F3} 终点={x:F2} 往返={s.RttMs:F0} 缓冲={NetClientTuning.CurrentMs:F0}");
                _first = -2;
            }
            _last = x;
        }
    }
}
