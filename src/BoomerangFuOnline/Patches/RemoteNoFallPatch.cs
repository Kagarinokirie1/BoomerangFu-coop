using BoomerangFuOnline.Net;
using BoomerangFuOnline.Runtime;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    // 客机本体和远端代理都由主机回放启动下坠。拦在 Player 入口，避免只跳过
    // Actor.StartFall 后仍出现恐慌表情、取消瞄准或把已隐藏的角色重新显示。
    [HarmonyPatch(typeof(Player), "StartFall")]
    internal static class RemoteNoFallPatch
    {
        private static bool Prefix(Player __instance)
        {
            var plugin = Plugin.Instance;
            if (plugin?.Session?.Connected != true) return true;
            if (plugin.Session.Role == NetRole.Client) return NetSyncBehaviour.ApplyingFall;

            if (plugin.Session.Role != NetRole.Host)
            {
                return true;
            }

            // 只处理"代表客机的那个角色"
            var src = __instance.GetComponent<RemoteInputSource>();
            if (src == null)
            {
                return true;
            }

            // 只在"位置明显不合理"时拦（传送/初始化时坐标飞到关卡外），其余放行。
            //
            // 之前是无条件拦掉，结果是代理真的掉水里也不播落水动画 ——
            // 客机视角有动画（那是它自己本地播的），主机视角什么都没有。
            var lm = Singleton<LevelManager>.Instance;
            bool outside = false;
            try
            {
                if (lm != null && lm.level != null)
                {
                    outside = !lm.IsInBounds(__instance.transform.position);
                }
            }
            catch { }

            var pos = __instance.transform.position;
            // 位置离谱（关卡外很远）才认为是误判，正常掉水必须放行
            bool teleported = pos.sqrMagnitude > 3000f || Mathf.Abs(pos.x) > 60f || Mathf.Abs(pos.y) > 60f;
            if (outside && teleported)
            {
                Plugin.Log.LogInfo(
                    $"[代理判定] 拦下 {__instance.name} 的异常掉落（位置={pos}）");
                return false;
            }

            return true;
        }
    }

    // 本地计时走完可能比主机通知更早，尤其是高延迟或丢包时。保留动作，等待可靠死因。
    [HarmonyPatch(typeof(Player), "Die")]
    internal static class ClientFallDeathPatch
    {
        private static bool Prefix(Actor.DeathType deathType)
        {
            var s = Plugin.Instance?.Session;
            return deathType != Actor.DeathType.fall || s?.Connected != true ||
                s.Role != NetRole.Client || NetSyncBehaviour.ApplyingRemoteDeath;
        }
    }
}
