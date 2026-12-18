using System;
using System.Reflection;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 接管 UIMenuLobby.Init —— 修「退出比赛后大厅卡死」。
    ///
    /// 原版 Init（UIMenuLobby.cs:156-167）一共四步，全挤在一个方法里：
    ///     base.Init();
    ///     UIManager.mainMenuBGCamera.enabled = false;      ← 相机引用可能是死引用
    ///     Camera3D.uiCameraPostProcessing.enabled = false;
    ///     ResumeLobby();                                   ← 真正的大厅初始化
    ///     ZoomInWrapper();
    /// 只要中间任意一步抛异常，后面的全被跳过。ResumeLobby 不跑 = 大厅没初始化，
    /// 界面还在、但什么都不响应 —— 这就是"卡死"。
    ///
    /// 交接文档里的结论是「吞异常 + 反射补调 ResumeLobby 也炸，所以修不了」。
    /// 那次只看到第一层：真正的问题是四步互相牵连，且只说"炸了"没说炸在哪一步。
    /// 这里把四步拆成四个独立的步骤，各自 try/catch，任何一步失败都不拖累后面；
    /// 每个异常完整打进日志（类型 + 消息 + 内层 + 栈顶两帧），下一次不用再猜。
    /// ResumeLobby 万一还是炸，再用逐项兜底把它该做的事补一遍（全是 set true / 清零，幂等）。
    ///
    /// 另外配一个看门狗（LobbyRecoveryWatchdog）：1.5 秒后如果大厅没真的挂到菜单栈顶上，
    /// 就直接回主菜单 —— 宁可回主菜单，也不把人扔在"能看不能点"的界面里。
    /// </summary>
    [HarmonyPatch(typeof(UIMenuLobby), "Init")]
    internal static class LobbyInitGuardPatch
    {
        private static readonly MethodInfo ResumeLobbyMi =
            AccessTools.Method(typeof(UIMenuLobby), "ResumeLobby");

        private static readonly MethodInfo ZoomInWrapperMi =
            AccessTools.Method(typeof(UIMenuBase), "ZoomInWrapper");

        /// <summary>最近一次接管是否全程无异常（只用于日志）。</summary>
        internal static bool LastInitClean = true;

        private static bool Prefix(UIMenuLobby __instance)
        {
            UIManager ui;
            try
            {
                ui = Singleton<UIManager>.Instance;
            }
            catch
            {
                return true;   // 单例还没起来，交给原版
            }
            if (ui == null || __instance == null)
            {
                return true;
            }

            LastInitClean = true;

            // ① base.Init() 的等价物（UIMenuBase.cs:43-58，逐行照抄）
            Step("base.Init()", () =>
            {
                if (ui.eventSystem != null)
                {
                    ui.eventSystem.SetSelectedGameObject(null);
                }
                if (__instance.lastSelection != null)
                {
                    ui.SetSelectedGameObject(__instance.lastSelection);
                }
                else if (__instance.initialSelection != null)
                {
                    ui.SetSelectedGameObject(__instance.initialSelection);
                }
                __instance.UpdateMasterButtonPrompts();
            });

            // ② 关主菜单背景相机
            Step("关主菜单背景相机", () =>
            {
                var cam = ui.mainMenuBGCamera;
                if (cam == null)
                {
                    Plugin.Log.LogWarning(
                        "[大厅守护] mainMenuBGCamera 是死引用（退出比赛时随场景销毁了），" +
                        "这一步跳过 —— 效果本来就等于'关掉'，不该让它拖垮整个 Init");
                    return;
                }
                cam.enabled = false;
            });

            // ③ 关 UI 相机后处理
            Step("关 UI 相机后处理", () =>
            {
                var c3 = Singleton<Camera3D>.Instance;
                var pp = c3 != null ? c3.uiCameraPostProcessing : null;
                if (pp == null)
                {
                    Plugin.Log.LogWarning("[大厅守护] uiCameraPostProcessing 是死引用，跳过");
                    return;
                }
                pp.enabled = false;
            });

            // ④ ResumeLobby：这是"大厅能不能用"的唯一开关，必须尽最大努力跑完
            Step("ResumeLobby()", () =>
            {
                if (ResumeLobbyMi == null)
                {
                    throw new MissingMethodException("UIMenuLobby.ResumeLobby 没找到");
                }
                try
                {
                    ResumeLobbyMi.Invoke(__instance, null);
                }
                catch (TargetInvocationException tie)
                {
                    throw tie.InnerException ?? tie;
                }
            }, () => FallbackResumeLobby(__instance));

            // ⑥ 玩家槽那一层归位（见 RestoreUiPlayersCanvas 注释）
            Safe("uiPlayersCanvas 归位", () => RestoreUiPlayersCanvas(__instance));

            // ⑤ 入场缩放
            Step("ZoomInWrapper()", () =>
            {
                if (ZoomInWrapperMi != null)
                {
                    ZoomInWrapperMi.Invoke(__instance, null);
                }
            });

            if (LastInitClean)
            {
                Plugin.Log.LogInfo("[大厅守护] 大厅 Init 四步全部正常执行");
            }
            else
            {
                Plugin.Log.LogWarning(
                    "[大厅守护] 大厅 Init 有步骤抛异常，但已隔离处理完毕（详见上面的异常行）");
                LobbyRecoveryWatchdog.Arm(__instance);
            }

            // 原方法不再执行
            return false;
        }

        /// <summary>
        /// 把"玩家槽那一层"（uiPlayersCanvas）摆回原位。
        ///
        /// UIMenuLobby.Suspend()（进比赛设置时）干了两件事：
        ///     uiPlayersCanvas.transform.DOScale(0.8f)      → 缩小
        ///     uiPlayersCanvas.transform.DOLocalMove(up*300)→ 整体挪到屏幕上方
        /// 于是那 6 个"加入"圆圈就出画面了 —— 这正是"联机时把圈删掉"的实际效果。
        ///
        /// 但把它挪回来只有 Resume() 会做（uiPlayersScaleTweener.PlayBackwards()），
        /// 而"退出比赛 → 重新进大厅"走的是 Init()，不是 Resume()。
        /// 结果从联机退回主菜单后，单人再进大厅，圆圈永远停在屏幕外面 —— 选不了人。
        ///
        /// 原位置就是 localPosition = 0、scale = 1（Suspend 的目标值是 up*300 / 0.8），
        /// 所以这里直接摆回去，不需要记住中间值。
        /// </summary>
        /// <summary>玩家槽层的原位（第一次进大厅时记下来，之后一律归位到它）。</summary>
        private static bool _homeCaptured;
        private static Vector3 _homePos;
        private static Vector3 _homeScale = Vector3.one;

        internal static void RestoreUiPlayersCanvas(UIMenuLobby lobby)
        {
            if (lobby == null)
            {
                return;
            }
            var canvas = lobby.uiPlayersCanvas;
            if (canvas == null)
            {
                return;
            }
            var t = canvas.transform;

            // 第一次进大厅：这时还没被 Suspend() 挪走过，位置就是预制体里的原版值 ——
            // 记下来当基准。不能像之前那样硬写 (0,0)：
            // Suspend 的目标是 DOLocalMove(up*300)，起点才是原位，原版根本不是零点；
            // 写成 (0,0) 会让整个槽位层偏低，压住下面的角色格子、还挡住"长按J开始"的提示。
            if (!_homeCaptured)
            {
                _homeCaptured = true;
                _homePos = t.localPosition;
                _homeScale = t.localScale;
                Plugin.Log.LogInfo(
                    $"[大厅守护] 记下玩家槽层原位 ({_homePos.x:F1},{_homePos.y:F1}) 缩放 {_homeScale.x:F2}");
                return;   // 第一次进来本来就是对的，不动
            }

            var before = t.localPosition;
            var beforeScale = t.localScale;
            t.localPosition = _homePos;
            t.localScale = _homeScale;
            if (!canvas.gameObject.activeSelf)
            {
                canvas.gameObject.SetActive(true);
            }
            if ((before - _homePos).sqrMagnitude > 0.01f || (beforeScale - _homeScale).sqrMagnitude > 0.001f)
            {
                Plugin.Log.LogInfo(
                    $"[大厅守护] 玩家槽那一层归位 → ({_homePos.x:F1},{_homePos.y:F1}) 缩放 {_homeScale.x:F2}" +
                    $"（进来时 ({before.x:F1},{before.y:F1}) 缩放 {beforeScale.x:F2}）");
            }
        }

        private static void Step(string name, Action action, Action fallback = null)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                LastInitClean = false;
                Plugin.Log.LogError($"[大厅守护] 步骤「{name}」抛异常：{Describe(ex)}");
                if (fallback == null)
                {
                    return;
                }
                try
                {
                    fallback();
                    Plugin.Log.LogWarning($"[大厅守护] 步骤「{name}」已用逐项兜底补偿");
                }
                catch (Exception ex2)
                {
                    Plugin.Log.LogError($"[大厅守护] 步骤「{name}」的兜底也失败：{Describe(ex2)}");
                }
            }
        }

        private static void Safe(string name, Action action)
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning($"[大厅守护] 兜底项「{name}」失败：{Describe(ex)}");
            }
        }

        private static string Describe(Exception ex)
        {
            if (ex == null)
            {
                return "null";
            }
            var s = ex.GetType().Name + ": " + ex.Message;
            var inner = ex.InnerException;
            if (inner != null)
            {
                s += "  ← 内层 " + inner.GetType().Name + ": " + inner.Message;
            }
            var st = ex.StackTrace;
            if (!string.IsNullOrEmpty(st))
            {
                var lines = st.Split('\n');
                s += "  @" + lines[0].Trim();
                if (lines.Length > 1)
                {
                    s += " <- " + lines[1].Trim();
                }
            }
            return s;
        }

        /// <summary>
        /// ResumeLobby 的逐项兜底：和 ResumeLobby 做的事一一对应。
        /// 全是"置 true / 清零"，重复执行无害，所以哪怕 ResumeLobby 只跑了一半也能补全。
        /// 唯一不补的是 ReInput 的事件订阅 —— 重复订阅会重复回调，不值当。
        /// </summary>
        private static void FallbackResumeLobby(UIMenuLobby lobby)
        {
            Safe("headerCanvas", () =>
            {
                if (lobby.headerCanvas != null) lobby.headerCanvas.enabled = true;
            });
            Safe("characterGridCanvas", () =>
            {
                if (lobby.characterGridCanvas != null) lobby.characterGridCanvas.enabled = true;
            });
            Safe("footerCanvas", () =>
            {
                if (lobby.footerCanvas != null) lobby.footerCanvas.enabled = true;
            });
            Safe("uiPlayers 显示", () =>
            {
                if (lobby.uiPlayers == null) return;
                for (int i = 0; i < lobby.uiPlayers.Length; i++)
                {
                    var p = lobby.uiPlayers[i];
                    if (p == null) continue;
                    if (p.readyState == UILobbyPlayer.ReadyState.Available)
                    {
                        p.gameObject.SetActive(true);
                    }
                }
            });
            Safe("ReadyCharge 清零", () => lobby.ReadyCharge = 0f);
            Safe("isReadyFullyCharged 清零", () =>
            {
                var f = AccessTools.Field(typeof(UIMenuLobby), "isReadyFullyCharged");
                if (f != null) f.SetValue(lobby, false);
            });
            Safe("格子刷新", () =>
            {
                if (lobby.characterGridCells == null) return;
                var alt = AccessTools.Method(typeof(UICharacterGridCell), "CheckAltCharacter");
                var locked = AccessTools.Method(typeof(UICharacterGridCell), "CheckLockedState");
                for (int i = 0; i < lobby.characterGridCells.Length; i++)
                {
                    var cell = lobby.characterGridCells[i];
                    if (cell == null) continue;
                    try { alt?.Invoke(cell, null); } catch { }
                    try { locked?.Invoke(cell, null); } catch { }
                }
            });
            Safe("ResetTeams() 逐玩家", () =>
            {
                if (lobby.uiPlayers == null) return;
                var setTeam = AccessTools.Method(typeof(UILobbyPlayer), "SetTeam");
                for (int i = 0; i < lobby.uiPlayers.Length; i++)
                {
                    var p = lobby.uiPlayers[i];
                    if (p == null) continue;
                    try
                    {
                        if (setTeam != null) setTeam.Invoke(p, new object[] { 0 });
                    }
                    catch (Exception ex)
                    {
                        Plugin.Log.LogWarning(
                            $"[大厅守护] 大厅玩家槽 {i} 设不了队伍颜色（角色对象已破损，跳过）：" +
                            (ex is TargetInvocationException tie && tie.InnerException != null
                                ? tie.InnerException.GetType().Name + ": " + tie.InnerException.Message
                                : ex.GetType().Name + ": " + ex.Message));
                    }
                }
            });
            Safe("CheckIfAllPlayersAreReady()", () => lobby.CheckIfAllPlayersAreReady());
        }
    }

    // 大厅预览可能在角色初始化渲染器之前调用 SetTeam。只给已经就绪的部件上色。
    [HarmonyPatch(typeof(CharacterPlayer), "UpdateColors")]
    internal static class UpdateColorsGuardPatch
    {
        private static readonly FieldInfo Melee = AccessTools.Field(typeof(Character), "meleeDiscRenderers");

        private static bool Prefix(CharacterPlayer __instance)
        {
            var gm = Singleton<GameManager>.Instance;
            if (gm == null || gm.gameState != GameManager.GameState.Menu) return true;
            var discs = Melee?.GetValue(__instance) as Renderer[];
            var body = __instance.colorableBits;
            var flattened = __instance.bodySquished;
            var node = flattened != null ? flattened.transform.Find("Squished") : null;
            var renderer = node != null ? node.GetComponent<Renderer>() : null;
            var colors = Singleton<ColorManager>.Instance;
            if (body != null && discs != null && colors != null && renderer != null &&
                !Array.Exists(body, x => x == null) && !Array.Exists(discs, x => x == null)) return true;
            BoomerangFuOnline.Diag.Log($"[大厅颜色] 身体={body?.Length ?? -1} 镖={discs?.Length ?? -1} 压扁节点={(renderer != null ? 1 : 0)}");
            if (body != null)
                foreach (var part in body)
                    if (part != null && __instance.BodyMatNormal != null) part.material = __instance.BodyMatNormal;
            if (discs != null && colors != null)
                foreach (var disc in discs)
                    if (disc != null) colors.SetDiscColor(disc, __instance.DiscColor);
            if (renderer != null && renderer.sharedMaterial != null)
                renderer.material.SetColor("_Color", __instance.Color);
            return false;
        }

        private static Exception Finalizer(Exception __exception)
        {
            if (__exception == null) return null;
            var gm = Singleton<GameManager>.Instance;
            if (gm == null || gm.gameState != GameManager.GameState.Menu) return __exception;
            Plugin.Log.LogWarning("[大厅颜色] 预览颜色刷新失败 " + __exception);
            return null;
        }
    }

    /// <summary>
    /// 大厅看门狗：Init 之后 2 秒，如果大厅没真的进菜单栈，
    /// 就退回主菜单。宁可回主菜单，也不让人停在"界面能看见、什么都点不动"的状态。
    /// </summary>
    internal static class LobbyRecoveryWatchdog
    {
        private static float _deadline = -1f;
        private static UIMenuLobby _target;

        internal static void Arm(UIMenuLobby lobby)
        {
            _target = lobby;
            _deadline = Time.realtimeSinceStartup + 2f;
        }

        internal static void Tick()
        {
            if (_deadline < 0f)
            {
                return;
            }
            if (Time.realtimeSinceStartup < _deadline)
            {
                return;
            }
            _deadline = -1f;

            var lobby = _target;
            _target = null;

            var ui = Singleton<UIManager>.Instance;
            if (ui == null || lobby == null)
            {
                return;
            }

            // 判据是"大厅在不在菜单栈里"，不是"是不是栈顶"。
            // 栈顶随时可能被别的菜单盖住（比赛设置、暂停、轮次标题），那是正常的。
            if (ui.IsMenu(lobby))
            {
                Plugin.Log.LogInfo("[大厅守护] 大厅已正常挂上，看门狗解除");
                return;
            }

            var current = ui.GetCurrentMenu();
            Plugin.Log.LogWarning(
                "[大厅守护] Init 之后 2 秒大厅仍不在菜单栈里" +
                (current != null ? $"（当前={current.GetType().Name}）" : "（菜单栈是空的）") +
                "，退回主菜单");
            try
            {
                ui.PopAllMenus();
                var main = ui.GetMenu(UIMenuBase.MenuType.Main);
                if (main != null)
                {
                    ui.PushMenu(main);
                    Plugin.Log.LogWarning("[大厅守护] 已退回主菜单");
                }
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError("[大厅守护] 退回主菜单也失败：" + ex.GetType().Name + ": " + ex.Message);
            }
        }
    }
}
