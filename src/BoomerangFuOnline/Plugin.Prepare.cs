using System;
using BoomerangFuOnline.Net;
using BoomerangFuOnline.Patches;
using BoomerangFuOnline.Runtime;
using BoomerangFuOnline.UI;
using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline
{
    public partial class Plugin
    {
        private System.Collections.IEnumerator DelayedQuickPrepare(float delay)
        {
            int token = ++_launchToken;
            yield return new WaitForSecondsRealtime(delay);
            if (token != _launchToken || !Session.Connected || Sync.QuitPending) yield break;

            var ui = Singleton<UIManager>.Instance;
            var lobby = ui != null ? ui.GetMenu(UIMenuBase.MenuType.Lobby) as UIMenuLobby : null;
            if (lobby == null)
            {
                Log.LogWarning("[快速开局] 客机找不到大厅对象");
                yield break;
            }

            CharacterType peer = CharacterType.Sushi;
            bool peerFromHostLobby = false;
            if (Session != null && Session.HasLobbyState && Session.LobbySlotCount > 0)
            {
                peer = (CharacterType)Session.LobbySlots[0].CharType;
                peerFromHostLobby = true;
            }

            // 【只读诊断】客机这一侧 Prepare 的入参从哪来（2.4.68）
            Log.LogInfo(
                $"[槽位诊断] 客机 Prepare 入参 myChar={Runtime.QuickMatch.MyChar} peer={peer} " +
                $"peer来源={(peerFromHostLobby ? "主机大厅槽0(主机MyChar)" : "本地默认Sushi")} " +
                $"槽表={DumpLobbySlots()} | {Patches.SlotDiag.SessionLine()}");

            Runtime.QuickMatch.Prepare(lobby, Runtime.QuickMatch.MyChar, peer);

            // ★ 2.22.0：等主机选的模式（最多 2 秒），然后在刚推上去的设置菜单里落地。
            //   UIResponse_XXX 会写 SettingsManager.matchType/teamMatch 再进下一页，
            //   所以这一步必须在 Prepare（PushMenu → Init）之后做，否则 NRE。
            var uiS = Singleton<UIManager>.Instance;
            var settingsS = uiS != null
                ? uiS.GetMenu(UIMenuBase.MenuType.MatchSettings) as UIMenuMatchSettings
                : null;
            float waitedMode = 0f;
            while (Session != null && !Session.HasMatchMode && waitedMode < 2f)
            {
                yield return new WaitForSecondsRealtime(0.1f);
                waitedMode += 0.1f;
            }
            if (token != _launchToken || !Session.Connected || Sync.QuitPending) yield break;
            if (Session != null && Session.HasMatchMode)
            {
                Runtime.QuickMatch.ApplyMode(settingsS, Session.MatchMode);
                _lastAppliedMatchMode = Session.MatchMode;
                Log.LogInfo(
                    $"[模式选择] 客机已落地主机的模式「{Runtime.QuickMatch.ModeName(Session.MatchMode)}」");
            }
            else
            {
                Log.LogWarning("[模式选择] 客机没收到主机的模式包，先停在选模式页（主机切模式时会自动跟随）");
            }

            // 关键：切到比赛设置之后还要【真的开始】。
            //
            // 之前只做了 Prepare（推菜单），然后就停在那儿了 ——
            // 主机那边点开始进了游戏，客机永远卡在比赛设置界面。
            // 这里补上游戏自己的开局入口（长按 J 走的也是它），
            // 稍等一下让菜单挂载稳定再走。
            // 两边都停在比赛设置，等主机那边真的开打再跟上。
            //
            // 之前用 0.35 秒就 LaunchMatch，结果客机抢跑、直接跳进比赛 ——
            // 主机还在比赛设置界面，客机已经在场上了。
            // 现在放宽到 1.6 秒：主机点开始后走 TransitionIn 需要这点时间，
            // 客机等到那时再走开局入口，两边节奏就对上了。
            // 等主机的关卡序列到达再开局。
            //
            // 之前固定等 1.6 秒，但关卡序列是另一个包、可能更晚到 ——
            // 客机就会先用本地列表加载一张自己的地图，闪一下，收到序列后才切到主机的，
            // 表现为"进游戏先闪一张别的地图"。
            Log.LogInfo("[快速开局] 客机已进比赛设置，等主机的关卡信息");

            // 等「本回合关卡路径」或「关卡序列」任一到达。
            //
            // 以前只等关卡序列、上限 6 秒 —— 实测不够，而且差得很临界：
            //   主机 125.15s 开赛 → 132.36s 才过渡进 TransitionIn，
            //   关卡序列/路径是在这 7 秒中间才发出来的。
            //   客机等到 6 秒超时，正好赶在包到达之前，于是用本地列表随机一张图开局，
            //   之后收到 LevelPath 再 rematch 重载 —— 就是"先闪一张别的地图再回到正确的那张"。
            //
            // 所以这里做两件事：
            //   1) 不再赌"列表顺序"，直接等主机的本回合关卡路径（PendingLevelPathStamp 变化），
            //      拿到它就能在 LoadNewLevel 里锁定那张图，连列表对不对都不用赌；
            //   2) 上限放宽到 20 秒，覆盖主机那段准备时间。

            float waited = 0f;
            const float maxWait = 20f;
            bool gotLevel = false;
            string gotPath = null;
            while (waited < maxWait)
            {
                if (Session == null)
                {
                    break;
                }

                if (token != _launchToken)
                {
                    Log.LogInfo("[快速开局] 开局请求已作废（被新的请求取代），放弃这次");
                    yield break;
                }

                var uiNow = Singleton<UIManager>.Instance;
                var curNow = uiNow != null ? uiNow.GetCurrentMenu() : null;
                if (curNow == null ||
                    (curNow.MenuID != UIMenuBase.MenuType.MatchSettings &&
                     curNow.MenuID != UIMenuBase.MenuType.Lobby))
                {
                    Log.LogInfo("[快速开局] 已经不在比赛设置界面，放弃这次开局");
                    yield break;
                }

                // 只认"这一局新到的"包。
                // 以前只看 PendingLevelList 非空 —— 那是上一局残留的，
                // 第二次开局时第一次检查就通过，客机于是直接进了地图（主机还在设置界面）。
                if (Session.PendingLevelPathStamp > Session.LoadingRound &&
                    !string.IsNullOrEmpty(Session.PendingLevelPath))
                {
                    gotLevel = true;
                    gotPath = Session.PendingLevelPath;
                    break;
                }
                yield return new WaitForSecondsRealtime(0.1f);
                waited += 0.1f;
            }
            if (gotLevel && gotPath != null)
            {
                Log.LogInfo($"[快速开局] 已收到主机本回合关卡（{gotPath}），等了 {waited:F1} 秒");
            }
            else if (gotLevel)
            {
                Log.LogInfo($"[快速开局] 已收到主机关卡序列，等了 {waited:F1} 秒");
            }
            else
            {
                Log.LogWarning(
                    $"[快速开局] 等主机关卡信息超时（{maxWait} 秒），放弃这次开局 —— 等主机真的开赛再跟");
                yield break;
            }

            // 之前这里是 1.6 秒，是为了防止客机"抢跑"（主机还在比赛设置、客机已经进场）。
            // 但关卡序列已经等到了，再等这么久纯属浪费 —— 实测主机能走动一秒客机才进场。
            // 收到序列后只留 0.3 秒让菜单挂稳，两边基本同时开局。
            yield return new WaitForSecondsRealtime(0.3f);

            // 注意这里的判断必须收紧。
            //
            // 以前只看到"自己在 Playing/TransitionIn"就认为"已经在打了"，跳过开局 ——
            // 但主机退出比赛、重新开一把时，客机的 gameState 还停在上一局的 Playing，
            // 于是它也跳过 LaunchMatch，永远卡在比赛设置界面（实测）。
            // 现在要求"确实在打"（Playing 且场上有两个角色）才算数；
            // 并且主机退出时已经会通知客机一起退（ApplyMatchQuit），正常不会走到这里。
            var gmNow = Singleton<GameManager>.Instance;
            if (gmNow != null &&
                gmNow.gameState == GameManager.GameState.Playing &&
                gmNow.players != null && gmNow.players.Count >= 2)
            {
                Log.LogInfo("[快速开局] 客机确实已经在对局中，跳过重复开局");
                yield break;
            }
            Log.LogInfo("[快速开局] 客机走游戏开局入口");
            LaunchMatch();
        }
    }
}
