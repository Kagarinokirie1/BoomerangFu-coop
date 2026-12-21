using HarmonyLib;
using BoomerangFuOnline.Net;
using BoomerangFuOnline.Runtime;

namespace BoomerangFuOnline.Patches
{
    // 同角色可以共用大厅预制体，实际头饰只写入生成后的实例。
    [HarmonyPatch(typeof(Character), "InitCharacter")]
    internal static class CharacterHatPatch
    {
        private static void Prefix(Character __instance, Character.CharacterMode mode)
        {
            if (mode != Character.CharacterMode.Gameplay || !(__instance.actor is Player p)) return;
            var s = Plugin.Instance?.Session;
            var gm = Singleton<GameManager>.Instance;
            if (s == null || !s.Connected || !gm || !gm.players.Contains(p)) return;
            int slot = SlotMap.Unmirror(p.playerID);
            var hat = (HatType)s.MatchHat(slot);
            // 客机只展示，不能要求旁观者也刷到相同进度。禁配、缺资源和王冠交回原版。
            __instance.equippedHat = QuickMatch.FitsHat(gm, __instance.characterType, hat) ? hat : HatType.None;
            Plugin.Log.LogInfo($"[联机装扮] P{slot + 1} 角色={__instance.characterType} 头饰={__instance.equippedHat} 难度={s.Difficulty(slot)}");
        }
    }
}
