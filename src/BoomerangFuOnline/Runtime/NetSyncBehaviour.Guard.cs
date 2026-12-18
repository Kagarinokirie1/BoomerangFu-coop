using System;
using System.Collections;
using System.Collections.Generic;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    public sealed partial class NetSyncBehaviour
    {
        private void ProxyGuardTick()
        {
            var gm = Singleton<GameManager>.Instance;
            if (gm == null || gm.players == null || gm.gameState != GameManager.GameState.Playing)
            {
                return;
            }
            float now = Time.realtimeSinceStartup;

            foreach (var kv in _remoteSources)
            {
                var src = kv.Value;
                var p = src != null ? src.Target : null;
                if (p == null || p.actorState != Actor.ActorState.Alive)
                {
                    _proxyGuards.Remove(kv.Key);
                    continue;
                }

                if (!_proxyGuards.TryGetValue(kv.Key, out var g))
                {
                    g = new ProxyGuard { LastPos = p.transform.position };
                    _proxyGuards[kv.Key] = g;
                }

                var inp = p.GetComponent<PlayerInput>();

                // ① 瞄准必须靠"按住投掷键"维持
                if (inp != null && !inp.inputThrowHeld && p.IsAiming)
                {
                    p.StopAiming();
                    if (!g.AimLogged)
                    {
                        g.AimLogged = true;
                        Plugin.Log.LogInfo(
                            $"[代理卡死] 代理 #{kv.Key} 没按着投掷键却还在瞄准，已 StopAiming()");
                    }
                }
                else if (inp != null && inp.inputThrowHeld)
                {
                    g.AimLogged = false;
                }

                // ② 位移看门狗
                var pos = p.transform.position;
                bool moved = (pos - g.LastPos).sqrMagnitude > 0.0025f;   // 位移 > 0.05 格
                if (moved)
                {
                    g.LastPos = pos;
                    if (g.FixCount > 0)
                    {
                        Plugin.Log.LogInfo($"[代理卡死] 代理 #{kv.Key} 已恢复移动（本段累计按回 {g.FixCount} 次）");
                    }
                    g.InputSince = 0f;
                    g.StuckSince = 0f;
                    g.FixCount = 0;
                    continue;
                }

                Vector2 want = inp != null ? inp.inputMove : Vector2.zero;
                if (want.sqrMagnitude < 0.09f)
                {
                    g.InputSince = 0f;
                    g.StuckSince = 0f;
                    continue;
                }
                if (g.InputSince <= 0f) g.InputSince = now;
                if (now - g.InputSince < StuckInputTime) continue;
                if (g.StuckSince <= 0f) g.StuckSince = now;

                float stuckFor = now - g.InputSince;
                float dashCd = ReadFloat(p, "dashCooldownTimer");
                float lungeCd = ReadFloat(p, "lungeCooldownTimer");

                // 有正当理由就别碰
                bool legit =
                    p.IsDashing || p.IsStunned || p.IsFrozen || p.isShowingOff ||
                    p.isLunging || p.IsInManhole ||
                    (dashCd > 0.001f && stuckFor < StuckTolerate) ||
                    (lungeCd > 0.001f && stuckFor < StuckTolerate) ||
                    (p.isSpawningIn && stuckFor < SpawnInTolerate);
                if (legit)
                {
                    if (now - g.LastGateLog > 2f)
                    {
                        g.LastGateLog = now;
                        Plugin.Log.LogInfo(
                            $"[代理卡死] 代理 #{kv.Key} 有输入但没动 {stuckFor:F1}s，理由看着正当，暂不处理：" +
                            DumpGates(p, inp));
                    }
                    continue;
                }

                bool needFix =
                    !p.canWalk || !p.canRotate || p.isLunging ||
                    dashCd > 0.001f || lungeCd > 0.001f ||
                    (p.isSpawningIn && stuckFor >= SpawnInTolerate);

                if (!needFix)
                {
                    // 闸门全是开的还不走 —— 说明不是闸门问题，留证据别瞎改
                    if (now - g.LastNoGateLog > 5f)
                    {
                        g.LastNoGateLog = now;
                        Plugin.Log.LogWarning(
                            $"[代理卡死] 代理 #{kv.Key} 有输入、闸门全开，但 {stuckFor:F1}s 没动：" +
                            DumpGates(p, inp));
                    }
                    continue;
                }

                // ③ 没有正当理由 → 把闸门按回去
                g.FixCount++;
                p.canWalk = true;
                p.canRotate = true;
                p.isLunging = false;
                if (dashCd > 0.001f) WriteFloat(p, "dashCooldownTimer", 0f);
                if (lungeCd > 0.001f) WriteFloat(p, "lungeCooldownTimer", 0f);
                if (p.isSpawningIn && stuckFor >= SpawnInTolerate) p.isSpawningIn = false;
                g.StuckSince = 0f;

                if (g.FixCount <= 3 || g.FixCount % 10 == 0)
                {
                    Plugin.Log.LogWarning(
                        $"[代理卡死] 代理 #{kv.Key} 有输入却 {stuckFor:F1}s 没动，闸门已按回正常值" +
                        $"（第 {g.FixCount} 次）：" + DumpGates(p, inp));
                }
            }
        }

        /// <summary>把代理所有"能不能走"的闸门一次性打出来，别再靠猜。</summary>
        private static string DumpGates(Player p, PlayerInput inp)
        {
            if (p == null)
            {
                return "null";
            }
            return "[canWalk=" + p.canWalk +
                   " canRotate=" + p.canRotate +
                   " spawnIn=" + p.isSpawningIn +
                   " lunging=" + p.isLunging +
                   " stunned=" + p.IsStunned +
                   " showingOff=" + p.isShowingOff +
                   " frozen=" + p.IsFrozen +
                   " dashing=" + p.IsDashing +
                   " manhole=" + p.IsInManhole +
                   " actorState=" + p.actorState +
                   " dashCd=" + ReadFloat(p, "dashCooldownTimer").ToString("F2") +
                   " lungeCd=" + ReadFloat(p, "lungeCooldownTimer").ToString("F2") +
                   " atkCd=" + ReadFloat(p, "attackCooldownTimer").ToString("F2") +
                   " slide=" + ReadFloat(p, "slideFactor").ToString("F2") +
                   " timeScaler=" + p.timeScaler.ToString("F2") +
                   " aimTimer=" + ReadFloat(p, "aimTimer").ToString("F2") +
                   " IsAiming=" + p.IsAiming +
                   " HasDiscs=" + p.HasDiscs +
                   " attacksLeft=" + p.attacksLeft +
                   " retrieve=" + p.retrieveCharge.ToString("F2") +
                   " |vel|=" + p.velocity.magnitude.ToString("F2") +
                   " input=" + (inp != null ? inp.inputMove.ToString() : "无") +
                   " Held=" + (inp != null && inp.inputThrowHeld) +
                   " Blocked=" + (inp != null && inp.inputThrowIsBlocked) +
                   " InEnabled=" + (inp != null && inp.inputIsEnabled) +
                   "]";
        }

        // 反射读游戏自己的字段（protected 的那几个计时器），
        // 顺着基类往上找，找不到就返回 -999 而不是抛异常。
        private static readonly Dictionary<string, System.Reflection.FieldInfo> _fieldCache =
            new Dictionary<string, System.Reflection.FieldInfo>();

        private static System.Reflection.FieldInfo FindField(Type t, string name)
        {
            while (t != null)
            {
                var key = t.FullName + "." + name;
                if (_fieldCache.TryGetValue(key, out var cached))
                {
                    return cached;
                }
                var f = t.GetField(name, System.Reflection.BindingFlags.Instance
                    | System.Reflection.BindingFlags.Public
                    | System.Reflection.BindingFlags.NonPublic
                    | System.Reflection.BindingFlags.DeclaredOnly);
                if (f != null)
                {
                    _fieldCache[key] = f;
                    return f;
                }
                t = t.BaseType;
            }
            return null;
        }

        private static float ReadFloat(object o, string name)
        {
            if (o == null)
            {
                return -999f;
            }
            try
            {
                var f = FindField(o.GetType(), name);
                return f != null && f.FieldType == typeof(float) ? (float)f.GetValue(o) : -999f;
            }
            catch
            {
                return -999f;
            }
        }

        private static void WriteFloat(object o, string name, float value)
        {
            if (o == null)
            {
                return;
            }
            try
            {
                var f = FindField(o.GetType(), name);
                if (f != null && f.FieldType == typeof(float))
                {
                    f.SetValue(o, value);
                }
            }
            catch { }
        }

        // ───────────────────────── 诊断 ─────────────────────────
    }
}
