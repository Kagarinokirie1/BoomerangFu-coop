using System.Collections;
using System.Collections.Generic;
using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 仅供隔离桌面。奖励只排入本进程的展示队列，存档由 TestUnlockSavePatch 拦截。
    [HarmonyPatch(typeof(UIMenuMatchEnd), "Init")]
    internal static class AwardScenario
    {
        private static string Mode => ScenarioCheck.AwardTest;
        private static bool Target => Mode != "awardlocal" && Plugin.Instance.Session.Role == NetRole.Client &&
            SlotMap.MySlotInHostView == (Plugin.Instance.Session.LoadedRound == 2 || Mode == "awardload" ? 2 : 1);
        private static bool Prepare() => Mode != "";
        private static float _secondAt, _mainAt;
        private static int _observed;
        private static bool _quit, _done;
        private static float _localAt;
        private static int _matches;
        private static bool _localStable;
        internal static bool Restart { get; private set; }

        private static void Postfix(ref float ___prevProgress, ref bool ___areAnyItemsAvailableToUnlock)
        {
            var gm = Singleton<GameManager>.Instance;
            gm.ClearNextItemsToUnlock();
            ___areAnyItemsAvailableToUnlock = Target;
            if (!Target) return;
            ___prevProgress = 0.9f;
            Singleton<SettingsManager>.Instance.UnlockedItems.totalProgress = 2100;
            gm.nextHatsToUnlock.Add(new KeyValuePair<CharacterType, HatType>(CharacterType.Bacon, HatType.Glasses));
            gm.nextHatsToUnlock.Add(new KeyValuePair<CharacterType, HatType>(CharacterType.Sushi, HatType.Glasses));
            Plugin.Log.LogInfo($"[奖励演练] 单端双奖励 槽={SlotMap.MySlotInHostView}");
        }

        // 模拟其他加载入口已消耗关卡、普通菜单栈已弹出，独立解锁层仍在。
        internal static bool KeepOverlay(int round) => Mode == "awardstale" && round >= 2 && round <= 3 &&
            SlotMap.MySlotInHostView == round - 1;

        internal static bool HoldFollow(int round) => round == 2 && Mode == "awardquit" && Target;
        internal static bool HoldLoad(int round) => round == 2 && Mode == "awardload" && Target;
        internal static bool DelaySave => Mode == "awardlate" && Target;

        internal static IEnumerator LateSave(System.Action<bool> callback)
        {
            yield return new WaitForSecondsRealtime(17f);
            Plugin.Log.LogInfo("[奖励演练] 迟到保存回调");
            callback(true);
        }

        internal static void GuestQuit(UIMenuMatchEnd end)
        {
            if (_localAt != 0 || !end.quitButton.activeInHierarchy || !end.rematchButton.interactable ||
                !end.rematchButton.gameObject.activeInHierarchy) return;
            _localAt = Time.realtimeSinceStartup;
            _matches = Singleton<SettingsManager>.Instance.UnlockedItems.totalMatchesPlayed;
            Plugin.Log.LogInfo("[奖励演练] 客机点击胜利页退出");
            end.UIResponse_Quit();
        }

        internal static void Observe(OnlineSession s, GameManager gm)
        {
            var ui = Singleton<UIManager>.Instance;
            float now = Time.realtimeSinceStartup;
            if (!ui || _done) return;
            if (Mode == "awardlocal")
            {
                if (_localAt != 0 && !_localStable)
                {
                    if (ui.GetCurrentMenu()?.MenuID != UIMenuBase.MenuType.Main ||
                        Singleton<SettingsManager>.Instance.UnlockedItems.totalMatchesPlayed != _matches)
                    {
                        _done = true;
                        Plugin.Log.LogError("[奖励演练] 客机退出后再次结算或主菜单被覆盖");
                    }
                    else if (now - _localAt >= 15f)
                    {
                        _localStable = true;
                        Plugin.Log.LogInfo($"[奖励演练] 客机自行退出稳定 导航={ui.eventSystem.sendNavigationEvents} 计奖不变");
                    }
                }
                if (s.LoadedRound == 2 && gm.gameState == GameManager.GameState.Playing) _secondAt = now;
            }
            else if (s.PendingLevelPathStamp == 2 && _secondAt == 0) _secondAt = now;
            if (s.Role == NetRole.Host && !_quit && _secondAt > 0 &&
                (Mode == "awardquit" && now - _secondAt >= 2.5f ||
                 Mode == "awardload" && gm.gameState == GameManager.GameState.Playing))
                Quit(ui);
            if (_secondAt == 0 || Restart) return;
            if (ui.GetCurrentMenu()?.MenuID == UIMenuBase.MenuType.Main)
            {
                if (_mainAt == 0) _mainAt = now;
                if (now - _mainAt >= 15)
                {
                    Restart = true;
                    var selected = ui.eventSystem.currentSelectedGameObject;
                    Plugin.Log.LogInfo($"[奖励演练] 主菜单稳定 导航={ui.eventSystem.sendNavigationEvents} 选中={selected && selected.activeInHierarchy} 连接={s.Connected}");
                }
            }
            else if (_mainAt > 0)
            {
                _done = true;
                Plugin.Log.LogError("[奖励演练] 主菜单被覆盖");
            }
        }

        private static void Quit(UIManager ui)
        {
            _quit = true;
            Plugin.Log.LogInfo("[奖励演练] 房间内退出");
            ui.GetMenu<UIMenuPause>(UIMenuBase.MenuType.Pause).UIResponse_Quit();
        }

        internal static bool Playing(OnlineSession s, GameManager gm, float t)
        {
            if (_done || t < (s.Role == NetRole.Host ? 16f : 15f) || _observed == s.LoadedRound)
                return _observed == s.LoadedRound && !_quit && !Restart;
            _observed = s.LoadedRound;
            var ui = Singleton<UIManager>.Instance;
            if (ui.GetCurrentMenu() || gm.players.Count != 3 || gm.matchWinners.Count != 0 ||
                gm.players.Exists(p => !p.character.IsVisible || p.actorState != Actor.ActorState.Alive ||
                    gm.matchScores[p.playerID].Points != 0) || s.CrownSlots != 0)
            {
                _done = true;
                Plugin.Log.LogError($"[奖励演练] 旧场残留或角色不可用 回合={_observed} 菜单={ui.GetCurrentMenu()?.MenuID} 存活={gm.players.FindAll(p => p.actorState == Actor.ActorState.Alive).Count}");
                return false;
            }
            Plugin.Log.LogInfo($"[奖励演练] 场内稳定 回合={_observed}");
            if (Restart)
            {
                _done = true;
                Plugin.Log.LogInfo("[奖励演练] 完成");
            }
            else if (s.Role == NetRole.Host && (_observed == 3 || Mode == "awardlate" || Mode == "awardlocal")) Quit(ui);
            return !_quit && !Restart;
        }

        internal static IEnumerator Hold(IEnumerator original)
        {
            if (!original.MoveNext()) yield break;
            yield return original.Current;
            if (Target) yield return new WaitForSecondsRealtime(25f);
            while (original.MoveNext()) yield return original.Current;
        }
    }

    // 只数原版发起的事件，不打开声音。
    [HarmonyPatch(typeof(AudioManager), "PlayOneShot")]
    internal static class AwardSoundPatch
    {
        private static bool Prepare() => ScenarioCheck.AwardTest == "awardlocal";
        private static void Prefix(string __0)
        {
            if (__0 == "event:/ui/matchend_victory" || __0 == "event:/ui/progress_show" || __0 == "event:/ui/unlock_item")
                Plugin.Log.LogInfo("[奖励音效] " + __0);
        }
    }

    [HarmonyPatch(typeof(UIProgressBar), "Animate")]
    internal static class HoldProgressPatch
    {
        private static bool Prepare() => ScenarioCheck.AwardTest == "awardbar";
        private static void Postfix(ref IEnumerator __result) => __result = AwardScenario.Hold(__result);
    }

    [HarmonyPatch(typeof(UIMenuUnlocked), "IntroAnimation")]
    internal static class HoldIntroPatch
    {
        private static bool Prepare() => ScenarioCheck.AwardTest == "awardintro";
        private static void Postfix(ref IEnumerator __result) => __result = AwardScenario.Hold(__result);
    }
}
