using System.Collections.Generic;
using System.Text;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    internal static partial class DiscSync
    {
        /// <summary>
        /// 每帧把影子镖摆到"当前时间 - 延迟"对应的位置（两段采样之间线性插值）。
        ///
        /// 以前是收到包就把 transform 一把摆过去 —— 客机看到的镖就是字面意义的 30 帧，
        /// 和 60 帧的世界一对比特别明显。这里只是把"摆位置"从收包时刻挪到每一帧，
        /// 数值仍然完全来自主机，不改变判定，纯表现层。
        /// </summary>
        private static void SmoothShadows()
        {
            if (_shadows.Count == 0)
            {
                return;
            }
            float renderTime = Time.realtimeSinceStartup - DiscInterpDelay;
            foreach (var kv in _shadows)
            {
                var sh = kv.Value;
                if (sh == null || sh.Go == null || !sh.HaveSegment)
                {
                    continue;
                }
                float span = sh.ToTime - sh.FromTime;
                float t = span > 0.0005f ? Mathf.Clamp01((renderTime - sh.FromTime) / span) : 1f;
                sh.Go.transform.position = Vector3.Lerp(sh.FromPos, sh.ToPos, t);
                sh.Go.transform.rotation = Quaternion.Euler(0f, 0f, Mathf.LerpAngle(sh.FromRot, sh.ToRot, t));

                // 爆炸镖：主机那边镖会一直闪（提示"要炸了"）。影子镖只有渲染体，
                // 那套闪烁逻辑在 Disc 里（StripLogic 已经拆掉了），所以客机看着是死的。
                // 这里用一个呼吸式的透明度补上。
                // ★ 2.19.8：改成看「引信在不在跑」（bit8），不再看道具位。
                // 被缴械掉出来的镖带 ExplosiveDisc 但没有引信，原版不会闪。
                bool explosive = (sh.Flags & 256) != 0;
                if (explosive && _blinkLog++ < 5)
                {
                    Plugin.Log.LogInfo(
                        $"[镖闪烁] 影子 Powerup={sh.Powerup} Main={(sh.Main != null ? "有" : "空")} 闪={explosive}");
                }
                if (sh.Main != null && explosive)
                {
                    try
                    {
                        float blink = Mathf.PingPong(Time.time * 6f, 1f);
                        var bc = sh.Applied;
                        bc.a = Mathf.Lerp(0.3f, 1f, blink);
                        // 前面两版都试图改颜色（material.color / ColorManager.SetDiscColor），
                        // 但客机这边看不到任何变化 —— 镖的着色走的是自定义材质属性，
                        // 而且 alpha 未必参与。最可靠的做法是直接**开关渲染器**：
                        // 亮/灭交替，肉眼上就是"在闪"，不依赖任何材质通道。
                        bool on = Mathf.PingPong(Time.time * 12f, 1f) > 0.5f;
                        sh.Main.enabled = on;
                        // 原版爆炸镖闪的是"白光"，只开关渲染器只是亮灭交替。
                        // 闪的那半拍再用游戏自己的染色入口刷成白色，两种效果叠起来才像。
                        var cmBlink = Singleton<ColorManager>.Instance;
                        if (cmBlink != null)
                        {
                            cmBlink.SetDiscColor(
                                sh.Main,
                                on ? Color.white : sh.Applied,
                                (sh.Flags & 1) != 0,
                                (sh.Flags & 2) != 0);
                        }
                        sh.Blinking = true;
                    }
                    catch { }
                }
                else if (sh.Blinking && sh.Main != null)
                {
                    sh.Blinking = false;
                    try { sh.Main.enabled = true; } catch { }
                }

                EmitPathFx(sh);
            }
        }

        /// <summary>
        /// 火焰镖 / 冰冻镖在地面留下的一路痕迹。
        ///
        /// 真镖的做法（Disc.MoveProjectile）是每移动 0.4 格就往 CellManager 登记一个格子
        /// （CellType.Fire / Ice），由 CellManager 的 fireSystem / iceSparkleSystem 渲染，
        /// 同时那格子还带伤害。客机的影子镖没有这套 —— 所以主机一路上有火有冰，客机什么都没有。
        ///
        /// 这里只在客机侧补**视觉**：按同样的 0.4 格间隔，把同样的粒子发在镖的位置上。
        /// 不登记格子，因此不会在客机本地产生伤害判定（判定权在主机，这是原则）。
        /// </summary>
        private static void EmitPathFx(Shadow sh)
        {
            if (sh == null || sh.Go == null)
            {
                return;
            }

            // 铺不铺火/冰，完全听主机下发的位（bit5=燃烧中 bit6=结冰中）。
            //
            // 以前这里是客机自己按"离主人多远、速度多少"推断，永远差一截
            // （实测：主机身前干净、客机身前那段在烧）。Disc 的真实判据里还夹着
            // minDistanceFromOwner、速度 > 9、多镖/爆炸镖互斥等一堆条件，复刻不全就别复刻。
            bool wantFire = (sh.Flags & 32) != 0;
            bool wantIce = (sh.Flags & 64) != 0;
            if (!wantFire && !wantIce)
            {
                return;
            }
            bool fire = wantFire;
            bool ice = wantIce;

            var pos = sh.Go.transform.position;

            // ★ 2.14.7：瞬移灭火窗口内，落点 10 格内不再往地上铺火/冰。
            //
            // 2.14.6 只屏蔽了主机下发的那条（OnCellFire），日志证明那不是来源 ——
            // 「瞬移灭火窗口内丢弃」0 条，而人照样被点着。真正的来源是这里：
            // 影子镖自己按 Flags bit5/6 每 0.4 格 RegisterCell（EmitPathFx），
            // 客机瞬移落点就是那颗镖的位置，于是它落地后继续在脚下铺火 → 人当场被点着。
            if (Time.realtimeSinceStartup < Patches.ClientTeleportPatch.FireBlockUntil
                && Vector2.Distance((Vector2)pos, Patches.ClientTeleportPatch.FireBlockCenter) < 10f)
            {
                return;
            }

            if (!sh.FxInited)
            {
                sh.FxInited = true;
                sh.LastFxPos = pos;
                return;
            }
            if (Vector3.Distance(pos, sh.LastFxPos) < 0.4f)
            {
                return;
            }
            sh.LastFxPos = pos;

            // 必须走 CellManager.RegisterCell —— 真镖就是靠它往地面**登记格子**，
            // 格子会沿路铺开并存活一段时间（火 1.25 秒 / 冰 4 秒，见 Disc.cs:763 / 784）；
            // 光发一颗粒子只会闪一下，地上不会留痕（上一版就是这样）。
            //
            // 注意：格子**是带伤害的**（Actor.cs:740/790 踩上去会点燃/冰冻，计时结束 Die）。
            // 自己扔的火焰镖会烧到自己，这是原版机制，所以这里不做任何拦截 ——
            // 客机本地也照常吃这套判定，命数最后仍由主机的快照覆盖（和落水同一个模式）。
            var cm = Singleton<CellManager>.Instance;
            if (cm == null)
            {
                return;
            }
            try
            {
                cm.RegisterCell(
                    fire ? CellManager.CellType.Fire : CellManager.CellType.Ice,
                    new Vector2(pos.x, pos.y),
                    fire ? 1.25f : 4f,   // 和 Disc.cs:763 / 784 一致
                    null);
            }
            catch (System.Exception exCell)
            {
                if (_cellErr++ < 3)
                {
                    Plugin.Log.LogWarning("[镖同步] 铺火焰/冰冻格子失败：" + exCell.Message);
                }
            }
        }

        // ───────────────────────── 下行：摆对端的镖 ─────────────────────────

        /// <summary>
        /// v8：处理主机下发的镖生死事件。
        ///
        /// 以前客机只能靠"这一帧的状态列表里没有它"推断镖没了 —— 列表是 60Hz 快照，
        /// 分裂/回收/被偷的那一帧经常对不上，于是出现"影子镖多留一会儿""同一颗镖画两遍"。
        /// 现在主机明说：Recycle 这颗（带 NetId）。收到就当场销毁，不等下一帧的推断。
        /// Spawn 不用特别处理 —— 它下一条 DiscState 会带着同一个 NetId 自动把影子建起来。
        /// </summary>
        private static void ApplyDiscLife(OnlineSession session)
        {
            if (session == null || session.DiscLifeEvents.Count == 0)
            {
                return;
            }
            int budget = 64;
            while (budget-- > 0 && session.DiscLifeEvents.Count > 0)
            {
                var e = session.DiscLifeEvents[0];
                session.DiscLifeEvents.RemoveAt(0);
                if (e.Evt != 1)
                {
                    continue;   // 0 = Spawn，交给 DiscState
                }
                int key = (int)e.NetId;
                _recycledTomb[key] = Time.realtimeSinceStartup;   // 2.25.79：回收过的号，3 秒内不许重建
                PruneTombstones();
                if (!_shadows.TryGetValue(key, out var sh) || sh == null)
                {
                    continue;
                }
                try
                {
                    var pm = Singleton<ParticleManager>.Instance;
                    var fxPos = PopFxPosition(sh);
                    if (pm != null && sh.Go != null)
                    {
                        var tint = sh.Applied.a > 0.05f ? sh.Applied : Color.white;
                        pm.PlayPFX(PFXType.DiscSpawn, fxPos, tint, null);
                    }
                }
                catch { }
                ReleaseTrail(sh);
                if (sh.Go != null)
                {
                    Object.Destroy(sh.Go);
                }
                _shadows.Remove(key);
                Plugin.Log.LogInfo(
                    $"[镖同步] 收到 Recycle（NetId={key} 主机槽={e.OwnerId} " +
                    $"位置=({e.X:F2},{e.Y:F2})）→ 影子当场收掉");
            }
        }
    }
}
