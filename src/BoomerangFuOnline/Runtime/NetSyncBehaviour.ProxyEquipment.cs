using System;
using System.Collections;
using System.Collections.Generic;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    public sealed partial class NetSyncBehaviour
    {
        private void ApplyProxyEquipment(Player target, int slotInSnapshot, byte flags, byte disguise)
        {
            // 金镖归属和蓄时统一在 ApplyGoldenState 中读取同一帧。
            // ★ 2.25.55：每秒汇总（min / max / 倒退次数），抖动再快也躲不过极差。
            try
            {
                var smSec = Singleton<SettingsManager>.Instance;
                if (smSec != null && smSec.matchType == SettingsManager.MatchType.GoldenDisc
                    && target.HasGoldenDisc != Player.HoldingGoldenDisc.No)
                {
                    int pidS = target.playerID;
                    UnityEngine.UI.Image imgS;
                    if (!_goldenClockCache.TryGetValue(pidS, out imgS) || imgS == null)
                    {
                        const System.Reflection.BindingFlags FS = System.Reflection.BindingFlags.Instance
                            | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
                        var fS = typeof(Player).GetField("goldenTimeUIClock", FS);
                        imgS = fS != null ? fS.GetValue(target) as UnityEngine.UI.Image : null;
                        _goldenClockCache[pidS] = imgS;
                    }
                    if (imgS != null)
                    {
                        float fillS = imgS.fillAmount;
                        float bucketS;
                        if (!_goldenSecBucket.TryGetValue(pidS, out bucketS) || bucketS <= 0f)
                        {
                            _goldenSecBucket[pidS] = 1f;
                            _goldenSecMin[pidS] = fillS;
                            _goldenSecMax[pidS] = fillS;
                            _goldenSecDown[pidS] = 0;
                        }
                        else
                        {
                            _goldenSecBucket[pidS] = bucketS - Time.unscaledDeltaTime;
                            if (fillS < _goldenSecMin[pidS]) { _goldenSecMin[pidS] = fillS; }
                            if (fillS > _goldenSecMax[pidS]) { _goldenSecMax[pidS] = fillS; }
                            float prevS;
                            if (_goldenFillPrev.TryGetValue(pidS, out prevS) && fillS < prevS - 0.002f)
                            {
                                int dn;
                                _goldenSecDown.TryGetValue(pidS, out dn);
                                _goldenSecDown[pidS] = dn + 1;
                            }
                            if (_goldenSecBucket[pidS] <= 0f)
                            {
                                int ln;
                                _goldenSecLines.TryGetValue(pidS, out ln);
                                if (ln < 25)
                                {
                                    _goldenSecLines[pidS] = ln + 1;
                                    var gmS = Singleton<GameManager>.Instance;
                                    var sbS = new System.Text.StringBuilder("[金镖圈秒采样] 代理 #");
                                    sbS.Append(pidS);
                                    sbS.Append(" 填min=").Append(_goldenSecMin[pidS].ToString("F3"));
                                    sbS.Append(" max=").Append(_goldenSecMax[pidS].ToString("F3"));
                                    sbS.Append(" 倒退=").Append(_goldenSecDown[pidS]);
                                    sbS.Append(" 蓄时=").Append(target.goldenHoldTime.ToString("F2"));
                                    sbS.Append(" 目标=").Append(gmS != null ? gmS.goldenGoalScore.ToString("F2") : "?");
                                    Plugin.Log.LogInfo(sbS.ToString());
                                }
                            }
                        }
                    }
                }
            }
            catch { }

            try
            {
                var smJit = Singleton<SettingsManager>.Instance;
                if (smJit != null && smJit.matchType == SettingsManager.MatchType.GoldenDisc
                    && target.HasGoldenDisc != Player.HoldingGoldenDisc.No)
                {
                    int pidJ = target.playerID;
                    UnityEngine.UI.Image imgJ;
                    if (!_goldenClockCache.TryGetValue(pidJ, out imgJ) || imgJ == null)
                    {
                        const System.Reflection.BindingFlags FJ = System.Reflection.BindingFlags.Instance
                            | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
                        var fJ = typeof(Player).GetField("goldenTimeUIClock", FJ);
                        imgJ = fJ != null ? fJ.GetValue(target) as UnityEngine.UI.Image : null;
                        _goldenClockCache[pidJ] = imgJ;
                    }
                    if (imgJ != null)
                    {
                        float fillNow = imgJ.fillAmount;
                        float holdNow = target.goldenHoldTime;
                        float fillPrev;
                        if (_goldenFillPrev.TryGetValue(pidJ, out fillPrev)
                            && fillNow < fillPrev - 0.004f)
                        {
                            int cJit;
                            _goldenJitterCount.TryGetValue(pidJ, out cJit);
                            cJit++;
                            _goldenJitterCount[pidJ] = cJit;
                            int lJit;
                            _goldenJitterLogged.TryGetValue(pidJ, out lJit);
                            if (lJit < 40)
                            {
                                _goldenJitterLogged[pidJ] = lJit + 1;
                                float holdPrev;
                                _goldenHoldPrev.TryGetValue(pidJ, out holdPrev);
                                var gmJ = Singleton<GameManager>.Instance;
                                var sbJ = new System.Text.StringBuilder("[金镖抖] 代理 #");
                                sbJ.Append(pidJ);
                                sbJ.Append(" 填 ").Append(fillPrev.ToString("F3")).Append("→").Append(fillNow.ToString("F3"));
                                sbJ.Append(" 蓄时 ").Append(holdPrev.ToString("F2")).Append("→").Append(holdNow.ToString("F2"));
                                sbJ.Append(" 目标=").Append(gmJ != null ? gmJ.goldenGoalScore.ToString("F2") : "?");
                                sbJ.Append(" 累计=").Append(cJit);
                                Plugin.Log.LogInfo(sbJ.ToString());
                            }
                        }
                        _goldenFillPrev[pidJ] = fillNow;
                        _goldenHoldPrev[pidJ] = holdNow;
                    }
                }
            }
            catch { }

            // ★ 2.25.52：金镖计时圈运行时采样（只打数值，4Hz，每个代理最多 40 条）。
            // 看三件事：圈的 Canvas 是不是在被反复开关、Animator 的 IsVisible 是不是在跳、
            // fillAmount 是不是在来回振荡。哪个在跳，就说明是哪条路在打架。
            try
            {
                var smGold = Singleton<SettingsManager>.Instance;
                if (smGold != null && smGold.matchType == SettingsManager.MatchType.GoldenDisc
                    && target.HasGoldenDisc != Player.HoldingGoldenDisc.No)
                {
                    float dueGold;
                    if (!_goldenUiSampleAt.TryGetValue(target.playerID, out dueGold)
                        || Time.realtimeSinceStartup >= dueGold)
                    {
                        _goldenUiSampleAt[target.playerID] = Time.realtimeSinceStartup + 0.25f;
                        int nGold;
                        _goldenUiSampleCount.TryGetValue(target.playerID, out nGold);
                        if (nGold < 40)
                        {
                            _goldenUiSampleCount[target.playerID] = nGold + 1;
                            const System.Reflection.BindingFlags F = System.Reflection.BindingFlags.Instance
                                | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public;
                            var fClock = typeof(Player).GetField("goldenTimeUIClock", F);
                            var fCanvas = typeof(Player).GetField("goldenTimeUI", F);
                            var clockImg = fClock != null ? fClock.GetValue(target) as UnityEngine.UI.Image : null;
                            var canvasUi = fCanvas != null ? fCanvas.GetValue(target) as Canvas : null;
                            var animUi = canvasUi != null ? canvasUi.GetComponent<Animator>() : null;
                            var sbGold = new System.Text.StringBuilder("[金镖圈诊断] 代理 #");
                            sbGold.Append(target.playerID);
                            sbGold.Append(" 持=").Append(target.HasGoldenDisc);
                            sbGold.Append(" 圈enabled=").Append(canvasUi != null && canvasUi.enabled ? 1 : 0);
                            sbGold.Append(" 圈物体=").Append(canvasUi != null && canvasUi.gameObject.activeInHierarchy ? 1 : 0);
                            sbGold.Append(" 视=").Append(animUi != null && animUi.GetBool("IsVisible") ? 1 : 0);
                            sbGold.Append(" 填=").Append(clockImg != null ? clockImg.fillAmount.ToString("F3") : "?");
                            sbGold.Append(" 图on=").Append(clockImg != null && clockImg.enabled ? 1 : 0);
                            // ★ 2.25.53：再加两项 —— 圈的缩放 / Animator 状态与播放进度。
                            // 如果动画在被反复重启（nt 一直回 0）或缩放每帧在变，
                            // 那就是「抽搐」的真正来源，跟金镖状态本身没关系。
                            if (canvasUi != null)
                            {
                                var lsUi = canvasUi.transform.localScale;
                                sbGold.Append(" 圈缩放=(").Append(lsUi.x.ToString("F2")).Append(',')
                                    .Append(lsUi.y.ToString("F2")).Append(')');
                                var lsCh = target.transform.localScale;
                                sbGold.Append(" 角色缩放=(").Append(lsCh.x.ToString("F2")).Append(',')
                                    .Append(lsCh.y.ToString("F2")).Append(')');
                                sbGold.Append(" 圈位=(").Append(canvasUi.transform.position.x.ToString("F1"))
                                    .Append(',').Append(canvasUi.transform.position.y.ToString("F1")).Append(')');
                                // ★ 2.25.56：再加朝向 —— 圈如果每帧被父物体带着转，这里会看到 z 在跳。
                                sbGold.Append(" 圈rotZ=").Append(canvasUi.transform.rotation.eulerAngles.z.ToString("F1"));
                            }
                            if (animUi != null)
                            {
                                var stUi = animUi.GetCurrentAnimatorStateInfo(0);
                                sbGold.Append(" 圈态=").Append(stUi.shortNameHash);
                                sbGold.Append(" 圈nt=").Append(stUi.normalizedTime.ToString("F2"));
                            }
                            sbGold.Append(" 蓄时=").Append(target.goldenHoldTime.ToString("F2"));
                            var gmGold = Singleton<GameManager>.Instance;
                            sbGold.Append(" 目标=").Append(gmGold != null ? gmGold.goldenGoalScore.ToString("F2") : "?");
                            Plugin.Log.LogInfo(sbGold.ToString());
                        }
                    }
                }
            }
            catch { }

            // ★ 2.24.0：代理（对端玩家）的伪装形态也按主机给的下标摆。
            ApplyDisguise(target, disguise);

            // 数量要还原成 0/1/2：bit1 = 有镖，bit7 = 有两颗
            int wantDiscs = (flags & (1 << 1)) == 0
                ? 0
                : ((flags & (1 << 7)) != 0 ? 2 : 1);

            if (slotInSnapshot >= 0 && slotInSnapshot < SlotMap.MaxSlots)
            {
                var hand = Session.DiscHands[slotInSnapshot];
                if (hand.Seq != 0) wantDiscs = hand.Has;
            }

            // 每帧强制写，不能只在变化时写。
            // 游戏里 attacksLeft 和 HasDiscs 是联动的，代理不跑 ThrowDisc，
            // attacksLeft 一直是初始值，HasDiscs 会被游戏自己的逻辑改回去 ——
            // 表现就是"主机扔了、客机一直举着"。
            if (target.HasDiscs != wantDiscs)
            {
                Diag.Log(
                    $"[持镖同步] 代理 #{target.playerID} {target.HasDiscs} → {wantDiscs} (flags={flags})");
            }
            target.HasDiscs = wantDiscs;

            // 直接写 Animator 参数 + 手上的镖 Renderer，绕开 HasDiscs 整套联动。
            //
            // 原因：Player.cs:868 有自动补镖逻辑
            //     if (spawnNewDisc && HasDiscs + pendingDiscs < 2) { ... }
            // 代理的 HasDiscs 被设成 0 之后会立刻补一颗回来，
            // 于是 HasDiscs 每帧在 0/1 之间抖动，动画状态机就停在"持镖"上。
            if (target.character != null)
            {
                if (_lastWantDiscs != target.playerID * 10 + wantDiscs)
                {
                    _lastWantDiscs = target.playerID * 10 + wantDiscs;
                    Diag.Log($"[持镖同步] 强制动画 HasDiscs={wantDiscs} (代理 #{target.playerID})");
                }
                if (target.character.anim != null && !IsSwinging(target.playerID))
                {
                    target.character.anim.SetInteger("HasDiscs", wantDiscs);
                }
                bool swinging;
                _proxyAttacking.TryGetValue(target.playerID, out swinging);
                float swingUntil;
                if (_attackUntil.TryGetValue(target.playerID, out swingUntil)
                    && Time.realtimeSinceStartup < swingUntil)
                {
                    swinging = true;   // 2.25.33：事件计数触发的挥刀窗口
                }
                if (!swinging)
                {
                    target.character.SetMeleeDiscs(wantDiscs);
                }
                if (!swinging && target.IsAttacking)
                {
                    target.IsAttacking = false;   // 窗口结束，收手
                }
            }
        }
    }
}
