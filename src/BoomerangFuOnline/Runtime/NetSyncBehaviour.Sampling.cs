using System;
using System.Collections;
using System.Collections.Generic;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    public sealed partial class NetSyncBehaviour
    {
        /// <summary>
        /// 强制让代理的头顶提示显示某个道具（2.4.84）。
        /// 直接写 AlertBar 的公开部件：文字、发光、Animator 触发、延时隐藏。
        /// </summary>
        private static void ForcePowerupAlert(Player target, PowerupType type)
        {
            try
            {
                var bar = target.alertBar;
                if (bar == null)
                {
                    return;
                }
                if (bar.player != target)
                {
                    bar.player = target;
                }
                if (!bar.gameObject.activeSelf)
                {
                    bar.gameObject.SetActive(true);
                }
                // 客机代理的 AlertBar 可能被别的东西压在下面（世界空间 Canvas），
                // 抬一下排序，免得"内部状态已显示、屏幕上看不见"。
                try
                {
                    var cv = bar.GetComponent<Canvas>();
                    if (cv != null && cv.sortingOrder < 200)
                    {
                        cv.sortingOrder = 200;
                    }
                    var cg = bar.GetComponent<CanvasGroup>();
                    if (cg != null)
                    {
                        cg.alpha = 1f;
                    }
                }
                catch { }
                if (bar.text != null)
                {
                    bar.text.gameObject.SetActive(true);
                    bar.text.color = Color.white;
                    bar.text.text = Powerup.GetPowerupNameString(type);
                }

                // 2.4.89：只写文字会缺两样东西 —— 图标和背景色。
                // 这两样在 ShowPowerup 里由 private 方法设置，我们绕开后必须自己补：
                //   GetPowerupSprite(type)          → 图标
                //   SetBackgroundToPowerupColor(type) → 框的颜色（火焰红/爆炸橙…）
                try
                {
                    var mSprite = typeof(AlertBar).GetMethod(
                        "GetPowerupSprite",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    var sprite = mSprite != null ? mSprite.Invoke(bar, new object[] { type }) as Sprite : null;
                    if (bar.icon != null)
                    {
                        if (sprite != null)
                        {
                            bar.icon.gameObject.SetActive(true);
                            bar.icon.sprite = sprite;
                        }
                        else
                        {
                            bar.icon.gameObject.SetActive(false);
                        }
                    }
                    var mBg = typeof(AlertBar).GetMethod(
                        "SetBackgroundToPowerupColor",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    if (mBg != null)
                    {
                        mBg.Invoke(bar, new object[] { type });
                    }
                }
                catch (System.Exception exIcon)
                {
                    Plugin.Log.LogWarning("[道具同步] 补图标/底色失败：" + exIcon.Message);
                }
                bar.currentPowerup = type;
                // 2.4.91：先停掉上一次的 HideAlert 协程。
                // 不停的话，两次道具提示会互相打断：新提示刚出来，旧的 2 秒计时到点把它一起隐藏，
                // 看起来就像"两个图标叠着闪"。
                bar.StopAllCoroutines();
                if (bar.anim != null)
                {
                    bar.anim.ResetTrigger("Hide");
                    bar.anim.SetTrigger("Show");
                }
                var mFollow = typeof(AlertBar).GetMethod(
                    "FollowPlayer",
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                if (mFollow != null)
                {
                    mFollow.Invoke(bar, null);
                }
                bar.HideAlert(2f);
                Plugin.Log.LogInfo($"[道具同步] 代理 #{target.playerID} 强制显示头顶提示 {type}（已跟随玩家）");
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[道具同步] 强制显示失败：" + ex.Message);
            }
        }

        private static readonly System.Reflection.MethodInfo ToggleFire =
            HarmonyLib.AccessTools.Method(typeof(Player), "ToggleFire");
        private static readonly System.Reflection.MethodInfo Unfreeze =
            HarmonyLib.AccessTools.Method(typeof(Player), "Unfreeze");

        // 仅放行同步调用，初始化、死亡等原版清理随时可熄火。
        internal static bool ApplyingFire { get; private set; }

        private static void ApplyElements(Player player, PlayerState frame)
        {
            if (player.actorState != Actor.ActorState.Alive || frame.ActorState != (byte)Actor.ActorState.Alive) return;
            bool frozen = (frame.Ext & 1) != 0;
            bool burning = (frame.Ext & 2) != 0;
            if (player.isOnFire != burning)
            {
                ApplyingFire = true;
                try { ToggleFire.Invoke(player, new object[] { burning, !burning }); }
                finally { ApplyingFire = false; }
            }
            if (player.IsFrozen == frozen) return;
            if (frozen) player.IsFrozen = true;
            else Unfreeze.Invoke(player, null);
            Plugin.Log.LogInfo($"[冰冻同步] 主机槽={frame.Id} 冻住={frozen}");
        }

        private bool SampleRemote(int remoteId, float renderTime, out Vector3 pos, out float rotZ, out byte flags, out int powerup, out int livesLeft, out byte actorState, out byte ext, out PlayerState sample)
        {
            sample = default;
            ext = 0;
            pos = Vector3.zero;
            rotZ = 0f;
            flags = 0;
            powerup = 0;
            livesLeft = -1;
            actorState = 0;
            if (_snaps.Count == 0)
            {
                return false;
            }

            // 找 renderTime 之前最近的一帧
            int idx = -1;
            for (int i = _snaps.Count - 1; i >= 0; i--)
            {
                if (_snaps[i].RecvTime <= renderTime)
                {
                    idx = i;
                    break;
                }
            }
            if (idx < 0)
            {
                idx = 0;
            }

            if (!TryGetState(_snaps[idx], remoteId, out var a))
            {
                return false;
            }

            sample = a;
            flags = a.Flags;
            powerup = a.Powerup;
            livesLeft = a.LivesLeft;
            actorState = a.ActorState;
            ext = a.Ext;

            if (idx >= _snaps.Count - 1)
            {
                // 后面没有可插值的帧了（刚连上或者断流），直接给这一帧
                pos = new Vector3(a.X, a.Y, 0f);
                rotZ = a.RotationZ;
                return true;
            }

            if (!TryGetState(_snaps[idx + 1], remoteId, out var b))
            {
                pos = new Vector3(a.X, a.Y, 0f);
                rotZ = a.RotationZ;
                return true;
            }

            // 传送前保持入口坐标，直到回放时钟真正到达出口，避免短距离井盖被插值穿墙。
            float span = _snaps[idx + 1].RecvTime - _snaps[idx].RecvTime;
            if (a.TeleportSeq != b.TeleportSeq || a.WarpSeq != b.WarpSeq || (a.Tunnel == 1 && b.Tunnel == 2)
                || Vector2.Distance(new Vector2(a.X, a.Y), new Vector2(b.X, b.Y)) > 10f)
            {
                pos = new Vector3(a.X, a.Y, 0f);
                rotZ = a.RotationZ;
                return true;
            }
            float t = span > 0.0001f ? (renderTime - _snaps[idx].RecvTime) / span : 1f;
            t = Mathf.Clamp01(t);

            pos = new Vector3(Mathf.Lerp(a.X, b.X, t), Mathf.Lerp(a.Y, b.Y, t), 0f);
            rotZ = Mathf.LerpAngle(a.RotationZ, b.RotationZ, t);
            return true;
        }

        /// <summary>直接取缓冲里**最新**一帧的这个玩家状态（不插值、不带回放延迟）。</summary>
        private bool TryGetLatestState(int id, out PlayerState state)
        {
            state = default;
            if (_snaps.Count == 0)
            {
                return false;
            }
            return TryGetState(_snaps[_snaps.Count - 1], id, out state);
        }

        private static bool TryGetState(SnapEntry entry, int id, out PlayerState state)
        {
            for (int i = 0; i < entry.Count; i++)
            {
                if (entry.Players[i].Id == id)
                {
                    state = entry.Players[i];
                    return true;
                }
            }
            state = default;
            return false;
        }
    }
}
