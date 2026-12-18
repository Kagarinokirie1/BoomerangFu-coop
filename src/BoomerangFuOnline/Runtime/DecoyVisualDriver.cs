using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 视觉副本借用原版对象池，停用时必须还原被临时关闭的组件。
    [DefaultExecutionOrder(10000)]
    internal sealed class DecoyVisualDriver : MonoBehaviour
    {
        public Decoy Target;
        internal byte Flags;
        private readonly System.Collections.Generic.List<Behaviour> _paused =
            new System.Collections.Generic.List<Behaviour>();
        private Rigidbody2D _body;
        private bool _simulated;

        private void Pause(Behaviour item)
        {
            if (item == null || !item.enabled) return;
            _paused.Add(item);
            item.enabled = false;
        }

        internal void Attach(Decoy d)
        {
            Target = d;
            Pause(d.GetComponent<DecoyAI>());
            Pause(d.GetComponent<InterpolatedTransform>());
            Pause(d.GetComponent<InterpolatedTransformUpdater>());
            _body = d.GetComponent<Rigidbody2D>();
            if (_body != null)
            {
                _simulated = _body.simulated;
                _body.velocity = Vector2.zero;
                _body.angularVelocity = 0;
                _body.simulated = false;
            }
            foreach (var collider in d.GetComponentsInChildren<Collider2D>(true)) Pause(collider);
            d.StopAiming();
            d.IsDashing = false;
        }

        private void OnDisable() => Detach();

        internal void Detach()
        {
            Target = null;
            if (_body != null) _body.simulated = _simulated;
            _body = null;
            foreach (var item in _paused) if (item != null) item.enabled = true;
            _paused.Clear();
        }

        private Animator _anim;
        private int _animOwner = int.MinValue;

        // 2.25.112：只打「状态变了」的一行日志（一次会话最多 20 行），用来确认姿势机没再卡在一次性动作的末帧
        private int _lastState;
        private int _poseLogs;
        private float _poseAt;

        // 在原版 Update 后、动画系统求值前写参数。位置仍由 LateUpdate 最后校正。
        private void Update()
        {
            if (Target == null || Target.character == null || Target.character.anim == null) return;
            if (DecoySync.SampleDecoy(Target.GetInstanceID(), Time.realtimeSinceStartup - DecoySync.InterpDelay,
                out _, out _, out float speed)) Animate(Target.character.anim, speed);
        }

        private void Animate(Animator animator, float speed)
        {
            if (!animator.isActiveAndEnabled) return;
            animator.SetFloat("MoveSpeed", Mathf.Clamp(speed / 11f, 0f, 2f));
            animator.SetBool("IsDashing", (Flags & 1) != 0);
            animator.SetBool("IsHiddenByPlants", (Flags & 4) != 0);
        }

        private void LateUpdate()
        {
            if (Target == null)
            {
                return;
            }

            // ① 按住它自己的移动（Actor 仍在跑，姿势机要它活着；但位置不许它自己走）
            Target.velocity = Vector2.zero;
            var input = Target.decoyInput;
            if (input != null)
            {
                input.inputMove = Vector2.zero;
                input.inputDash = false;
                input.inputWave = false;
            }

            Vector3 pos;
            float rot;
            float speed;
            if (!DecoySync.SampleDecoy(Target.GetInstanceID(), Time.realtimeSinceStartup - DecoySync.InterpDelay,
                    out pos, out rot, out speed))
            {
                return;
            }

            Transform t = Target.transform;
            pos.z = t.position.z;
            t.position = pos;
            t.rotation = Quaternion.Euler(0f, 0f, rot);

            // 走路动画：Actor 停了没人喂 MoveSpeed，这里按真实速度喂（原版就是 min(speed/11, 2)）
            var ch = Target.character;
            if (ch != null && ch.anim != null)
            {
                if (_animOwner != ch.GetInstanceID())
                {
                    _anim = ch.anim;
                    _animOwner = ch.GetInstanceID();
                }
                if (_anim != null && _anim.isActiveAndEnabled)
                {
                    Animate(_anim, speed);

                    float now = Time.realtimeSinceStartup;
                    if (now - _poseAt > 0.5f)
                    {
                        _poseAt = now;
                        int hash = _anim.GetCurrentAnimatorStateInfo(0).shortNameHash;
                        if (hash != _lastState || _poseLogs == 0)
                        {
                            _lastState = hash;
                            if (_poseLogs++ < 20)
                            {
                                Plugin.Log.LogInfo(string.Format(
                                    "[分身姿势] 状态={0} k={1:F2} 速度={2:F0} 走路={3:F2}",
                                    hash, _anim.GetCurrentAnimatorStateInfo(0).normalizedTime,
                                    speed, Mathf.Clamp(speed / 11f, 0f, 2f)));
                            }
                        }
                    }
                }
            }

            // ② 客户端不做判定：出界/死亡由主机说了算
            Target.isOutOfBounds = false;
            Target.outOfBoundsTimer = 3f;
        }
    }
}
