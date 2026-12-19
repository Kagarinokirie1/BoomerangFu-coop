using System;
using HarmonyLib;

namespace BoomerangFuOnline.Patches
{
    // 原版 Init 内的保存可能异步完成，复用同一个胜利页时仅检查 activeSelf 不够。
    [HarmonyPatch(typeof(SettingsManager), "SaveUnlockedItems")]
    internal static class MatchAwardPatch
    {
        private static int _ticket, _generation, _round;

        internal static bool PreviousRound(Net.OnlineSession s) =>
            s.Generation == _generation && _round > 0 && s.LoadedRound > _round;
        internal static void Cancel() => _ticket++;

        [HarmonyPriority(Priority.First)]
        private static void Prefix(ref Action<bool> __0)
        {
            var session = Plugin.Instance?.Session;
            if (session?.Connected != true || !(__0?.Target is UIMenuMatchEnd menu)) return;
            int generation = session.Generation;
            _generation = generation;
            _round = session.LoadedRound;
            int ticket = ++_ticket;
            var callback = __0;
            __0 = saved =>
            {
                if (ticket != _ticket || session.Generation != generation || !menu || !menu.gameObject.activeInHierarchy)
                {
                    Plugin.Log.LogInfo("[整场结算] 已忽略旧颁奖回调");
                    return;
                }
                Cancel();
                callback(saved);
            };
            if (Runtime.AwardScenario.DelaySave)
            {
                var delayed = __0;
                __0 = saved => Plugin.Instance.StartCoroutine(Runtime.AwardScenario.LateSave(delayed));
            }
        }
    }
}
