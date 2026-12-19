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
        /// 整场结束后兜底：2 秒内没进获胜页就自己推一次（2.4.97）。
        ///
        /// 客机重放 EndMatch 的逻辑会走一堆转场/擦除，实测它跑完了但菜单没推出来
        /// （[流程] 里根本看不到 PushMenu → MatchEnd）。这里直接兜一层，保证界面一定出现。
        /// </summary>
        private void EnsureMatchEndMenu()
        {
            if (!_matchEnded || Session == null || Session.Role != NetRole.Client || !Session.WorldReady)
            {
                return;
            }
            var ui = Singleton<UIManager>.Instance;
            if (ui == null)
            {
                return;
            }
            var cur = ui.GetCurrentMenu();
            if (cur != null && (cur.MenuID == UIMenuBase.MenuType.MatchEnd
                                || cur.MenuID == UIMenuBase.MenuType.Unlocked))
            {
                return;
            }
            if (_matchEndForcedAt > 0f && Time.realtimeSinceStartup - _matchEndForcedAt < 2f)
            {
                return;
            }
            if (_matchEndedAt <= 0f)
            {
                return;
            }
            if (Time.realtimeSinceStartup - _matchEndedAt < 2f)
            {
                return;
            }
            var menu = ui.GetMenu(UIMenuBase.MenuType.MatchEnd);
            if (menu == null)
            {
                return;
            }
            if (ui.IsMenu(menu))
            {
                return;   // 已经在菜单栈里了（2.24.3：别再重复推）
            }
            try
            {
                _matchEndForcedAt = Time.realtimeSinceStartup;
                ui.PushMenu(menu);
                Plugin.Log.LogInfo("[整场结束] 兜底：客机自己把获胜页推上来");
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[整场结束] 兜底推获胜页失败：" + ex.Message);
            }
        }

        /// <summary>
        /// 客机在"角色已解锁"页上点不了继续（2.5.1）。
        ///
        /// 客机的回合结算"继续"被 HostOnlyRoundEndContinuePatch 关掉了，
        /// 那条路顺带把 UI 导航也按住；整场结束后的解锁页就点不动。
        /// 这里在客机进解锁页时把导航和输入焦点还回去。
        /// </summary>
        private static float _unlockedNavAt;

        private void EnsureUnlockedMenuUsable()
        {
            if (Session == null || Session.Role != NetRole.Client)
            {
                return;
            }
            var ui = Singleton<UIManager>.Instance;
            if (ui == null)
            {
                return;
            }
            var cur = ui.GetCurrentMenu();
            // 其他加载入口也可能先认领关卡。只处理已进新场、确属上场的胜利页或解锁层。
            if (cur && (cur.MenuID == UIMenuBase.MenuType.Unlocked || cur.MenuID == UIMenuBase.MenuType.MatchEnd) &&
                !_matchEnded && Session.WorldReady && Patches.MatchAwardPatch.PreviousRound(Session) &&
                Singleton<GameManager>.Instance?.gameState == GameManager.GameState.Playing)
            {
                bool overlay = Plugin.CloseMatchAwards(ui);
                if (ui.GetCurrentMenu() is UIMenuMatchEnd) ui.PopMenu();
                if (ui.eventSystem) ui.eventSystem.sendNavigationEvents = true;
                Plugin.Log.LogInfo($"[整场重开] 已出生清理旧页 回合={Session.LoadedRound} 关闭解锁={overlay}");
                return;
            }
            if (cur == null || cur.MenuID != UIMenuBase.MenuType.Unlocked)
            {
                return;
            }
            if (Time.realtimeSinceStartup - _unlockedNavAt < 0.5f)
            {
                return;
            }
            _unlockedNavAt = Time.realtimeSinceStartup;
            try
            {
                if (ui.eventSystem != null && !ui.eventSystem.sendNavigationEvents)
                {
                    ui.eventSystem.sendNavigationEvents = true;
                    Plugin.Log.LogInfo("[解锁页] 已恢复 UI 导航（客机可以点继续了）");
                }
                ui.AssignAllPlayersToEventSystem();
            }
            catch { }
        }





        private int _lastSentMatchMode = -1;

        private void HostSendMatchMode()
        {
            if (Session == null || Session.Role != NetRole.Host || !Session.Connected)
            {
                return;
            }
            var sm = Singleton<SettingsManager>.Instance;
            if (sm == null)
            {
                return;
            }
            int mode;
            if (sm.matchType == SettingsManager.MatchType.HideAndSeek) mode = 2;
            else if (sm.matchType == SettingsManager.MatchType.GoldenDisc) mode = 3;
            else if (sm.matchType == SettingsManager.MatchType.DeathMatch) mode = sm.teamMatch ? 1 : 0;
            else return;   // 其它模式（KingOfTheHill 等）面板没有对应按钮，先不发
            if (mode == _lastSentMatchMode)
            {
                return;
            }
            _lastSentMatchMode = mode;
            Session.SendMatchMode((byte)mode);
            Plugin.Log.LogInfo($"[模式选择] 主机当前模式={QuickMatch.ModeName(mode)} → 下发");
        }

        private void ClearSelfVelocityWhenIdle()
        {
            if (Session == null || Session.Role != NetRole.Client || !Session.Connected)
            {
                return;
            }
            try
            {
                var gm = Singleton<GameManager>.Instance;
                if (gm == null)
                {
                    return;
                }
                var self = FindPlayer(gm, Session.LocalPlayerId);
                if (self == null || self.actorState != Actor.ActorState.Alive)
                {
                    return;
                }
                var input = self.GetComponent<PlayerInput>();
                if (input == null)
                {
                    return;
                }
                bool idle = input.inputMove.sqrMagnitude < 0.01f
                            && !self.IsDashing && !self.isLunging && !self.IsStunned;
                if (!idle)
                {
                    return;
                }
                if (self.velocity.sqrMagnitude > 0.01f)
                {
                    self.velocity = Vector3.zero;
                }
            }
            catch { }
        }


        private bool _hsDumped;
        private float _hsDumpDueAt = -1f;

        private void DumpSceneSpritesOnce()
        {
            if (_hsDumped)
            {
                return;
            }
            var gm = Singleton<GameManager>.Instance;
            if (gm == null || gm.gameState != GameManager.GameState.Playing)
            {
                _hsDumpDueAt = -1f;
                return;
            }
            // ★ 2.25.1：**进 Playing 后等 2 秒再 dump。**
            // 上一版在进图第一帧就 dump，结果多出 14 行 Crate/Pottery 的 MESH 差异 ——
            // 而那些 mesh 属于可破坏物的 debris 碎片，DestructableObstacle.Start 会把自己的碎片
            // 全部 SetActive(false)（DestructableObstacle.cs:24-31）。
            // 第一帧 dump 时起始动画/初始化还没跑完，等于把「还没隐藏的碎片」当成了差异。
            if (_hsDumpDueAt < 0f)
            {
                _hsDumpDueAt = Time.realtimeSinceStartup + 2f;
                return;
            }
            if (Time.realtimeSinceStartup < _hsDumpDueAt)
            {
                return;
            }
            _hsDumped = true;
            try
            {
                // 2.24.9：上一版只 dump 了 sprite 的名字，两端完全一致（36 条 0 差异），
                // 说明差异不在这层 —— 现在把 **颜色 / 3D 物件 / 相机** 也一起打出来。
                var cam = Singleton<Camera3D>.Instance;
                var gmCam = cam != null ? cam.gameCamera : null;
                if (gmCam != null)
                {
                    Plugin.Log.LogInfo(
                        $"[场景清单] {Session.Role} 相机 pos=({gmCam.transform.position.x:F2},{gmCam.transform.position.y:F2}) " +
                        $"ortho={gmCam.orthographic}/{gmCam.orthographicSize:F2} fov={gmCam.fieldOfView:F2} " +
                        $"屏幕={Screen.width}x{Screen.height}");
                }

                var list = new System.Collections.Generic.List<string>();
                var srs = UnityEngine.Object.FindObjectsOfType<SpriteRenderer>();
                for (int i = 0; i < srs.Length; i++)
                {
                    var sr = srs[i];
                    if (sr == null)
                    {
                        continue;
                    }
                    var p = sr.transform.position;
                    string spriteName = sr.sprite != null ? sr.sprite.name : "无";
                    var col = sr.color;
                    list.Add($"{p.x:F1},{p.y:F1}|{sr.name}|{spriteName}|" +
                             $"{col.r:F2},{col.g:F2},{col.b:F2},{col.a:F2}");
                }
                var mrs = UnityEngine.Object.FindObjectsOfType<MeshRenderer>();
                for (int i = 0; i < mrs.Length; i++)
                {
                    var mr = mrs[i];
                    if (mr == null)
                    {
                        continue;
                    }
                    var p = mr.transform.position;
                    string matName = mr.sharedMaterial != null ? mr.sharedMaterial.name : "无";
                    list.Add($"{p.x:F1},{p.y:F1}|MESH:{mr.name}|{matName}");
                }
                list.Sort(System.StringComparer.Ordinal);
                Plugin.Log.LogInfo($"[场景清单] {Session.Role} sprite 共 {list.Count} 条，下面按坐标排序：");
                for (int i = 0; i < list.Count && i < 80; i++)
                {
                    Plugin.Log.LogInfo("[场景清单] " + list[i]);
                }
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[场景清单] dump 失败：" + ex.Message);
            }
        }
        private float _hsDiagAt;
    }
}
