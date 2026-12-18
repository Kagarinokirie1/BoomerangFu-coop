// 此段保留同一方法的完整控制流和相关字段，继续拆分会割裂状态处理。其余职责已按模块分文件。
using System;
using System.Collections;
using System.Collections.Generic;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    public sealed partial class NetSyncBehaviour
    {
        private void DiagTick()
        {
            _diagTimer -= Time.unscaledDeltaTime;
            if (_diagTimer > 0f)
            {
                return;
            }
            _diagTimer = 3f;

            var gm = Singleton<GameManager>.Instance;
            if (gm == null)
            {
                return;
            }

            // 地图结构指纹：把所有静态渲染体的世界坐标量化后哈希。
            // 两边数值一致 = 地图摆放完全相同；不一致 = 关卡生成真的不同步。
            if (_mapHashDump++ < 3)
            {
                var rends = UnityEngine.Object.FindObjectsOfType<MeshRenderer>();
                var rends2 = UnityEngine.Object.FindObjectsOfType<SpriteRenderer>();
                long h = 17;
                int counted = 0;
                for (int i = 0; i < rends.Length; i++)
                {
                    var r = rends[i];
                    if (r == null) { continue; }
                    var p = r.transform.position;
                    h = h * 31 + (long)Mathf.RoundToInt(p.x * 10f);
                    h = h * 31 + (long)Mathf.RoundToInt(p.y * 10f);
                    counted++;
                }
                for (int i = 0; i < rends2.Length; i++)
                {
                    var r = rends2[i];
                    if (r == null) { continue; }
                    var p = r.transform.position;
                    h = h * 31 + (long)Mathf.RoundToInt(p.x * 10f);
                    h = h * 31 + (long)Mathf.RoundToInt(p.y * 10f);
                    counted++;
                }
                Plugin.Log.LogInfo(
                    $"[地图指纹] {Session.Role} 渲染体={counted} 哈希={h & 0x7FFFFFFF}");
            }

            // 客机：收到主机的对局设置就套用。
            //
            // 这必须先于关卡里的道具生成逻辑，否则客机会按自己的设置刷道具
            // （实测客机池子只有 ExtraDisc，于是拼命刷，而主机一个都不刷）。
            // 按"设置包序号"判断要不要套用，而不是只认第一次。
            //
            // 以前是 _settingsApplied 这个一次性开关：第一局套上之后就再也不刷新了。
            // 结果"退出比赛 → 重新开局"之后，客机还挂着上一局的胜利局数 ——
            // 回合结算的圆点条（UIMenuRoundEnd.CreateScorePoints(matchScoreGoal)）长度就对不上。
            if (Session.Role == NetRole.Client && Session.HasMatchSettings && _appliedSetSeq != Session.Set_Seq)
            {
                var smC = Singleton<SettingsManager>.Instance;
                if (smC != null && smC.MatchSettings != null)
                {
                    _appliedSetSeq = Session.Set_Seq;
                    Patches.MatchSettingsEarlyPatch.ApplyRules(smC, Session);
                    smC.MatchSettings.playersHaveLives = Session.Set_Lives;
                    smC.MatchSettings.availablePowerups = (PowerupType)Session.Set_AvailablePowerups;
                    // 胜利局数：客机自己 PrimedVictoryCondition 时的 numPlayers/numBots 跟主机不同，
                    // 算出来的 matchScoreGoal 自然也不同 —— 界面上两条进度条就对不上了。
                    // 直接用主机算好的那个。
                    if (Session.Set_ScoreGoal > 0)
                    {
                        smC.matchScoreGoal = Session.Set_ScoreGoal;
                    }
                    if (System.Enum.IsDefined(typeof(MatchLength), Session.Set_MatchLength))
                    {
                        smC.MatchSettings.matchLength = (MatchLength)Session.Set_MatchLength;
                    }
                    _settingsApplied = true;
                    Plugin.Log.LogInfo(
                        $"[设置同步] 客机已套用：命数={smC.MatchSettings.playersHaveLives} " +
                        $"道具池={(int)smC.MatchSettings.availablePowerups} " +
                        $"胜利局数={smC.matchScoreGoal} 长度={smC.MatchSettings.matchLength}");

                    // 结算界面那排圆点是 CreateScorePoints(matchScoreGoal) 一次性建出来的，
                    // 之后没有任何代码会重建。客机开局时 matchScoreGoal 还是默认 10，
                    // 于是先建了 10 个点；等设置套用成 14 也没用 —— 点已经在那儿了。
                    // 这里套完设置立刻重建一次（Cleanup 会 Destroy 旧点，重复调用安全）。
                    try
                    {
                        var uiSet = Singleton<UIManager>.Instance;
                        var roundEnd = uiSet != null
                            ? uiSet.GetMenu(UIMenuBase.MenuType.RoundEnd) as UIMenuRoundEnd
                            : null;
                        // 只在"胜利局数真的变了"时才重建。
                        //
                        // 以前这里是每收到一次设置包就 ResetScores()。可主机每局开赛都会
                        // 重发一次设置（Set_Seq 一变就重发），客机于是每局都把结算界面那排
                        // 胜利圆点清空重画一次 —— 表现就是"每局结束结算页面时得分点先清零，
                        // 下一次结算才把点补回来"。分数本身没错，纯粹是重建时机的问题。
                        if (roundEnd != null && smC.matchScoreGoal != _lastScorePointGoal)
                        {
                            _lastScorePointGoal = smC.matchScoreGoal;
                            roundEnd.ResetScores();
                            Plugin.Log.LogInfo(
                                $"[设置同步] 结算圆点按新的胜利局数重建（{smC.matchScoreGoal} 个）");
                        }
                        else if (roundEnd != null)
                        {
                            Plugin.Log.LogInfo(
                                $"[设置同步] 胜利局数没变（{smC.matchScoreGoal}），保留现有结算圆点，不重建");
                        }
                    }
                    catch (System.Exception ex)
                    {
                        Plugin.Log.LogWarning("[设置同步] 重建结算圆点失败：" + ex.Message);
                    }

                    // 关键：重建道具池。
                    //
                    // MatchSettings.availablePowerups 只是"允许哪些道具"，
                    // 真正决定刷不刷的是 LevelManager.possiblePowerups —— 它是
                    // 在 BuildPossiblePowerups() 里按 availablePowerups 算出来的副本。
                    // 客机这个池子是按自己的旧设置（只有 ExtraDisc）建好的，
                    // 所以即使设置同步了，它还是会一直刷那唯一一种 —— 就是那个"金色飞镖"。
                    try
                    {
                        var lm = Singleton<LevelManager>.Instance;
                        if (lm != null)
                        {
                            lm.BuildPossiblePowerups();
                            Plugin.Log.LogInfo("[设置同步] 已按新设置重建客机的道具池");
                        }
                    }
                    catch (System.Exception ex)
                    {
                        Plugin.Log.LogWarning("[设置同步] 重建道具池失败：" + ex.Message);
                    }

                    // 血条的显示判断是在 Init 里做的（if (!PlayersHaveLives) 隐藏），
                    // 如果 Init 早于这次套用，它用的是客机自己的旧值（命数=5）——
                    // 那样该显示的血条就没出现。这里按新设置重新初始化一遍。
                    var gmBar = Singleton<GameManager>.Instance;
                    if (gmBar != null && gmBar.healthBars != null)
                    {
                        for (int bi = 0; bi < gmBar.healthBars.Length; bi++)
                        {
                            var bar = gmBar.healthBars[bi];
                            if (bar == null || bar.player == null)
                            {
                                continue;
                            }
                            try
                            {
                                bar.Init(bar.player, bar.player.transform);
                                Plugin.Log.LogInfo($"[设置同步] 血条 {bi} 按新设置重新初始化");
                            }
                            catch (System.Exception ex)
                            {
                                Plugin.Log.LogWarning("[设置同步] 血条重新初始化失败：" + ex.Message);
                            }
                        }
                    }
                }
            }

            // MatchSettings 对比：两边设置不一致会导致"一边刷道具一边不刷"、
            // "命数不一样"这类诡异差异。它从来没同步过。
            if (_settingsDump++ % 8 == 1)
            {
                try
                {
                    var sm = Singleton<SettingsManager>.Instance;
                    if (sm != null && sm.MatchSettings != null)
                    {
                        var ms = sm.MatchSettings;
                        Plugin.Log.LogInfo(
                            $"[设置对比] {Session.Role} " +
                            $"命数={sm.numStartingLives} 有命={ms.playersHaveLives} " +
                            $"回合数={ms.matchLength} 道具频率={ms.powerupSpawnFrequency} " +
                            $"可用道具={ms.availablePowerups} 可召回={ms.canRetrieveDiscs} " +
                            $"可偷={ms.canStealOpponentDiscs} 人数={sm.numPlayers} Bot={sm.numBots}");
                    }
                }
                catch (System.Exception ex)
                {
                    Plugin.Log.LogWarning("[设置对比] 出错：" + ex.Message);
                }
            }

            // 场上道具清单：类型 + 位置（找"金色飞镖"到底是什么）
            //
            // 两点修正：
            //   1) 之前只打前 6 次（约 18 秒），金镖晚刷出来根本抓不到 —— 改成持续打印、限流；
            //   2) 不能只看 GameManager.spawnedPowerups —— 实测金镖出现时这个列表是 0，
            //      说明它不在里面。这里改用全场景扫描 Powerup。
            {
                var gmP = Singleton<GameManager>.Instance;
                var allPw = UnityEngine.Object.FindObjectsOfType<Powerup>();
                int listCount = gmP != null && gmP.spawnedPowerups != null ? gmP.spawnedPowerups.Count : -1;
                if (allPw.Length > 0 && (allPw.Length != _lastPowerupSeen || _powerupDump % 40 == 0))
                {
                    _lastPowerupSeen = allPw.Length;
                    _powerupDump++;
                    var sbA = new System.Text.StringBuilder(
                        $"[道具清单] {Session.Role} 场景内={allPw.Length} 列表={listCount}:");
                    for (int i = 0; i < allPw.Length; i++)
                    {
                        var pw = allPw[i];
                        if (pw == null)
                        {
                            continue;
                        }
                        var p = pw.transform.position;
                        sbA.Append($" [{i}]{pw.power}({p.x:F1},{p.y:F1}) st={pw.powerupState} 名={pw.name}");
                    }
                    Plugin.Log.LogInfo(sbA.ToString());
                }
                if (gmP != null && gmP.spawnedPowerups != null && allPw.Length == 0)
                {
                    var sbP = new System.Text.StringBuilder(
                        $"[道具清单] {Session.Role} 共 {gmP.spawnedPowerups.Count} 个:");
                    for (int i = 0; i < gmP.spawnedPowerups.Count; i++)
                    {
                        var go = gmP.spawnedPowerups[i];
                        if (go == null)
                        {
                            continue;
                        }
                        var pw = go.GetComponent<Powerup>();
                        var p = go.transform.position;
                        sbP.Append($" [{i}]");
                        sbP.Append(pw != null ? pw.power.ToString() : "无Powerup");
                        sbP.Append("(").Append(p.x.ToString("F1")).Append(",")
                           .Append(p.y.ToString("F1")).Append(")");
                        if (pw != null)
                        {
                            sbP.Append(" state=").Append(pw.powerupState);
                        }
                        sbP.Append(" 名=").Append(go.name);
                    }
                    Plugin.Log.LogInfo(sbP.ToString());
                }
            }

            // 场景里各种"平台类"对象的数量（诊断用）
            if (_platDump++ < 3)
            {
                var traps = UnityEngine.Object.FindObjectsOfType<TrapFloor>();
                var movers = UnityEngine.Object.FindObjectsOfType<MovingObstacle>();
                var sbPlat = new System.Text.StringBuilder("[平台诊断] ");
                sbPlat.Append("TrapFloor=").Append(traps.Length);
                if (traps.Length > 0)
                {
                    sbPlat.Append(" 状态:");
                    var stateCount = new System.Collections.Generic.Dictionary<string, int>();
                    for (int i = 0; i < traps.Length; i++)
                    {
                        if (traps[i] == null) { continue; }
                        var s = traps[i].fallState.ToString();
                        stateCount.TryGetValue(s, out var cc);
                        stateCount[s] = cc + 1;
                    }
                    foreach (var kv in stateCount)
                    {
                        sbPlat.Append($" {kv.Key}×{kv.Value}");
                    }
                }
                sbPlat.Append(" | MovingObstacle=").Append(movers.Length);
                Plugin.Log.LogInfo(sbPlat.ToString());
            }

            // 列出场景里所有 MonoBehaviour 的类型和数量（进局之后才扫，之前扫到的是空场景）。
            // 目的是找出"会旋转的十字平台"到底是哪个组件。
            var gmNow = Singleton<GameManager>.Instance;
            bool inGame = gmNow != null &&
                          (gmNow.gameState == GameManager.GameState.Playing ||
                           gmNow.gameState == GameManager.GameState.Paused);
            if (inGame && !_typesDumpedOnce)
            {
                _typesDumpedOnce = true;
                var allMb = UnityEngine.Object.FindObjectsOfType<MonoBehaviour>();
                var count = new System.Collections.Generic.Dictionary<string, int>();
                for (int i = 0; i < allMb.Length; i++)
                {
                    var mb = allMb[i];
                    if (mb == null)
                    {
                        continue;
                    }
                    var tn = mb.GetType().Name;
                    count.TryGetValue(tn, out var c);
                    count[tn] = c + 1;
                }

                var sbOb = new System.Text.StringBuilder($"[机关类型] 场景共 {allMb.Length} 个脚本:");
                var keys = new System.Collections.Generic.List<string>(count.Keys);
                keys.Sort();
                for (int i = 0; i < keys.Count; i++)
                {
                    sbOb.Append(" ").Append(keys[i]).Append("×").Append(count[keys[i]]);
                }
                Diag.Log(sbOb.ToString());
            }

            Diag.Log(
                $"[布局指纹] {Session.Role} {Patches.LevelChunkPatch.Fingerprint} " +
                $"timeScale={Time.timeScale:F2} 局状态={(Singleton<GameManager>.Instance != null ? Singleton<GameManager>.Instance.gameState.ToString() : "?")} " +
                $"物理={(Physics2D.simulationMode.ToString())}");

            // 出生保护罩 / 受击碰撞体诊断。
            // 两件事一起看：保护罩（shield）是不是开着，受击碰撞体是不是启用。
            // 客机"看不到自己的保护罩"和"主机顶不动客机"很可能都出在这里。
            {
                var g2 = Singleton<GameManager>.Instance;
                if (g2 != null && g2.players != null)
                {
                    for (int i = 0; i < g2.players.Count; i++)
                    {
                        var pl = g2.players[i];
                        if (pl == null)
                        {
                            continue;
                        }
                        var shieldGo = pl.shield;
                        var cols = pl.GetComponentsInChildren<Collider2D>(true);
                        var sb2 = new System.Text.StringBuilder();
                        sb2.Append($"[受击诊断] {Session.Role} #{pl.playerID} " +
                                   $"IsShielded={pl.IsShielded} " +
                                   $"shield={(shieldGo != null ? (shieldGo.activeSelf ? "开" : "关") : "null")}" +
                                   $" shieldCollider={(pl.shieldCollider != null && pl.shieldCollider.enabled ? "开" : "关")}" +
                                   $" Invulnerable={pl.IsInvulnerable} layer={pl.gameObject.layer}");
                        sb2.Append(" 碰撞体=[");
                        for (int ci = 0; ci < cols.Length; ci++)
                        {
                            var c = cols[ci];
                            if (c == null)
                            {
                                continue;
                            }
                            sb2.Append($"{c.name}:{(c.enabled ? "开" : "关")}:{c.gameObject.layer} ");
                        }
                        sb2.Append("]");
                        Plugin.Log.LogInfo(sb2.ToString());
                    }
                }
            }

            // 视觉诊断：把角色身上所有渲染对象列出来。
            // 投掷姿势卡住这件事，输入层已经排除了（Throw/ThrowHeld 全是 false），
            // 只剩"某个对象一直挂在手上/一直是某个贴图"这一种可能，
            // 直接列清单比继续猜快。
            DumpVisual();

            {
                var g = Singleton<GameManager>.Instance;
                if (g != null && g.players != null)
                {
                    var sb = new System.Text.StringBuilder();
                    sb.Append($"[名单] {Session.Role} 共 {g.players.Count} 人 |");
                    for (int i = 0; i < g.players.Count; i++)
                    {
                        var pl = g.players[i];
                        if (pl == null) { sb.Append(" null"); continue; }
                        var pos = pl.transform.position;
                        sb.Append($" #{pl.playerID}{(pl.playerType == PlayerType.Bot ? "Bot" : "人")}" +
                                  $"({pos.x:F1},{pos.y:F1})");
                    }
                    Plugin.Log.LogInfo(sb.ToString());
                }
            }

            // ★ 2.25.31：**挥刀位（Ext bit3）的端到端核对。**
            //
            // 主机日志已经证明写进包的是 Ext=8，客机侧却一直读成 0 ——
            // 只可能是"包里的字节到底有没有 8"或"应用路径没跑"。
            // 这里直接把客机**最新一帧快照的原始 Ext** 打出来，不再经过采样/插值。
            if (Session.Role == NetRole.Client && Session.LatestSnapshot != null)
            {
                var raw = Session.LatestSnapshot;
                var sbRaw = new System.Text.StringBuilder("[快照诊断] 原始快照 ");
                for (int i = 0; i < raw.PlayerCount; i++)
                {
                    var ps = raw.Players[i];
                    sbRaw.Append($"| id={ps.Id} ext={ps.Ext} flags={ps.Flags} st={ps.ActorState} ");
                }
                sbRaw.Append($"| 本端我的槽={SlotMap.MySlotInHostView} 人数={SlotMap.PlayerCount}");
                sbRaw.Append($"| 见过挥刀位的次数={_sawAttackBit}");
                Plugin.Log.LogInfo(sbRaw.ToString());
            }

            // 比分诊断：一眼看清"这回合该谁加分、加没加"。
            //
            // 两种胜利条件走的是完全不同的路：
            //   Kills    → Player.Die 里 killer 是别的 Player 才 AddPlayerKill 加分（自杀不加）
            //   Survival → CheckPlayersLeftStanding 里给 lastPlayerStanding 加分
            // 所以"落水不加分"要先分清是哪一种。
            {
                var gmS = Singleton<GameManager>.Instance;
                var smS = Singleton<SettingsManager>.Instance;
                if (gmS != null && smS != null)
                {
                    var sbScore = new System.Text.StringBuilder("[比分诊断] ");
                    sbScore.Append(Session.Role).Append(" 胜利条件=").Append(smS.GetVictoryCondition);
                    sbScore.Append(" 局类型=").Append(smS.matchType);
                    sbScore.Append(" 站立人数=").Append(gmS.OpponentsLeftStandingNow());
                    sbScore.Append(" 最后站立=").Append(
                        gmS.lastPlayerStanding != null
                            ? ("#" + gmS.lastPlayerStanding.playerID)
                            : "无");
                    sbScore.Append(" 目标=").Append(smS.matchScoreGoal);
                    if (gmS.matchScores != null)
                    {
                        foreach (var kv in gmS.matchScores)
                        {
                            sbScore.Append($" | P{kv.Key + 1}分={kv.Value.Points} 自杀={kv.Value.Suicides} 总={kv.Value.Total}");
                        }
                    }
                    Plugin.Log.LogInfo(sbScore.ToString());
                }
            }

            // 塌陷地板诊断：关卡里那些"踩久了会掉下去"的石头。
            //
            // 原生 Level.cs:151 收集塌陷列表的条件是
            //     isFallingApart && allFallingFloors.Length != 0
            //     && matchType != GoldenDisc && !PlayersHaveLives
            // 也就是说"有命数"模式下这张表根本不会建，石头永远不会掉 —— 这是游戏设计，
            // 不是联机 bug。这行日志用来一眼区分"设置导致"和"真被 mod 拦了"。
            {
                var lv = Singleton<LevelManager>.Instance != null
                    ? Singleton<LevelManager>.Instance.level : null;
                var sm = Singleton<SettingsManager>.Instance;
                if (lv != null && sm != null)
                {
                    int allFalling = UnityEngine.Object.FindObjectsOfType<FallingFloor>().Length;
                    int nonIdle = 0;
                    var sbFloor = new System.Text.StringBuilder("[地板诊断] ");
                    sbFloor.Append(Session.Role).Append(" 场景 FallingFloor=").Append(allFalling);
                    sbFloor.Append(" 塌陷列表=").Append(lv.fallingFloorPlaylist != null ? lv.fallingFloorPlaylist.Count : -1);
                    sbFloor.Append(" isFallingApart=").Append(lv.isFallingApart);
                    sbFloor.Append(" 有命数=").Append(sm.PlayersHaveLives);
                    sbFloor.Append(" 局类型=").Append(sm.matchType);
                    if (gm != null)
                    {
                        sbFloor.Append(" 站立对手=").Append(gm.OpponentsLeftStandingNow());
                    }
                    if (lv.fallingFloorPlaylist != null)
                    {
                        for (int i = 0; i < lv.fallingFloorPlaylist.Count; i++)
                        {
                            var ff = lv.fallingFloorPlaylist[i];
                            if (ff != null && ff.fallState != FallingFloor.FallState.Idle)
                            {
                                nonIdle++;
                                if (nonIdle <= 3)
                                {
                                    sbFloor.Append($" | [{i}]{ff.fallState}");
                                }
                            }
                        }
                    }
                    sbFloor.Append(" 非Idle=").Append(nonIdle);
                    Plugin.Log.LogInfo(sbFloor.ToString());
                }
            }

            // 代理的闸门状态：只要有关着的就报一次（DiagTick 是 3 秒一次，不会刷屏）。
            // 这是 4.1 的主证据 —— 卡死时它一定关着某一个。
            if (Session.Role == NetRole.Host)
            {
                foreach (var kv in _remoteSources)
                {
                    var pp = kv.Value != null ? kv.Value.Target : null;
                    if (pp == null)
                    {
                        continue;
                    }
                    if (!pp.canWalk || pp.isSpawningIn || pp.isLunging ||
                        pp.IsStunned || pp.IsFrozen || pp.isShowingOff)
                    {
                        Plugin.Log.LogInfo(
                            $"[代理门控] 代理 #{kv.Key} 有闸门关着：" +
                            DumpGates(pp, pp.GetComponent<PlayerInput>()));
                    }
                }
            }

            if (Session.Role == NetRole.Host)
            {
                float avg = _errCount > 0 ? _errSum / _errCount : 0f;
                Plugin.Log.LogInfo($"[主机代理] 位置误差均值 {avg:F2}，本 2 秒纠正 {_correctCount} 次（主机侧无回放缓冲）");
                _errSum = 0f;
                _errCount = 0;
                _correctCount = 0;
                return;
            }

            if (Session.Role != NetRole.Client)
            {
                return;
            }

            // 客机：比对"该显示在哪"和"实际在哪"，差值大说明回放缓冲没吃上
            float renderTime = Time.realtimeSinceStartup - InterpDelay;
            foreach (var kv in _remoteSources)
            {
                var target = kv.Value != null ? kv.Value.Target : null;
                if (target == null)
                {
                    continue;
                }
                if (!SampleRemote(SlotMap.Unmirror(kv.Key), renderTime, out var want, out _))
                {
                    Plugin.Log.LogInfo($"[远端回放] 缓冲空（{_snaps.Count} 帧），槽 {kv.Key} 位置未更新");
                    continue;
                }
                var actual = target.transform.position;
                float delta = Vector2.Distance(new Vector2(want.x, want.y), new Vector2(actual.x, actual.y));
                var interp = target.GetComponent<InterpolatedTransform>();
                Plugin.Log.LogInfo(
                    $"[远端回放] {target.name} active={target.gameObject.activeInHierarchy} " +
                    $"插值器={(interp != null && interp.enabled ? "开（会被覆盖！）" : "关")} " +
                    $"缓冲 {_snaps.Count} 帧 目标({want.x:F1},{want.y:F1}) 实际({actual.x:F1},{actual.y:F1}) 差 {delta:F2}");
            }
        }
    }
}
