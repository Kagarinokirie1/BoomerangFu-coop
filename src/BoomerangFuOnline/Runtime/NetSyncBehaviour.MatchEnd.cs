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
        /// 客机：主机赢了整场，照着走一遍 EndMatch（2.4.92）。
        ///
        /// 客机本地不判击杀，matchWinners 是空的，EndMatch 里那个"赢家"分支会退化成平局路径。
        /// 所以先把赢家槽（主机视角 → Mirror 成本地槽）写进 matchWinners，再调原方法。
        /// </summary>
        public void HandleMatchEnd(int winnerSlot)
        {
            if (Session == null || Session.Role != NetRole.Client || !Session.WorldReady || QuitPending || _matchEnded)
            {
                return;
            }
            var gm = Singleton<GameManager>.Instance;
            if (gm == null)
            {
                return;
            }
            _matchEnded = true;
            _matchEndedAt = Time.realtimeSinceStartup;
            try
            {
                // 2.4.94：客机这会儿还停在"回合结算"页上，直接重放 EndMatch 会被它盖住
                // （日志显示 EndMatch 执行成功了，但玩家看不到获胜界面）。先把结算页关掉。
                try
                {
                    var uiNow = Singleton<UIManager>.Instance;
                    if (uiNow != null && uiNow.GetCurrentMenu() is UIMenuRoundEnd)
                    {
                        uiNow.PopMenu();
                        Plugin.Log.LogInfo("[整场结束] 客机先关掉结算界面，再走获胜流程");
                    }
                }
                catch { }

                // 红蓝队固定使用 1、2 作为计分行号，只有个人赛按本地槽位换算。
                int winner = Singleton<SettingsManager>.Instance.teamMatch ? winnerSlot : SlotMap.Mirror(winnerSlot);
                if (Singleton<SettingsManager>.Instance.matchType == SettingsManager.MatchType.HideAndSeek)
                    RestoreHideWinners(gm);
                else if (gm.matchWinners != null)
                {
                    gm.matchWinners.Clear();
                    gm.matchWinners.Add(winner);
                }

                bool pushed = false;
                try
                {
                    var uiNow2 = Singleton<UIManager>.Instance;
                    var endMenu = uiNow2 != null ? uiNow2.GetMenu(UIMenuBase.MenuType.MatchEnd) : null;
                    if (endMenu != null)
                    {
                        uiNow2.PushMenu(endMenu);
                        _matchEndForcedAt = Time.realtimeSinceStartup;
                        pushed = true;
                        Plugin.Log.LogInfo($"[整场结束] 客机直接推获胜页（获胜行 {winner}），不再重放 EndMatch");
                    }
                }
                catch (System.Exception exP)
                {
                    Plugin.Log.LogWarning("[整场结束] 直接推获胜页失败：" + exP.Message);
                }

                if (!pushed)
                {
                    // 兜底：拿不到菜单对象时才退回重放 EndMatch
                    var mi = typeof(GameManager).GetMethod(
                        "EndMatch",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                    var routine = mi != null ? mi.Invoke(gm, null) as System.Collections.IEnumerator : null;
                    if (routine != null)
                    {
                        gm.StartCoroutine(routine);
                        Plugin.Log.LogInfo($"[整场结束] 客机重放 EndMatch（获胜行 {winner}）");
                    }
                    else
                    {
                        Plugin.Log.LogWarning("[整场结束] 客机找不到 EndMatch");
                    }
                }
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[整场结束] 客机执行失败：" + ex.Message);
            }
        }

        /// <summary>客机：主机那颗镖炸了，在同一个位置补一团爆炸特效（纯表现，不判定）。</summary>
        private void ApplyDiscBoom()
        {
            if (Session.Role != NetRole.Client)
            {
                return;
            }
            int budget = 2;
            while (budget-- > 0 && Session.BoomEvents.Count > 0)
            {
                var ev = Session.BoomEvents[0];
                Session.BoomEvents.RemoveAt(0);

                if (Mathf.Abs(ev.X - _lastBoomX) < 0.15f
                    && Mathf.Abs(ev.Y - _lastBoomY) < 0.15f
                    && ev.Kind == _lastBoomKind
                    && Time.realtimeSinceStartup - _lastBoomAt < 0.25f)
                {
                    continue;
                }
                _lastBoomX = ev.X;
                _lastBoomY = ev.Y;
                _lastBoomKind = ev.Kind;
                _lastBoomAt = Time.realtimeSinceStartup;

                Session.BoomX = ev.X;
                Session.BoomY = ev.Y;
                Session.BoomKind = ev.Kind;
                Session.BoomIsMini = ev.IsMini;
                PlayOneBoom();

            }
        }

        /// <summary>播放一次爆炸表现（坐标/类型已写进 Session.BoomX/Y/Kind）。</summary>
        private void PlayOneBoom()
        {
            try
            {
                var pfx = PFXType.Explosion;
                if (Session.BoomKind == 1)
                {
                    pfx = PFXType.ExplosionFire;
                }
                else if (Session.BoomKind == 2)
                {
                    pfx = PFXType.ExplosionFreeze;
                }
                var spawned = Singleton<ParticleManager>.Instance.PlayPFX(
                    pfx, new Vector3(Session.BoomX, Session.BoomY, -0.3f));
                if (spawned != null && Session.BoomIsMini)
                {
                    spawned.transform.localScale = Vector3.one * 0.5f;
                }
                Plugin.Log.LogInfo(
                    $"[爆炸同步] 在 ({Session.BoomX:F1},{Session.BoomY:F1}) 补播 {pfx} 迷你={Session.BoomIsMini} " +
                    $"实际生成={(spawned != null ? spawned.name : "空（粒子池里没有这个类型）")}");

                // 2.4.87：主机那圈明显的橙色环不是粒子，是 Explosion 对象（GameManager.explosionPrefab）
                // 自带的环。客机只播了 ParticleManager 的 ExplosionPFX（火星），所以缺环。
                // 这里直接 Spawn 一个真正的爆炸对象，并且把它的碰撞体全关掉 —— 只借它的表现，
                // 不参与任何判定（客机的死亡判定仍在主机）。
                try
                {
                    var gmB = Singleton<GameManager>.Instance;
                    Explosion boomPrefab = null;
                    if (gmB != null)
                    {
                        if (Session.BoomKind == 1)
                        {
                            boomPrefab = gmB.explosionFirePrefab;
                        }
                        else if (Session.BoomKind == 2)
                        {
                            boomPrefab = gmB.explosionFreezePrefab;
                        }
                        else
                        {
                            boomPrefab = gmB.explosionPrefab;
                        }
                    }
                    if (boomPrefab != null)
                    {
                        var boomObj = boomPrefab.Spawn(
                            null, new Vector3(Session.BoomX, Session.BoomY, -0.3f), Quaternion.identity);
                        if (boomObj != null)
                        {
                            try
                            {
                                boomObj.Init(Session.BoomIsMini, false);
                            }
                            catch (System.Exception exI)
                            {
                                Plugin.Log.LogWarning("[爆炸同步] 爆炸对象 Init 失败：" + exI.Message);
                            }
                            var cols = boomObj.GetComponentsInChildren<Collider2D>(true);
                            for (int c = 0; c < cols.Length; c++)
                            {
                                if (cols[c] != null)
                                {
                                    cols[c].enabled = false;
                                }
                            }
                            Plugin.Log.LogInfo($"[爆炸同步] 已生成真正的爆炸对象（{boomPrefab.name}），碰撞体已关");
                        }
                        else
                        {
                            Plugin.Log.LogWarning("[爆炸同步] 爆炸对象 Spawn 返回空");
                        }
                    }
                    else
                    {
                        Plugin.Log.LogWarning("[爆炸同步] 拿不到爆炸 prefab");
                    }
                }
                catch (System.Exception exB)
                {
                    Plugin.Log.LogWarning("[爆炸同步] 生成爆炸对象失败：" + exB.Message);
                }

                if (Session.BoomKind == 1)
                {
                    try
                    {
                        var cm = Singleton<CellManager>.Instance;
                        if (cm != null)
                        {
                            bool isFire = true;
                            var cellType = CellManager.CellType.Fire;
                            float dur = 1.25f;
                            var center = new Vector3(Session.BoomX, Session.BoomY, 0f);
                            for (int i = 0; i < 20; i++)
                            {
                                float ang = i * Mathf.PI * 2f / 20f;
                                var pos = center + new Vector3(Mathf.Cos(ang) * 2.2f, Mathf.Sin(ang) * 2.2f, 0f);
                                cm.RegisterCell(cellType, pos, dur, null);
                            }
                            Plugin.Log.LogInfo(
                                $"[爆炸同步] 在 ({Session.BoomX:F1},{Session.BoomY:F1}) 铺了一圈" +
                                (isFire ? "火" : "冰") + "格子（20 格）");
                        }
                    }
                    catch (System.Exception exF)
                    {
                        Plugin.Log.LogWarning("[爆炸同步] 铺地面格子失败：" + exF.Message);
                    }
                }
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[爆炸同步] 播放失败：" + ex.Message);
            }
        }

        private int _lastShrinkSeq;
        /// <summary>客机正在按主机下发的点执行缩圈（防止自己的 Prefix 又把它拦掉）。</summary>
        internal static bool ApplyingHostShrink;

        /// <summary>正在执行"收到主机死亡通知 → 放倒"这一路（用于区分本地燃烧致死）。</summary>
        internal static bool ApplyingRemoteDeath;

        private static int _recycledDiag;
        private static int _cellFireDiag;
        private static float _lastBoomX = float.NaN;
        private static float _lastBoomY = float.NaN;
        private static int _lastBoomKind = -1;
        private static float _lastBoomAt;

        /// <summary>
        /// 客机：按主机下发的坐标铺一格火（2.9.17）。
        /// owner 传 null —— 客机不做击杀归属判定，火是谁放的由主机那边算。
        /// </summary>
        internal static void OnCellFire(float x, float y, float duration)
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || plugin.Session.Role != NetRole.Client)
            {
                return;
            }
            var cm = Singleton<CellManager>.Instance;
            if (cm == null)
            {
                return;
            }
            if (Time.realtimeSinceStartup < Patches.ClientTeleportPatch.FireBlockUntil)
            {
                var d = Vector2.Distance(new Vector2(x, y), Patches.ClientTeleportPatch.FireBlockCenter);
                if (d < 10f)
                {
                    if (_cellFireDiag++ < 20)
                    {
                        Plugin.Log.LogInfo($"[火格同步] 瞬移灭火窗口内，丢弃落点附近 {d:F1} 格的火格 ({x:F2},{y:F2})");
                    }
                    return;
                }
            }
            try
            {
                cm.RegisterCell(CellManager.CellType.Fire, new Vector2(x, y),
                                duration > 0f ? duration : 1.25f, null);
                if (_cellFireDiag++ < 20)
                {
                    Plugin.Log.LogInfo($"[火格同步] 客机按主机下发铺火 ({x:F2},{y:F2}) 持续={duration:F2}s");
                }
            }
            catch { }
        }
    }
}
