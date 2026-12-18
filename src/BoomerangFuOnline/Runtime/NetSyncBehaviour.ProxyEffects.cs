using System;
using System.Collections;
using System.Collections.Generic;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    public sealed partial class NetSyncBehaviour
    {
        private void ApplyProxyEffects(Player target, int slotInSnapshot, byte flags, int powerup, byte ext, int livesLeft, byte actorState)
        {
            // 移动状态：驱动 MoveSpeed 动画参数，否则代理会一直播放跑步动画
            bool wantMoving = (flags & (1 << 3)) != 0;
            if (target.character != null && target.character.anim != null && !IsSwinging(target.playerID))
            {
                float curSpeed = target.character.anim.GetFloat("MoveSpeed");
                float wantSpeed = wantMoving ? 1f : 0f;
                if (Mathf.Abs(curSpeed - wantSpeed) > 0.05f)
                {
                    target.character.anim.SetFloat("MoveSpeed", wantSpeed);
                    if (_moveDiag++ % 20 == 0)
                    {
                        Plugin.Log.LogInfo(
                            $"[移动同步] 代理 #{target.playerID} MoveSpeed {curSpeed:F2} → {wantSpeed} " +
                            $"(flags={flags}) 读回={target.character.anim.GetFloat("MoveSpeed"):F2}");
                    }
                }
            }

            // 举手 = 瞄准 或 召回。
            //
            // 游戏里长按 L 同时干两件事：Aim()（举手瞄准）和累加 retrieveCharge（召回）。
            // 而召回时 IsAiming 不一定成立（aimTimer 会被重置），所以只跟 IsAiming 的话，
            // 主机在召回时手是举着的，客机这边却完全不举手 —— 这就是你看到的现象。
            // 瞄准：只跟 IsAiming。
            // 召回时不举手 —— 主机召回本来就不显示箭头（实测），
            // 我之前把"召回"也算进举手条件，才多出那个黑色箭头。
            // 保护罩：无敌（复活/出生）+ 道具护盾，两个都要跟着主机。
            // 客机 diagnose 显示 Invulnerable=False 而主机是 True —— 就是这个没同步，
            // 表现是"主机有保护罩，客机视角自己没有"。
            bool wantInvuln = (flags & (1 << 5)) != 0;
            if (target.IsInvulnerable != wantInvuln)
            {
                target.IsInvulnerable = wantInvuln;
                Plugin.Log.LogInfo($"[保护罩同步] 代理 #{target.playerID} 无敌={wantInvuln}");
            }

            bool wantShield = (flags & (1 << 6)) != 0;
            if (target.IsShielded != wantShield)
            {
                target.IsShielded = wantShield;
                Plugin.Log.LogInfo($"[保护罩同步] 代理 #{target.playerID} 护盾={wantShield}");
            }

            // ★ 2.25.25：代理的挥刀表现（Ext bit3）。
            // 代理不跑本地 Lunge（输入是空的），所以 character.anim 的 AttackRight
            // 从来没人触发 —— 这就是"客机看不到别人挥刀"。
            // 用边沿触发：只在 false→true 时播一次，避免每帧重播。
            bool wantAttack = (ext & 8) != 0;
            if (wantAttack)
            {
                _sawAttackBit++;
            }
            bool wasAttacking;
            _proxyAttacking.TryGetValue(target.playerID, out wasAttacking);
            if (wantAttack != wasAttacking)
            {
                if (target.character == null || target.character.anim == null)
                {
                    Plugin.Log.LogWarning(
                        $"[挥刀同步] 代理 #{target.playerID} character/anim 为空" +
                        $"（character={target.character != null}）");
                }
                else
                {
                    try
                    {
                        if (wantAttack)
                        {
                            target.IsAttacking = true;
                            target.character.SetMeleeDiscs(2);
                            // 由回放帧中的 AttackSeq 触发一次原生挥刀，避免重复触发。
                        }
                        else
                        {
                            target.IsAttacking = false;   // setter 会 SetMeleeDiscs(实际镖数)
                        }
                        Plugin.Log.LogInfo(
                            $"[挥刀同步] 代理 #{target.playerID} 挥刀={wantAttack} " +
                            $"当前镖数={target.HasDiscs}");
                    }
                    catch (System.Exception ex)
                    {
                        Plugin.Log.LogWarning($"[挥刀同步] 代理 #{target.playerID} 播挥刀失败：{ex.Message}");
                    }
                }
            }
            _proxyAttacking[target.playerID] = wantAttack;

            // 2.25.29：**跨帧**看动画状态（SetTrigger 当帧读到的还是旧状态，不能作证）。
            // 只在 hash 变化时打一行，用来判断"到底进没进 Attack 状态"。
            try
            {
                if (target.character != null && target.character.anim != null)
                {
                    int hash = target.character.anim.GetCurrentAnimatorStateInfo(0).fullPathHash;
                    // ★ 2.25.32：第一次见到这个代理时，检查它的 AnimatorController。
                    // 证据：主机确证写了 Ext=8、客机也确实触发了 SetTrigger，
                    // 但一条状态变化都没有 —— 状态机压根没响应这个 trigger。
                    // 最可能是代理的 controller 不是 gameplay 那份（UI 版没有 Attack 状态）。
                    if (!_animHash.ContainsKey(target.playerID))
                    {
                        string ctrlName = "null";
                        string gpName = "null";
                        var ctrl = target.character.anim.runtimeAnimatorController;
                        var gp = target.character.animControllerGameplay;
                        if (ctrl != null) { ctrlName = ctrl.name; }
                        if (gp != null) { gpName = gp.name; }
                        Plugin.Log.LogInfo(
                            $"[动画同步] 代理 #{target.playerID} 控制器={ctrlName} gameplay={gpName} 初始状态={hash}");
                        if (gp != null && ctrl != gp)
                        {
                            target.character.anim.runtimeAnimatorController = gp;
                            Plugin.Log.LogWarning(
                                $"[动画同步] 代理 #{target.playerID} 控制器不是 gameplay 版，已强制切换");
                        }
                    }
                    int lastHash;
                    if (_animHash.TryGetValue(target.playerID, out lastHash) && lastHash != hash
                        && _animHashDiag++ < 40)
                    {
                        Plugin.Log.LogInfo(
                            $"[动画同步] 代理 #{target.playerID} 状态 {lastHash} → {hash}" +
                            $"（挥刀={wantAttack} ext={ext} 槽={slotInSnapshot} 速度={target.character.anim.speed:F2}" +
                            $" enabled={target.character.anim.enabled}）");
                    }
                    _animHash[target.playerID] = hash;
                }
            }
            catch { }

            // ★ 2.25.61：冲刺姿态（Ext bit4）。
            // 走原版 setter（Actor.cs:437-448）：它自己 SetBool("IsDashing") 并在结束时 Stop 拖尾；
            // 开始冲刺时我们补一次 dashTrail.Play()（原版是在 StartDash 里放的）。
            try
            {
                bool wantDash = (ext & 16) != 0;
                // ★ 2.25.62：**每帧重申**，不能只在上升沿写一次。
                //
                // 实测日志：`[冲刺同步] 代理 #2 冲刺=True ext=16` 连出 12 条 —— 说明
                // 我们写进去的 true 每一帧都被打回 false。原因在反编译里：
                // Actor 自己的冲刺更新（Actor.cs:2155-2188）在 FixedUpdate 里按
                // currentDashAmt/dashTimer 重新算一次 IsDashing，代理没有本地冲刺输入，
                // 于是每个物理步都算出 false。
                // 写法调整：只要主机说在冲刺，每次渲染前都重申 true（setter 自带去重，
                // 重复赋同值不会有额外开销）；结束时用一次 false 收尾。
                if (wantDash)
                {
                    if (!target.IsDashing)
                    {
                        if (target.dashTrail != null)
                        {
                            target.dashTrail.Play();
                        }
                        if (_dashSyncDiag++ < 12)
                        {
                            Plugin.Log.LogInfo($"[冲刺同步] 代理 #{target.playerID} 冲刺开始 ext={ext}");
                        }
                    }
                    target.IsDashing = true;   // 每帧压过 Actor.FixedUpdate 的重算
                }
                else if (target.IsDashing)
                {
                    target.IsDashing = false;
                    if (_dashSyncDiag++ < 24)
                    {
                        Plugin.Log.LogInfo($"[冲刺同步] 代理 #{target.playerID} 冲刺结束 ext={ext}");
                    }
                }
            }
            catch { }

            // 手里的道具：图标和"下一次扔出去是什么镖"都要跟主机一致。
            // 以前完全没同步，客机那边是本地随机出来的一个 —— 表现为
            // "主机显示分裂镖、客机显示冰冻镖，但扔出来两边都是分裂"。
            // 命数由主机权威：本地多判一次落水也会被这里覆盖回来，
            // 这就是"一下掉两条命"的最终解法（动画照常播，数字只听主机）。
            if (livesLeft >= 0 && target.numLivesLeft != livesLeft)
            {
                int before = target.numLivesLeft;
                target.numLivesLeft = livesLeft;
                if (before != livesLeft)
                {
                    Plugin.Log.LogInfo(
                        $"[命数同步] 代理 #{target.playerID} 命数 {before} → {livesLeft}");
                }
            }

            var wantPower = (PowerupType)powerup;
            if (target.activePowerup != wantPower)
            {
                var oldPower = target.activePowerup;
                target.activePowerup = wantPower;

                // 清空或失去技能时不能把剩余的旧技能当作刚拾取。
                if (((int)wantPower & ~(int)oldPower) == 0)
                {
                    _powerShowRetryAt.Remove(target.playerID);
                    _lastShownPowerMask.Remove(target.playerID);
                    goto skipPowerShow;
                }

                // 头顶那个道具名/图标是 AlertBar 在**拾取那一刻**被
                // Powerup.cs:250 调用 ShowPowerup 才画的，代理不跑拾取判定，
                // 所以得由我们补一次。
                //
                // 注意只能传**单一类型**：activePowerup 是位掩码，手里有两三个道具时
                // 是组合值（比如 Shield | ExtraDisc）。ShowPowerup 里
                // GetPowerupNameString/GetPowerupSprite 只认单一枚举，喂组合值会取不到
                // 图标和名字 —— 客机那边显示成一个红图标就是这么来的。
                try
                {
                    if (!_proxyState.ContainsKey(target.playerID))
                    {
                        goto skipPowerShow;
                    }
                    // 2.4.98：开局头 3.5 秒不弹提示（原来是 2 秒，道具同步偶尔更晚到）。
                    // 主机每局开局手里就带着上一局的道具，客机这边第一帧是 None、
                    // 第二帧变成那个道具 —— 看起来就像"开局又捡了一次"。
                    if (Time.realtimeSinceStartup - _matchStartAt < 3.5f)
                    {
                        goto skipPowerShow;
                    }

                    int maskNow = (int)wantPower;
                    bool alreadyShown =
                        _lastShownPowerMask.TryGetValue(target.playerID, out int lastMask)
                        && lastMask == maskNow
                        && _lastShownPowerAt.TryGetValue(target.playerID, out float lastShown)
                        && Time.realtimeSinceStartup - lastShown < 6f;
                    if (alreadyShown)
                    {
                        goto skipPowerShow;
                    }
                    _lastShownPowerMask[target.playerID] = maskNow;
                    _lastShownPowerAt[target.playerID] = Time.realtimeSinceStartup;

                    if (target.alertBar != null && wantPower != PowerupType.None)
                    {
                        int added = (int)wantPower & ~(int)oldPower;
                        PowerupType show;
                        if (added != 0)
                        {
                            // 取最低的那一位（本次新拿到的那个）
                            show = (PowerupType)(added & (-added));
                        }
                        else
                        {
                            // 没新增（道具用完了/被抢了），就用剩下的第一个
                            int bits = (int)wantPower;
                            show = (PowerupType)(bits & (-bits));
                        }
                        // 2.4.83：AlertBar.ShowPowerup 内部第一行判的是
                        //     player.actorState == Actor.ActorState.Alive
                        // 这里的 player 是 AlertBar 自己的字段，不一定指向这个代理
                        // （代理的 AlertBar 是从 prefab 复制的，player 可能还是别人）。
                        // 指向错的人时，判断用的是别人的状态 —— 明明 Alive 也会静默返回，
                        // 表现就是"客机只看到图标/什么都看不到"。先校正再调。
                        try
                        {
                            if (target.alertBar.player != target)
                            {
                                target.alertBar.player = target;
                            }
                        }
                        catch { }

                        // 2.4.84：直接托住 AlertBar 的显示部件，绕开 ShowPowerup 内部
                        // 那个 player.actorState 条件（代理的 AlertBar 从 prefab 复制，
                        // 条件经常不成立，于是调用"成功"但屏上什么都没有）。
                        ForcePowerupAlert(target, show);
                        // 0.6 秒后再补一次：AlertBar 只有一个槽位，可能被别的提示顶掉
                        _powerShowRetryAt[target.playerID] = Time.realtimeSinceStartup + 0.6f;
                        _powerShowRetryType[target.playerID] = show;
                        Plugin.Log.LogInfo(
                            $"[道具同步] 代理 #{target.playerID} 道具 {oldPower}({(int)oldPower}) → " +
                            $"{wantPower}({(int)wantPower})，头顶显示 {show}");
                    }
                }
                catch (System.Exception ex)
                {
                    Plugin.Log.LogWarning("[道具同步] 显示道具失败：" + ex.Message);
                }
            }
        skipPowerShow:;

            // 补播一次头顶道具提示（2.4.76）
            if (_powerShowRetryAt.TryGetValue(target.playerID, out float retryAt)
                && Time.realtimeSinceStartup >= retryAt)
            {
                _powerShowRetryAt.Remove(target.playerID);
                if (_powerShowRetryType.TryGetValue(target.playerID, out PowerupType retryType)
                    && retryType != PowerupType.None && target.alertBar != null)
                {
                    Plugin.Log.LogInfo(
                        $"[道具同步] 代理 #{target.playerID} 提示 {retryType} " +
                        $"仍在显示={target.alertBar.currentPowerup == retryType}（不补播）");
                }
            }
        }
    }
}
