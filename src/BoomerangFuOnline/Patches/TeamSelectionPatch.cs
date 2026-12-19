using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    [HarmonyPatch(typeof(UIMatchSettingTeamsModule), "AssignPlayerToTeam")]
    internal static class TeamSelectionPatch
    {
        // 同机真人和代理都只使用房主确认的逐人队表，禁止原版按机器人数量重排。
        private static void Prefix(ref bool updateBotTeams)
        {
            // 远端真人在大厅使用 Bot 槽，禁止本地自动分配覆盖他们选定的队伍。
            if (Plugin.Instance?.Session?.Connected == true) updateBotTeams = false;
        }
    }

    [HarmonyPatch]
    internal static class TeamArrowPatch
    {
        private static IEnumerable<MethodBase> TargetMethods()
        {
            yield return AccessTools.Method(typeof(UIArrow), "NudgeLeft");
            yield return AccessTools.Method(typeof(UIArrow), "NudgeRight");
        }

        private static bool Prefix(UIArrow __instance)
        {
            // 队表可能在 UIArrow.Start 初始化前到达。只跳过缺少图片时的位移动画。
            var s = Plugin.Instance?.Session;
            return s == null || s.Role == Net.NetRole.None || __instance.GetRect() != null;
        }
    }
}
