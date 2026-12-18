using System;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    /// <summary>
    /// 挂在"远端玩家"身上：把网络输入写进 PlayerInput，替代 RewiredController / PlayerAI。
    /// </summary>
    public sealed partial class RemoteInputSource : MonoBehaviour
    {
        public Player Target;

        private PlayerInput _input;
        private InputFrame _pending;
        private bool _hasInput;
        private int _diag;

        private static float _retDiagAt;
        private static Vector3 _lastProxyPos;

        /// <summary>2.16.3 诊断：直接问一下 CalculateWalk() 返回多少（protected，反射）。</summary>
        private static string CalcWalkText(Actor a)
        {
            try
            {
                var mi = typeof(Actor).GetMethod("CalculateWalk",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                if (mi == null)
                {
                    return "无方法";
                }
                var v = (Vector2)mi.Invoke(a, null);
                return v.magnitude.ToString("F2");
            }
            catch { return "?"; }
        }

        /// <summary>2.16.3 诊断：isSpawningIn / IsInManhole 这两个会禁止走路的状态。</summary>
        private static string SpawnText(Actor a)
        {
            try
            {
                var f1 = typeof(Actor).GetField("isSpawningIn",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                var f2 = typeof(Actor).GetField("inManhole",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                string s1 = f1 != null ? f1.GetValue(a).ToString() : "?";
                string s2 = f2 != null ? f2.GetValue(a).ToString() : "?";
                return s1 + "/" + s2;
            }
            catch { return "?"; }
        }

        /// <summary>2.16.2 诊断：读 slideFactor（Actor 上 protected）。</summary>
        private static string SlideText(Actor a)
        {
            try
            {
                var fi = typeof(Actor).GetField("slideFactor",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                return fi != null ? ((float)fi.GetValue(a)).ToString("F2") : "?";
            }
            catch { return "?"; }
        }

        /// <summary>2.16.1 诊断：代理这一帧走了多少格。</summary>
        private static string FrameDelta(Player t)
        {
            if (t == null)
            {
                return "?";
            }
            var p = t.transform.position;
            float d = Vector3.Distance(p, _lastProxyPos);
            _lastProxyPos = p;
            return d.ToString("F3");
        }

        private void Awake()
        {
            _input = GetComponent<PlayerInput>();
        }

        /// <summary>收到新一帧远端输入。</summary>
        public void Push(InputFrame frame)
        {
            _pending = frame;
            _hasInput = true;
            _lastPushTime = Time.realtimeSinceStartup;
        }

        private float _lastPushTime;

        private int _aiGuard;
        private int _inputDiag;
        private int _discDiag;
        /// <summary>瞄准诊断限流（2.5.4）。</summary>
        private static float _aimDiagAt;

        /// <summary>只有"主机上的代理"才按输入包同步镖数（见 Update 里的注释）。</summary>
        private bool _applyDiscs;
        private bool _recalling;

        private void EndRecall()
        {
            _recalling = false;
            if (Target != null && Target.retrieveCharge > 0f)
                Target.StopAiming();
        }

        private void Update()
        {
            if (_input == null)
            {
                _input = GetComponent<PlayerInput>();
                if (_input == null)
                {
                    return;
                }
            }

            // 每帧盯着 AI / Rewired，被游戏重新启用就按回去。
            // 只靠 Attach 时禁一次不行：换关、Player.Init、或者游戏自己的逻辑
            // 都可能把 PlayerAI 重新打开 —— 表现就是"他自己在打"。
            _aiGuard++;
            if (_aiGuard % 30 == 0)
            {
                var ai = GetComponent<PlayerAI>();
                if (ai != null && ai.enabled)
                {
                    ai.enabled = false;
                    Plugin.Log.LogWarning($"[输入] {name} 的 PlayerAI 被重新启用了，已按回去");
                }
                var rewired = GetComponent<RewiredController>();
                if (rewired != null && rewired.enabled)
                {
                    rewired.enabled = false;
                }
            }
            if (!_hasInput)
            {
                return;
            }

            // 断流保护：超过 0.25 秒没有新输入就清零。
            // 否则最后一帧如果是"攻击/冲刺"，代理会一直按着那个键 —— 表现就是"他自己在打"。
            if (Time.realtimeSinceStartup - _lastPushTime > 0.25f)
            {
                Clear();
                return;
            }
            _input.inputMove = _pending.Move;
            _input.inputDash = _pending.Dash;
            // PlayerInput.Update 可能先于下一物理步调用 Dash，原版此时读到的仍是上一方向。
            if (_pending.Dash && _applyDiscs && Target != null)
                Target.inputMove = Target.activePowerup.HasPowerup(PowerupType.ReverseInputs)
                    ? -_pending.Move : _pending.Move;

            // （2.19.0 清理：召回期间的代理位置/速度诊断已删除，问题已在 2.16.4 收口）
            _input.inputAttack = _pending.Attack;
            _input.inputThrow = _pending.Throw;
            // 已经扔出去了就别再举着镖瞄准
            // 客机只上报按住召回。主机通过 PlayerInput.Update 每帧调用一次原版 Player.Aim，
            // 由原版处理蓄力、时间缩放、遥控和收回后的按键阻断。
            bool recall = _applyDiscs && Target != null && _pending.Retrieving && !_pending.Throw &&
                Target.actorState == Actor.ActorState.Alive && Target.HasDiscs == 0 &&
                Target.thrownDiscs != null && Target.thrownDiscs.Count > 0;
            if (recall && !_recalling)
            {
                Target.aimTimer = 0f;
                _input.inputThrowIsBlocked = false;
            }
            _input.inputThrowHeld = recall || (_pending.ThrowHeld && !_pending.Retrieving && !_pending.Throw);
            if (_recalling && !recall) EndRecall();
            _recalling = recall;

            // 限流诊断：看清 ThrowHeld 到底卡在哪一侧
            _diag += 1;
            if (_diag % 60 == 0)
            {
                Diag.Log(
                    $"[输入诊断] {name} 收到 Throw={_pending.Throw} ThrowHeld={_pending.ThrowHeld} " +
                    $"→ 写入 Throw={_input.inputThrow} ThrowHeld={_input.inputThrowHeld}");
            }
            _input.inputWave = _pending.Wave;

            // 2.6.2：把这里对移动的干预压到最小。
            //
            // 2.6.0 清空了移动（转身都没了），2.6.1 虽然恢复了方向，但每帧都去写
            // 代理的 IsAiming / retrieveCharge，等于每帧动一次别人的状态机 ——
            // 表现就是走路发涩。现在只在**状态真的变化时**写一次，
            // 移动输入本身完全保持原样（第 84 行那份就是原逻辑）。
            if (Target != null)
            {
                bool wantAim = _pending.ThrowHeld && !_pending.Retrieving;
                // 2.6.6：瞄准箭头（aimAssistant）是原版 Aim() 在 aimTimer 攒够后 SetActive 出来的，
                // 只写 IsAiming 不会出现箭头。而代理扔过一次镖后 Player.StopAiming 会把
                // inputThrowIsBlocked 设成 true，之后 PlayerInput.Update 就再也不调 Aim() ——
                // 这才是"两边都看不到对方瞄准箭头"的原因。
                if (wantAim && _input.inputThrowIsBlocked)
                {
                    _input.inputThrowIsBlocked = false;
                }
                if (Target.IsAiming != wantAim)
                {
                    if (!wantAim)
                    {
                        Target.IsAiming = false;
                        Target.aimTimer = 0f;
                        Target.aimPower = 0f;
                    }
                    Target.IsAiming = wantAim;
                }
                // ★ 2.7.1 修 4.2：箭头（aimAssistant）只在 Actor.Aim() 里这一段被点亮：
                //     if (aimTimer >= aimStartTime) { if (!IsAiming) { IsAiming = true; aimAssistant.SetActive(true); … } … }
                // 而我们上一行已经把 IsAiming 写成 true 了 → 那个 if (!IsAiming) 永远进不去 →
                // 箭头一辈子停在 SetActive(false)。主机日志证据（2.7.0 A/B 那一次）：
                //   IsAiming=True aimTimer=0.23→3.25 箭头=隐藏 上报ThrowHeld=True blocked=False HasDiscs=1
                // 这里把那个分支该做的事补上：点亮/收起。位置、缩放、透明度仍然由 Actor.Aim() 每帧驱动。
                // ★ 2.8.5：只在"瞄准状态真的变化"时碰箭头。
                // 2.7.1 起这里是每帧调用，而 SyncAimArrow 在收起分支里每帧做一次反射 + 写 localPosition，
                // 等于每帧把 transform 弄脏一次 —— 客机帧率从 ~112 掉到 ~73 里有它一份。
                if (wantAim)
                {
                    if (!_aimArrowShown && TryLightAimArrow())
                    {
                        _aimArrowShown = true;
                    }
                }
                else if (_aimArrowShown)
                {
                    _aimArrowShown = false;
                    SyncAimArrow(false);
                }
            }

            if (_applyDiscs && Target != null && !DiscSync.HostOwnsHands)
            {
                int want = _pending.HasDisc ? (_pending.HasTwoDiscs ? 2 : 1) : 0;
                if (Target.HasDiscs != want)
                {
                    Target.HasDiscs = want;   // setter 内部会同步 Animator 参数 + 手上的镖模型
                    if (_discDiag++ < 40 || _discDiag % 40 == 0)
                    {
                        Diag.Log($"[持镖同步] 代理 #{Target.playerID} HasDiscs → {want}");
                    }
                }
            }

            // 瞄准诊断（2.5.4）：客机"边瞄边走"说明主机侧代理没进入瞄准。
            // 代理的瞄准完全由这里写入的 inputThrowHeld 驱动，所以这三个值一起看就能定案。
            if (_applyDiscs && Target != null && Time.realtimeSinceStartup >= _aimDiagAt)
            {
                _aimDiagAt = Time.realtimeSinceStartup + 0.5f;
                string aimTimerText = "?";
                string arrowText = "?";
                try
                {
                    // aimTimer 是 public 字段（Actor.cs:275），之前只传 NonPublic 所以读不到
                    var fTimer = typeof(Actor).GetField("aimTimer",
                        System.Reflection.BindingFlags.Instance
                        | System.Reflection.BindingFlags.Public
                        | System.Reflection.BindingFlags.NonPublic);
                    if (fTimer != null)
                    {
                        aimTimerText = ((float)fTimer.GetValue(Target)).ToString("F2");
                    }
                    var fArrow = typeof(Actor).GetField("aimAssistant",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                    var arrow = fArrow != null ? fArrow.GetValue(Target) as UnityEngine.GameObject : null;
                    arrowText = arrow == null ? "null" : (arrow.activeSelf ? "显示" : "隐藏");
                }
                catch { }
                Diag.Log(
                    $"[瞄准诊断] 代理 #{Target.playerID} IsAiming={Target.IsAiming} aimTimer={aimTimerText} 箭头={arrowText} " +
                    $"上报ThrowHeld={_pending.ThrowHeld} 写入={_input.inputThrowHeld} " +
                    $"blocked={_input.inputThrowIsBlocked} HasDiscs={Target.HasDiscs} 速度={Target.velocity.magnitude:F2}");
            }


            if (_pending.Move.sqrMagnitude > 0.01f || _inputDiag++ % 120 == 0)
            {
                Diag.Log(
                    $"[代理输入] {name} Move={_pending.Move} Attack={_pending.Attack} " +
                    $"Dash={_pending.Dash} Throw={_pending.Throw} Held={_pending.ThrowHeld} " +
                    $"→ inputAttack={_input.inputAttack}");
            }

            // 边缘输入只吃一帧，避免连发
            _pending.Dash = false;
            _pending.Attack = false;
            _pending.Throw = false;
        }

        /// <summary>箭头当前是否已按 wantAim 处理过（2.8.5，避免每帧碰 transform）。</summary>
        private bool _aimArrowShown;
    }
}
