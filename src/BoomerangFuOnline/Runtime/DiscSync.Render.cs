using System.Collections.Generic;
using System.Text;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    internal static partial class DiscSync
    {
        private static void RenderPeerDiscs(OnlineSession session)
        {
            if (session.PeerDiscSeq == _lastSeq)
            {
                return;
            }
            _lastSeq = session.PeerDiscSeq;

            var alive = new HashSet<int>();
            var ordinal = new int[16];

            for (int i = 0; i < session.PeerDiscCount; i++)
            {
                var st = session.PeerDiscs[i];
                if ((st.Visible & 1) == 0)
                {
                    continue;
                }
                bool peerIsMini = (st.Flags & 1) != 0;
                if (session.Role == NetRole.Host)
                {
                    // ★ 2.25.21：主机侧 **OwnerId 已经是主机视角，不能再 Mirror**。
                    // 以前这里多翻一次（1-x），三开时槽 2 翻成 -1，于是
                    // 「主机的槽2 代理那颗镖本机已经在模拟」这件事判不出来 → 多画一层影子。
                    if (session.IsLocal(st.OwnerId))
                    {
                        continue;   // 主机自己那颗，本机一定在模拟
                    }
                    if (LocalSimHasDiscs(st.OwnerId))
                    {
                        continue;
                    }
                }
                else
                {
                    // ★ v8.2（2.11.1）：客机**不再跳过自己的主镖**。
                    //
                    // 2.9.45~2.11.0 这里一直在跳过，因为那时候客机本地还留着自己那颗真镖（本地渲染）。
                    // 2.11.0 起客机扔出当帧就把本地镖收掉了（ClientNoLocalDiscSpawnPatch），
                    // 本地已经没有任何东西可画 —— 再跳过就等于"客机自己的主镖谁也看不见"。
                    // 现在客机的每一颗（主镖、迷你镖）全部来自主机下发的影子。
                }

                int ownerIdx = st.OwnerId & 15;
                // ★ v8：优先用主机分配的稳定编号；没有编号才退回老的"按下标配对"（负数区，和编号不冲突）
                int key = st.NetId != 0
                    ? (int)st.NetId
                    : -(ownerIdx * 16 + Mathf.Min(ordinal[ownerIdx]++, 15) + 1);
                alive.Add(key);

                // ★ 2.25.79：这号刚回收过 → 主机那一两帧的陈旧 DiscState 不许把幽灵再造出来
                float tombAt;
                if (_recycledTomb.TryGetValue(key, out tombAt)
                    && Time.realtimeSinceStartup - tombAt < TombSeconds)
                {
                    _tombBlocked++;
                    if (Time.realtimeSinceStartup - _tombLogAt > 1f)
                    {
                        _tombLogAt = Time.realtimeSinceStartup;
                        Diag.Log(string.Format(
                            "[镖墓碑] 拦住已回收的 NetId={0}（主人槽={1}）累计 {2} 次",
                            key, st.OwnerId, _tombBlocked));
                    }
                    continue;
                }

                if (session.Role == NetRole.Host && _hostShadowDiag++ < 20)
                {
                    Plugin.Log.LogWarning(
                        $"[镖同步] 主机侧要画影子镖 owner={st.OwnerId} 位置=({st.X:F2},{st.Y:F2}) " +
                        $"本地模拟={LocalSimHasDiscs(SlotMap.Mirror(st.OwnerId))} 序号={_shadowDiagSeq++}");
                }

                if (!_shadows.TryGetValue(key, out var sh) || sh == null || sh.Go == null)
                {
                    sh = CreateShadow(st.OwnerId);
                    if (sh == null)
                    {
                        continue;
                    }
                    _shadows[key] = sh;
                }

                if (!sh.Swept)
                {
                    sh.Swept = true;
                    StripLogic(sh.Go);
                    // 拆完逻辑再找粒子（StripLogic 会删组件，但粒子是子物体，留着）
                    sh.DrillingPfx = FindPfx(sh.Go, "drill");
                    // ★ 2.17.6：影子镖的层级里根本没有钻地粒子，从 prefab 的 Disc.drillingPFX 克隆一份。
                    //
                    // 诊断（2.17.5）：`[钻地诊断] Flags=8 粒子=空`，把影子里的粒子全列出来只有 `DiscTrail(Clone)`
                    // —— 也就是 prefab 那份 drillingPFX 并不在 Disc 的层级里（它是 prefab 上的字段引用），
                    // 克隆整个 GameObject 拿不到它。而原版钻地就只有这一个粒子（Disc.cs:113/815-825），
                    // 所以客机那边「镖钻进障碍只剩一个小点、没有钻头箭头」。
                    if (sh.DrillingPfx == null)
                    {
                        string why = "";
                        sh.DrillingPfx = ClonePrefabPfx(sh.Go, "drill", out why);
                        if (sh.DrillingPfx == null && _drillCloneDiag++ < 5)
                        {
                            Plugin.Log.LogWarning("[镖同步] 钻地粒子克隆失败：" + why);
                        }
                    }
                    sh.BoundaryPfx = FindPfx(sh.Go, "boundary");
                    // 召回光圈：prefab 里默认关着（Disc.cs:197），GetComponentsInChildren(true) 能拿到
                    sh.RetrievePfx = FindPfx(sh.Go, "retrieve");
                    if (sh.RetrievePfx == null)
                    {
                        // 诊断（2.4.74）：prefab 里召回粒子的名字可能不叫 retrieve
                        try
                        {
                            var pss = sh.Go.GetComponentsInChildren<ParticleSystem>(true);
                            var names = new System.Text.StringBuilder();
                            for (int k = 0; k < pss.Length && k < 24; k++)
                            {
                                if (pss[k] != null)
                                {
                                    names.Append(pss[k].name).Append('|');
                                }
                            }
                            Plugin.Log.LogWarning($"[镖光圈] 影子镖里没有 retrieve 粒子，实际有: {names}");
                        }
                        catch { }
                    }
                    else
                    {
                        Plugin.Log.LogInfo($"[镖光圈] 影子镖找到召回粒子：{sh.RetrievePfx.name}（默认关着={!sh.RetrievePfx.gameObject.activeSelf}）");
                        if (_retrievePfxTemplate == null)
                        {
                            // 2.4.82：必须克隆一份常驻样板。
                            // 以前直接存影子镖的子物体引用 —— 那颗镖一销毁（正常投掷就这样），
                            // 样板跟着变成"假 null"，后面缺粒子的镖全都捞不到样板，
                            // 只能退回 DiscSpawn 循环补光（那个才是一闪一闪、还落后的）。
                            try
                            {
                                var tpl = Object.Instantiate(sh.RetrievePfx.gameObject);
                                tpl.name = "RetrievePFX_BfoTemplate";
                                tpl.transform.position = new Vector3(9999f, 9999f, 0f);
                                Object.DontDestroyOnLoad(tpl);
                                tpl.SetActive(false);
                                _retrievePfxTemplate = tpl;
                                Plugin.Log.LogInfo("[镖光圈] 已建常驻召回粒子样板（跨局可用）");
                            }
                            catch { }
                        }
                    }
                }

                sh.LastSeenAt = Time.realtimeSinceStartup;
                sh.Powerup = st.Powerup;
                sh.Flags = st.Flags;

                // 钻头 / 受控飞行：按主机下发的位开关影子镖上的粒子
                bool wantDrill = (st.Flags & 8) != 0;
                if (sh.DrillingPfx == null)
                {
                    string why = "";
                    sh.DrillingPfx = ClonePrefabPfx(sh.Go, "drill", out why);
                    if (sh.DrillingPfx == null && _drillCloneDiag++ < 5)
                    {
                        Plugin.Log.LogWarning("[镖同步] 钻地粒子克隆失败：" + why);
                    }
                }
                if (sh.DrillingPfx != null && sh.DrillingOn != wantDrill)
                {
                    sh.DrillingOn = wantDrill;
                    if (wantDrill)
                    {
                        // ★ 2.17.7：克隆出来的粒子默认是 inactive（避免它一挂上就自己播），
                        // 而 **inactive 的 ParticleSystem 调 Play() 是无效的** —— 2.17.6 就死在这一步。
                        // 播放前必须先激活。
                        try { sh.DrillingPfx.gameObject.SetActive(true); } catch { }
                        sh.DrillingPfx.Play();
                    }
                    else
                    {
                        sh.DrillingPfx.Stop();
                        try { sh.DrillingPfx.gameObject.SetActive(false); } catch { }
                    }
                }
                if (wantDrill && sh.DrillingPfx != null)
                {
                    try
                    {
                        var dir = sh.ToPos - sh.FromPos;
                        if (dir.sqrMagnitude > 0.0001f)
                        {
                            float angD = Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg - 90f;
                            sh.DrillingPfx.transform.rotation = Quaternion.Euler(0f, 0f, angD);
                        }
                        if (sh.Applied.a > 0.05f)
                        {
                            var mainDrill = sh.DrillingPfx.main;
                            mainDrill.startColor = sh.Applied;
                        }
                    }
                    catch { }
                }
                // 召回光圈（2.4.73）：主机按住召回时，影子镖也亮起那圈光
                bool wantRetrieve = (st.Flags & 128) != 0;
                if (wantRetrieve && sh.RetrievePfx == null)
                {
                    sh.RetrievePfx = FindPfx(sh.Go, "retrieve");
                }
                if (sh.RetrievePfx == null && wantRetrieve && _retrievePfxTemplate != null)
                {
                    // 从样板克隆一份，挂到这颗镖下面 —— 之后就是原版那种持续呼吸的光圈
                    try
                    {
                        var go = Object.Instantiate(_retrievePfxTemplate, sh.Go.transform);
                        go.name = "RetrievePFX_BfoClone";
                        go.transform.localPosition = Vector3.zero;
                        var ps = go.GetComponent<ParticleSystem>();
                        if (ps != null)
                        {
                            sh.RetrievePfx = ps;
                            go.SetActive(false);
                            Plugin.Log.LogInfo($"[镖光圈] 给影子镖补上召回粒子（克隆样板，主机槽={sh.OwnerId}）");
                        }
                        else
                        {
                            Object.Destroy(go);
                        }
                    }
                    catch { }
                }

                if (sh.RetrievePfx == null && wantRetrieve)
                {
                    if (!sh.RetrieveOn)
                    {
                        sh.RetrieveOn = true;
                        Plugin.Log.LogWarning($"[镖光圈] 收到召回位，但影子镖和样板都没有 retrieve 粒子（主机槽={sh.OwnerId}），改用 DiscSpawn 循环补光");
                    }
                    // 2.4.79：这颗影子镖的层级里确实没有召回粒子。
                    // 用 DiscSpawn 在镖的位置周期性补播，做出"跟着镖的光圈"效果。
                    if (Time.realtimeSinceStartup >= sh.RetrieveFallbackAt)
                    {
                        sh.RetrieveFallbackAt = Time.realtimeSinceStartup + 0.3f;
                        try
                        {
                            var pmF = Singleton<ParticleManager>.Instance;
                            if (pmF != null && sh.Go != null)
                            {
                                var tintF = sh.Applied.a > 0.05f ? sh.Applied : Color.white;
                                pmF.PlayPFX(PFXType.DiscSpawn, sh.Go.transform.position, tintF, null);
                            }
                        }
                        catch { }
                    }
                }
                if (sh.RetrievePfx != null && sh.RetrieveOn != wantRetrieve)
                {
                    sh.RetrieveOn = wantRetrieve;
                    Plugin.Log.LogInfo($"[镖光圈] 召回光圈={wantRetrieve} 主机槽={sh.OwnerId}");
                    try
                    {
                        // 克隆出来的粒子默认不是镖色，这里按镖的颜色刷一次
                        var rMain = sh.RetrievePfx.main;
                        rMain.startColor = sh.Applied.a > 0.05f ? sh.Applied : Color.white;
                        rMain.simulationSpace = ParticleSystemSimulationSpace.Local;
                    }
                    catch { }
                    try
                    {
                        sh.RetrievePfx.gameObject.SetActive(wantRetrieve);
                        if (wantRetrieve)
                        {
                            sh.RetrievePfx.Play();
                        }
                        else
                        {
                            sh.RetrievePfx.Stop();
                        }
                    }
                    catch { }
                }
                bool wantBoundary = (st.Flags & 16) != 0;
                if (sh.BoundaryPfx != null && sh.BoundaryOn != wantBoundary)
                {
                    sh.BoundaryOn = wantBoundary;
                    sh.BoundaryPfx.gameObject.SetActive(wantBoundary);
                }

                // 只更新插值目标的"这一段"，真正的 transform 在 SmoothShadows 里按时间求值
                var newPos = new Vector3(st.X, st.Y, ShadowZ);
                if (!sh.HaveSegment)
                {
                    // 刚造出来的影子：直接落在第一个采样点上，别从原点飞过来
                    sh.FromPos = newPos;
                    sh.FromRot = st.RotZ;
                    sh.FromTime = Time.realtimeSinceStartup;
                    sh.ToPos = newPos;
                    sh.ToRot = st.RotZ;
                    sh.ToTime = sh.FromTime;
                    sh.HaveSegment = true;
                    sh.Go.transform.position = newPos;
                    sh.Go.transform.rotation = Quaternion.Euler(0f, 0f, st.RotZ);
                }
                else
                {
                    sh.FromPos = sh.ToPos;
                    sh.FromRot = sh.ToRot;
                    sh.FromTime = sh.ToTime;
                    sh.ToPos = newPos;
                    sh.ToRot = st.RotZ;
                    sh.ToTime = Time.realtimeSinceStartup;
                }
                if (!sh.Go.activeSelf)
                {
                    sh.Go.SetActive(true);
                }

                bool golden = (st.Flags & 2) != 0;
                // 只在状态变化时切换。原版子粒子自行循环，每包重播会让光圈停在起点。
                bool spawn = golden && (st.Flags & OnlineSession.DiscState.GoldenSpawn) != 0;
                if (sh.GoldenSpawnPfx && sh.GoldenSpawnPfx.activeSelf != spawn)
                    sh.GoldenSpawnPfx.SetActive(spawn);
                if (sh.GoldenPfx != null && sh.GoldenPfx.activeSelf != golden)
                {
                    sh.GoldenPfx.SetActive(golden);
                    if (golden)
                    {
                        // 教训 6：inactive 的 ParticleSystem 调 Play() 无效，
                        // 必须先 SetActive 再 Play（SetActive 已经触发 OnEnable，这里补一手保险）
                        try
                        {
                            var psy = sh.GoldenPfx.GetComponentInChildren<ParticleSystem>(true);
                            if (psy != null)
                            {
                                psy.Play(true);
                            }
                        }
                        catch { }
                    }
                }

                if (sh.Main != null && !SameColor(sh.Applied, st.Color))
                {
                    ApplyColor(sh.Main, st.Color, (st.Flags & 1) != 0, (st.Flags & 2) != 0);
                    sh.Applied = st.Color;
                    ApplyTrailColor(sh, st.Color);
                }

                // 让动画状态机继续转：真镖的 SpinSpeed 是 Disc.Update 每帧写的，
                // 影子镖没有 Disc，就由我们自己写。
                // 旋转速度要跟随"镖还在不在转"。
                // 之前无条件写 3f，镖落地静止后客机这边还在原地转圈。
                if (sh.Animator != null)
                {
                    try
                    {
                        bool still = (st.Flags & 4) != 0;
                        float spin = still ? 0f : 3f;
                        if (Mathf.Abs(sh.Animator.GetFloat("SpinSpeed") - spin) > 0.05f)
                        {
                            sh.Animator.SetFloat("SpinSpeed", spin);
                        }
                    }
                    catch
                    {
                        // 这个 prefab 的 Animator 没有 SpinSpeed 参数就随它去
                    }
                }
            }

            // （2.19.0 清理：v8 的 [镖诊断] 已删除 —— 分裂镖对不上/多一颗的问题已在 2.10.1 收口）

            for (int id = 0; id < session.LocalCount; id++) AlignOwnDiscs(session, id);

            if (_shadows.Count > 0)
            {
                var dead = new List<int>();
                foreach (var kv in _shadows)
                {
                    if (alive.Contains(kv.Key))
                    {
                        continue;
                    }
                    // 只有收到更新的全量帧才会走到这里，缺席的镖不能和已恢复的手持模型同时显示。
                    dead.Add(kv.Key);
                }
                for (int i = 0; i < dead.Count; i++)
                {
                    var sh = _shadows[dead[i]];
                    if (sh != null)
                    {
                        // 镖"没了"这件事本身在客机这边没有任何表现。
                        // 主机那边镖收回手里/落地回收时都会闪一下 DiscSpawn 的光圈
                        // （Disc.cs:607 落地、1366 回收），客机只看到镖凭空消失。
                        // 这里在销毁前原地补一个，位置就是镖最后的落点/回手点。
                        try
                        {
                            var pm = Singleton<ParticleManager>.Instance;
                            var fxPos = PopFxPosition(sh);
                            if (pm != null && sh.Go != null)
                            {
                                var tint = sh.Applied.a > 0.05f ? sh.Applied : Color.white;
                                pm.PlayPFX(PFXType.DiscSpawn, fxPos, tint, null);
                                Plugin.Log.LogInfo(
                                    $"[镖光圈] 影子镖消失，补 DiscSpawn 于 ({fxPos.x:F2},{fxPos.y:F2}) " +
                                    $"主机槽={sh.OwnerId}");
                            }
                        }
                        catch { }
                        // 2.4.73：这里也可能不出现 —— 如果主机只是把镖标成"不可见"而没移出列表，
                        // 影子镖会一直留着。真出现"召回没光圈"时先看这行有没有打出来。
                        ReleaseTrail(sh);
                        if (sh.Go != null)
                        {
                            Object.Destroy(sh.Go);
                        }
                    }
                    _shadows.Remove(dead[i]);
                }
            }
        }
    }
}
