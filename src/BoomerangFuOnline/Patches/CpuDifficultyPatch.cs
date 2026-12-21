using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    // 原版在初始化、战斗判定和协程里都读取同一个难度字段。
    // 仅替换读取结果，不改写全局设置，也不替换原版寻路或行为树。
    [HarmonyPatch]
    internal static class CpuDifficultyPatch
    {
        private static readonly FieldInfo Difficulty = AccessTools.Field(typeof(SettingsManager), "botDifficulty");
        private static readonly MethodInfo Select = AccessTools.Method(typeof(CpuDifficultyPatch), nameof(ForPlayer));

        private static IEnumerable<MethodBase> TargetMethods()
        {
            foreach (var root in new[] { typeof(AI), typeof(PlayerAI) })
            {
                foreach (var method in AccessTools.GetDeclaredMethods(root))
                    if (ReadsDifficulty(method)) yield return method;
                foreach (var nested in root.GetNestedTypes(BindingFlags.Public | BindingFlags.NonPublic))
                {
                    var move = AccessTools.DeclaredMethod(nested, "MoveNext");
                    if (move != null && ReadsDifficulty(move) && OwnerField(nested) != null) yield return move;
                }
            }
        }

        private static FieldInfo OwnerField(Type type) =>
            Array.Find(type.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance),
                f => typeof(AI).IsAssignableFrom(f.FieldType));

        private static bool ReadsDifficulty(MethodInfo method)
        {
            if (method.IsStatic || method.IsAbstract || method.ContainsGenericParameters) return false;
            var bytes = method.GetMethodBody()?.GetILAsByteArray();
            if (bytes == null) return false;
            for (int i = 0; i + 4 < bytes.Length; i++)
                if (bytes[i] == OpCodes.Ldfld.Value && BitConverter.ToInt32(bytes, i + 1) == Difficulty.MetadataToken)
                    return true;
            return false;
        }

        private static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions,
            MethodBase __originalMethod)
        {
            var type = __originalMethod.DeclaringType;
            foreach (var code in instructions)
            {
                yield return code;
                if (!code.LoadsField(Difficulty)) continue;
                yield return new CodeInstruction(OpCodes.Ldarg_0);
                if (!typeof(AI).IsAssignableFrom(type))
                    yield return new CodeInstruction(OpCodes.Ldfld, OwnerField(type));
                yield return new CodeInstruction(OpCodes.Call, Select);
            }
        }

        private static SettingsManager.BotDifficulty ForPlayer(SettingsManager.BotDifficulty original, AI ai)
        {
            var s = Plugin.Instance?.Session;
            if (s == null || s.CpuCount == 0 || !(ai is PlayerAI)) return original;
            var p = ai.GetComponent<Player>();
            if (!p || !s.HostCpu(p.playerID)) return original;
            return (SettingsManager.BotDifficulty)(s.Difficulty(p.playerID) - 1);
        }
    }
}
