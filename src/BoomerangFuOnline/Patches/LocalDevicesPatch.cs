using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using BoomerangFuOnline.Runtime;

namespace BoomerangFuOnline.Patches
{
    // 启动、游戏场景和标题页都会重新读取配置。在读取完成时设置，允许之后手动关闭。
    [HarmonyPatch(typeof(SettingsManager), "OnOptionsLoaded")]
    internal static class SharedKeyboardPatch
    {
        private static void Postfix(SettingsManager __instance)
        {
            var options = __instance.GameOptions;
            if (options == null) return;
            bool previous = options.secondKeyboardAllowed;
            options.secondKeyboardAllowed = true;
            Plugin.Log.LogInfo($"[共享键盘] 加载选项后开启，原设置={previous}");
        }
    }

    // 原版 CreatePlayer 以大厅 playerID 创建控制器。选择的设备可能由其他 Rewired 玩家持有。
    [HarmonyPatch(typeof(GameManager), "CreatePlayer")]
    internal static class LocalControllerPatch
    {
        private static void Postfix(GameManager __instance, UILobbyPlayer lobbyPlayer)
        {
            var s = Plugin.Instance?.Session;
            if (s == null || !s.Connected || !s.IsLocal(lobbyPlayer.playerID)) return;
            foreach (var p in __instance.players)
                if (p && p.playerID == lobbyPlayer.playerID)
                {
                    LocalDevices.Bind(p);
                    var c = p.GetComponent<RewiredController>();
                    Plugin.Log.LogInfo($"[本机设备] P{s.FirstSlot + p.playerID + 1} 本地={p.playerID} 类型={p.playerType} Rewired={c?.rewiredID} 设备={LocalDevices.Label(p.playerID)} 可用={c && c.enabled}");
                }
        }
    }

    [HarmonyPatch]
    internal static class OnlineDevicePatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            foreach (var type in new[] { typeof(GameManager), typeof(UIMenuLobby) })
            {
                yield return AccessTools.Method(type, "OnControllerConnected");
                yield return AccessTools.Method(type, "OnControllerDisconnected");
            }
            yield return AccessTools.Method(typeof(GameManager), "FindAvailableAI");
        }

        private static bool Prefix() => Plugin.Instance?.Session?.Connected != true;
    }
}
