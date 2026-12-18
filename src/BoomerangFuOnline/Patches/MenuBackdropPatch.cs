using System.Text;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 比赛设置界面的背景（P2：蓝底）。
    ///
    /// 游戏原生的菜单链是 main → lobby → settings：lobby 自己会关掉 mainMenuBGCamera
    /// （UIMenuLobby.Init:159），因为大厅的背景由玩法相机负责。
    /// 我们是 main → settings 直跳，主菜单的整块 UI（含背景装饰层）被 disableCurrentMenu 关掉，
    /// 剩下能看到的就只有相机清屏色 —— 也就是那块蓝。
    ///
    /// 这里做两件事：
    ///   1) 把主菜单的那台背景相机和 UI 后处理重新打开（等于复刻 UIMenuMain.Init 的动作）；
    ///   2) 把当时所有相机的名字/开关/清屏设置、以及主菜单的层级打一遍日志。
    ///      背景到底是谁画出来的，得靠这份日志定，不再靠猜。
    /// </summary>
    [HarmonyPatch(typeof(UIManager), "PushMenu")]
    internal static class MenuBackdropPatch
    {
        private static UIMenuBase _previous;

        private static void Prefix(UIManager __instance, bool disableCurrentMenu)
        {
            _previous = disableCurrentMenu && __instance != null ? __instance.GetCurrentMenu() : null;
        }

        private static void Postfix(UIMenuBase menu)
        {
            // 临时停用：怀疑它干扰了"主菜单 → 大厅"的切换。
            //
            // 症状是点开始之后 UI 输入层（EventSystem + Rewired）整体失效，
            // 而我们的 IMGUI 面板（F1）仍然可用 —— 说明卡的是游戏自己的 UI 输入。
            // 这个补丁 hook 的正是 PushMenu，而"点开始"就是 PushMenu(lobby)，嫌疑最大。
            // 先关掉验证，确认后再决定怎么改。
            if (true)
            {
                return;
            }

            var prev = _previous;
            _previous = null;
            if (prev == null || menu == null || menu.MenuID != UIMenuBase.MenuType.MatchSettings)
            {
                return;
            }

            var ui = Singleton<UIManager>.Instance;
            if (ui != null)
            {
                if (ui.mainMenuBGCamera != null && !ui.mainMenuBGCamera.enabled)
                {
                    ui.mainMenuBGCamera.enabled = true;
                    Plugin.Log.LogInfo("[背景] 重新打开 mainMenuBGCamera");
                }
                try
                {
                    if (Singleton<Camera3D>.Instance != null && Singleton<Camera3D>.Instance.uiCameraPostProcessing != null)
                    {
                        Singleton<Camera3D>.Instance.uiCameraPostProcessing.enabled = true;
                    }
                }
                catch
                {
                }
            }

            DumpCameras();
            DumpHierarchy(prev, "Main");
            DumpHierarchy(menu, "MatchSettings");
        }

        private static void DumpCameras()
        {
            var sb = new StringBuilder("[背景] 相机清单:");
            var cams = Camera.allCameras;
            for (int i = 0; i < cams.Length; i++)
            {
                var c = cams[i];
                if (c == null)
                {
                    continue;
                }
                sb.Append($" [{c.name}/depth={c.depth}/clear={c.clearFlags}/{c.backgroundColor}]");
            }
            Plugin.Log.LogInfo(sb.ToString());
        }

        private static void DumpHierarchy(UIMenuBase menu, string tag)
        {
            if (menu == null)
            {
                return;
            }
            var sb = new StringBuilder($"[背景] {tag} 层级:");
            for (int i = 0; i < menu.transform.childCount; i++)
            {
                var child = menu.transform.GetChild(i);
                var img = child.GetComponent<UnityEngine.UI.Image>();
                sb.Append($" \"{child.name}\"{(child.gameObject.activeSelf ? "" : "(off)")}");
                if (img != null)
                {
                    sb.Append($"[img sprite={(img.sprite != null ? img.sprite.name : "无")} color={img.color}]");
                }
            }
            Plugin.Log.LogInfo(sb.ToString());
        }
    }
}
