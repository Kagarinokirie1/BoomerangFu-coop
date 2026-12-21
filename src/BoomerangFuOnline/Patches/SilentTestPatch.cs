using System.IO;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    // 仅在脚本启动的批处理副本中挂载。静音只针对本进程，不写游戏选项。
    [HarmonyPatch(typeof(AudioManager), "Start")]
    internal static class SilentTestPatch
    {
        private static bool HasTestFlag() =>
#if PANEL_TEST
            File.Exists(Path.Combine(BepInEx.Paths.ConfigPath, "bfo_panel.flag")) ||
#endif
            File.Exists(Path.Combine(BepInEx.Paths.ConfigPath, "bfo_autohost.flag")) ||
            File.Exists(Path.Combine(BepInEx.Paths.ConfigPath, "bfo_autotest.flag"));
#if PANEL_TEST
        internal static readonly bool Enabled = System.Array.IndexOf(System.Environment.GetCommandLineArgs(), "-bfo-panel-test") >= 0 &&
            File.Exists(Path.Combine(BepInEx.Paths.ConfigPath, "bfo_panel.flag"));
#else
        internal static readonly bool Enabled = Application.isBatchMode && HasTestFlag();
#endif
        private static float _nextCheck;

        internal static void CheckExit()
        {
            if (!Enabled || Time.realtimeSinceStartup < _nextCheck) return;
            _nextCheck = Time.realtimeSinceStartup + 0.5f;
            if (!HasTestFlag()) Application.Quit();
        }

        private static bool Prepare() => Enabled;

        private static void Postfix()
        {
            try
            {
                var bus = FMODUnity.RuntimeManager.GetBus("bus:/");
                if (bus.setMute(true) == FMOD.RESULT.OK && bus.getMute(out bool muted) == FMOD.RESULT.OK && muted)
                {
                    Plugin.Log.LogInfo("[静默测试] 已确认本进程静音");
                    return;
                }
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogError("[静默测试] 无法访问音频总线 " + ex.Message);
            }
            Plugin.Log.LogError("[静默测试] 静音失败，停止测试");
            Application.Quit();
        }
    }

    [HarmonyPatch(typeof(SettingsManager), "SaveUnlockedItems")]
    internal static class TestUnlockSavePatch
    {
        private static bool Prepare() => SilentTestPatch.Enabled;

        private static bool Prefix(System.Action<bool> __0)
        {
            __0?.Invoke(true);
            return false;
        }
    }

    // 启动画面原本要等手柄或键盘输入，后台演练直接调用同一个按钮响应。
    [HarmonyPatch(typeof(UIMenuSplash), "Init")]
    internal static class TestSplashPatch
    {
        private static bool Prepare() => SilentTestPatch.Enabled;

        private static void Postfix(UIMenuSplash __instance)
        {
            __instance.UIResponse_Begin();
            Plugin.Log.LogInfo("[静默测试] 已提交启动界面");
        }
    }
}
