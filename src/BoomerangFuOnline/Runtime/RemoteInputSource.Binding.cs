using System;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    public sealed partial class RemoteInputSource
    {
        private GameObject _aimArrow;
        private SpriteRenderer _aimArrowRenderer;

        /// <summary>
        /// 反射把箭头对象/渲染器缓存下来（只取一次）。
        /// </summary>
        private bool EnsureAimArrow()
        {
            if (Target == null)
            {
                return false;
            }
            if (_aimArrow == null)
            {
                try
                {
                    if (_aimArrowField == null)
                    {
                        _aimArrowField = typeof(Actor).GetField(
                            "aimAssistant",
                            System.Reflection.BindingFlags.Instance
                            | System.Reflection.BindingFlags.NonPublic
                            | System.Reflection.BindingFlags.Public);
                    }
                    _aimArrow = _aimArrowField != null ? _aimArrowField.GetValue(Target) as GameObject : null;
                    if (_aimArrowRendererField == null)
                    {
                        _aimArrowRendererField = typeof(Actor).GetField(
                            "aimAssistantRenderer",
                            System.Reflection.BindingFlags.Instance
                            | System.Reflection.BindingFlags.NonPublic
                            | System.Reflection.BindingFlags.Public);
                    }
                    _aimArrowRenderer = _aimArrowRendererField != null
                        ? _aimArrowRendererField.GetValue(Target) as SpriteRenderer
                        : null;
                }
                catch { }
            }
            return _aimArrow != null;
        }

        /// <summary>
        /// 瞄准期间每帧试一次：aimTimer 攒够 aimStartTime 就点亮（2.8.7）。
        /// 返回 true = 已经点亮，之后不用再试。
        /// </summary>
        private bool TryLightAimArrow()
        {
            if (!EnsureAimArrow())
            {
                return false;
            }
            float start = 0.1f;
            try
            {
                if (_aimStartTimeField == null)
                {
                    _aimStartTimeField = typeof(Actor).GetField(
                        "aimStartTime",
                        System.Reflection.BindingFlags.Instance
                        | System.Reflection.BindingFlags.NonPublic
                        | System.Reflection.BindingFlags.Public);
                }
                if (_aimStartTimeField != null)
                {
                    start = (float)_aimStartTimeField.GetValue(Target);
                }
            }
            catch { }
            if (Target.aimTimer < start)
            {
                return false;
            }
            if (!_aimArrow.activeSelf)
            {
                _aimArrow.SetActive(true);
                // 颜色只在点亮这一刻设一次（RGB 靠它，后面原生那段只改 alpha）
                try
                {
                    if (_aimArrowRenderer != null && Target.character != null)
                    {
                        Color tint = Target.character.Color;
                        tint.a = 0f;
                        _aimArrowRenderer.material.color = tint;
                    }
                }
                catch { }
            }
            return true;
        }
        private int _aimArrowProbe;
        private static System.Reflection.FieldInfo _aimArrowField;
        private static System.Reflection.FieldInfo _aimArrowRendererField;
        private static System.Reflection.FieldInfo _aimStartTimeField;
        private static System.Reflection.FieldInfo _aimArrowStartField;

        /// <summary>
        /// 代理身上的瞄准箭头开/关（2.7.1）。
        ///
        /// 原版是 Actor.Aim() 在"刚从非瞄准切成瞄准"的那一帧 SetActive(true) 的；
        /// 我们先写了 IsAiming，那一帧就永远不会到来（见上面 Update 里的注释）。
        /// 所以这里替它补一句 SetActive。只在 aimTimer 攒够 aimStartTime（Player 上是 0.1 秒）
        /// 之后点亮，和原版的时间点一致 —— 手里没镖时 aimTimer 根本不涨，箭头也不会冒出来。
        /// </summary>
        private void SyncAimArrow(bool want)
        {
            if (Target == null)
            {
                return;
            }
            if (_aimArrow == null && _aimArrowProbe++ % 120 == 0)
            {
                try
                {
                    if (_aimArrowField == null)
                    {
                        _aimArrowField = typeof(Actor).GetField(
                            "aimAssistant",
                            System.Reflection.BindingFlags.Instance
                            | System.Reflection.BindingFlags.NonPublic
                            | System.Reflection.BindingFlags.Public);
                    }
                    _aimArrow = _aimArrowField != null ? _aimArrowField.GetValue(Target) as GameObject : null;
                    if (_aimArrowRendererField == null)
                    {
                        _aimArrowRendererField = typeof(Actor).GetField(
                            "aimAssistantRenderer",
                            System.Reflection.BindingFlags.Instance
                            | System.Reflection.BindingFlags.NonPublic
                            | System.Reflection.BindingFlags.Public);
                    }
                    _aimArrowRenderer = _aimArrowRendererField != null
                        ? _aimArrowRendererField.GetValue(Target) as SpriteRenderer
                        : null;
                }
                catch { }
            }
            if (_aimArrow == null)
            {
                return;
            }
            if (want)
            {
                float start = 0.1f;
                try
                {
                    if (_aimStartTimeField == null)
                    {
                        _aimStartTimeField = typeof(Actor).GetField(
                            "aimStartTime",
                            System.Reflection.BindingFlags.Instance
                            | System.Reflection.BindingFlags.NonPublic
                            | System.Reflection.BindingFlags.Public);
                    }
                    if (_aimStartTimeField != null)
                    {
                        start = (float)_aimStartTimeField.GetValue(Target);
                    }
                }
                catch { }
                if (!_aimArrow.activeSelf && Target.aimTimer >= start)
                {
                    _aimArrow.SetActive(true);
                    try
                    {
                        if (_aimArrowRenderer != null && Target.character != null)
                        {
                            Color tint = Target.character.Color;
                            tint.a = 0f;
                            _aimArrowRenderer.material.color = tint;
                        }
                    }
                    catch { }
                }
            }
            else
            {
                if (_aimArrow.activeSelf)
                {
                    _aimArrow.SetActive(false);
                }
                // 收起时把箭头位置复位到"身下"，下次瞄准才会重新从身下往外伸。
                // （以前靠 Player.StopAiming 复位，2.8.4 不再调它，这里自己补。）
                try
                {
                    if (_aimArrowStartField == null)
                    {
                        _aimArrowStartField = typeof(Actor).GetField(
                            "aimAssistantStartPos",
                            System.Reflection.BindingFlags.Instance
                            | System.Reflection.BindingFlags.NonPublic
                            | System.Reflection.BindingFlags.Public);
                    }
                    if (_aimArrowStartField != null && _aimArrowStartField.GetValue(Target) is Vector2 startPos)
                    {
                        _aimArrow.transform.localPosition = new Vector3(startPos.x, startPos.y, -0.1f);
                    }
                }
                catch { }
            }
        }

        /// <summary>断开/回合开始时清零，避免玩家卡着输入。</summary>
        public void Clear()
        {
            _hasInput = false;
            if (_recalling) EndRecall();
            if (_input != null)
            {
                _input.inputMove = Vector2.zero;
                _input.inputDash = false;
                _input.inputAttack = false;
                _input.inputThrow = false;
                _input.inputThrowHeld = false;
                _input.inputWave = false;
            }
        }

        /// <summary>
        /// 把一个玩家改造成网络驱动：关掉 Rewired、AI 和插值器（保留组件，掉线能恢复）。
        ///
        /// InterpolatedTransform 必须关：它 FixedUpdate 里把 localPosition 回滚到上一物理步、
        /// Update 里再用 Lerp 覆盖一次，网络写进去的位置会被整个吃掉。
        /// 证据：本目录 InterpolatedTransform.cs:69-90。这是位置永远追不上的根因。
        /// </summary>
        public static RemoteInputSource Attach(Player player)
        {
            if (player.playerType != PlayerType.Bot || Plugin.Instance?.Session?.IsLocal(player.playerID) == true ||
                Plugin.Instance?.Session?.HostCpu(player.playerID) == true)
                return null;
            var rewired = player.GetComponent<RewiredController>();
            if (rewired != null)
            {
                rewired.enabled = false;
            }
            var ai = player.GetComponent<PlayerAI>();
            if (ai != null)
            {
                ai.enabled = false;
            }
            // 不许两个系统写同一个 transform
            var interp = player.GetComponent<InterpolatedTransform>();
            if (interp != null)
            {
                interp.enabled = false;
            }
            var interpUpdater = player.GetComponent<InterpolatedTransformUpdater>();
            if (interpUpdater != null)
            {
                interpUpdater.enabled = false;
            }
            var source = player.GetComponent<RemoteInputSource>();
            if (source == null)
            {
                source = player.gameObject.AddComponent<RemoteInputSource>();
            }
            source.Target = player;
            var session = Plugin.Instance != null ? Plugin.Instance.Session : null;
            source._applyDiscs = session != null && session.Role == NetRole.Host;
            return source;
        }

        /// <summary>解除网络驱动，把 AI 还回去（掉线兜底）。</summary>
        public static void Detach(Player player)
        {
            if (player == null)
            {
                return;
            }
            var source = player.GetComponent<RemoteInputSource>();
            if (source != null)
            {
                source.Clear();
                UnityEngine.Object.Destroy(source);
            }
            var ai = player.GetComponent<PlayerAI>();
            if (ai != null)
            {
                ai.enabled = true;
            }
            // 把插值器还回去，否则恢复成 AI 之后角色渲染会一顿一顿
            var interp = player.GetComponent<InterpolatedTransform>();
            if (interp != null)
            {
                interp.enabled = true;
            }
            var interpUpdater = player.GetComponent<InterpolatedTransformUpdater>();
            if (interpUpdater != null)
            {
                interpUpdater.enabled = true;
            }
        }
    }
}
