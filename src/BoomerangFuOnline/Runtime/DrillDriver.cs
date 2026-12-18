using System;
using System.IO;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    [DefaultExecutionOrder(10000)]
    public sealed class DrillDriver : MonoBehaviour
    {
        private static bool _disabled;
        private PlayerInput _input;
        private float _attackAt;
        private float _throwAt;
        private float _throwReleaseAt = -1f;
        private float _throwClearAt = -1f;
        private float _dashAt;
        private int _attacks;
        private int _throws;

        /// <summary>每局开始时给本地真人玩家挂上（有开关才挂）。</summary>
        public static void TryAttach(OnlineSession session)
        {
            if (_disabled || session == null)
            {
                return;
            }
            bool on;
            try
            {
                on = File.Exists(Path.Combine(BepInEx.Paths.ConfigPath, "bfo_drill.flag"));
            }
            catch
            {
                on = false;
            }
            if (!on)
            {
                _disabled = true;
                return;
            }
            var gm = Singleton<GameManager>.Instance;
            if (gm == null || gm.players == null || session.LocalPlayerId < 0
                || session.LocalPlayerId >= gm.players.Count)
            {
                return;
            }
            var p = gm.players[session.LocalPlayerId];
            if (p == null || p.actorState != Actor.ActorState.Alive)
            {
                return;   // 死了就等下一帧
            }
            if (p.GetComponent<DrillDriver>() != null)
            {
                return;
            }
            var inp = p.GetComponent<PlayerInput>();
            if (inp == null)
            {
                return;
            }
            var d = p.gameObject.AddComponent<DrillDriver>();
            d._input = inp;
            float now = Time.realtimeSinceStartup;
            d._attackAt = now + 2f;
            d._throwAt = now + 3f;
            d._dashAt = now + 8f;
            Plugin.Log.LogInfo("[演练] 自动投掷/挥砍已开启（bfo_drill.flag）");
        }

        private void LateUpdate()
        {
            if (_input == null)
            {
                return;
            }
            float now = Time.realtimeSinceStartup;

            // 松开投掷键 = 真正扔出去（原版就是松手触发），所以这一帧写 inputThrow，下一帧清掉
            if (_throwReleaseAt > 0f && now >= _throwReleaseAt)
            {
                _input.inputThrowHeld = false;
                _input.inputThrow = true;
                _throwClearAt = now + 0.05f;
                _throwReleaseAt = -1f;
            }
            if (_throwClearAt > 0f && now >= _throwClearAt)
            {
                _input.inputThrow = false;
                _throwClearAt = -1f;
            }

            if (now >= _attackAt)
            {
                _attackAt = now + 1.2f;
                _input.inputAttack = true;
                _attacks++;
            }

            if (now >= _throwAt)
            {
                _throwAt = now + 2.6f;
                _input.inputThrowHeld = true;
                _throwReleaseAt = now + 0.35f;
                _throws++;
                Plugin.Log.LogInfo(string.Format(
                    "[演练] 第 {0} 次投掷（挥砍 {1} 次）手上={2} 飞行中={3}",
                    _throws, _attacks, _input.player != null ? _input.player.HasDiscs : -1,
                    _input.player != null && _input.player.thrownDiscs != null ? _input.player.thrownDiscs.Count : -1));
            }

            if (now >= _dashAt)
            {
                _dashAt = now + 6f;
                _input.inputDash = true;
            }
        }
    }
}
