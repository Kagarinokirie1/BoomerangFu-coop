using System;
using System.Collections;
using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace BoomerangFuOnline.Runtime
{
    public sealed partial class NetSyncBehaviour
    {
        // 同一份已按房间、回合及序号过滤的快照同时驱动本机和代理，避免换手时两人都有圈。
        private void ApplyGoldenState()
        {
            var snapshot = Session.LatestSnapshot;
            if (!Session.WorldReady || snapshot == null) return;
            var gm = Singleton<GameManager>.Instance;
            if (!gm || gm.gameState != GameManager.GameState.Playing ||
                Singleton<SettingsManager>.Instance.matchType != SettingsManager.MatchType.GoldenDisc) return;
            float goal = snapshot.GoldenGoal;
            if (goal > 0f) gm.goldenGoalScore = goal;
            for (int i = 0; i < snapshot.PlayerCount; i++)
            {
                var frame = snapshot.Players[i];
                var p = FindPlayer(gm, SlotMap.Mirror(frame.Id));
                if (!p || !p.character) continue;
                bool held = (frame.Flags & 1) != 0;
                bool thrown = (frame.Ext & 4) != 0;
                var state = held ? Player.HoldingGoldenDisc.IsHolding :
                    thrown ? Player.HoldingGoldenDisc.IsThrown :
                    (frame.Ext & 128) != 0 ? Player.HoldingGoldenDisc.IsDropped : Player.HoldingGoldenDisc.No;
                var hand = Session.DiscHands[frame.Id];
                if (hand.Seq != 0)
                {
                    state = (Player.HoldingGoldenDisc)hand.Golden;
                    // 本机预测只扣手里数量，金镖进入飞行和停表必须同时由房主确认。
                    frame.GoldenTime = hand.GoldenTime;
                    held = state == Player.HoldingGoldenDisc.IsHolding;
                    thrown = state == Player.HoldingGoldenDisc.IsThrown;
                }
                if (p.HasGoldenDisc != state) p.HasGoldenDisc = state;
                if (p.character.IsHoldingGoldenDisc != held) p.character.IsHoldingGoldenDisc = held;
                if (goal <= 0f) continue;

                // setter 会扣 5%，原版 Update 也会在断流时自行累加。最后按房主写回，保留原版音效。
                p.goldenHoldTime = frame.GoldenTime;
                if (!_goldenClockCache.TryGetValue(p.playerID, out var clock) || !clock ||
                    !clock.transform.IsChildOf(p.transform))
                {
                    clock = p.transform.Find("UIGoldenTimer/Time")?.GetComponent<Image>();
                    _goldenClockCache[p.playerID] = clock;
                }
                if (!clock) continue;
                clock.fillAmount = frame.GoldenTime / goal;
                // 漏掉拾取直接收到飞行态时，原版 IsThrown 不会主动点亮计时圈。
                var canvas = clock.transform.parent.GetComponent<Canvas>();
                bool visible = held || thrown;
                if (canvas && canvas.enabled != visible)
                {
                    canvas.enabled = visible;
                    canvas.GetComponent<Animator>()?.SetBool("IsVisible", visible);
                }
            }
        }

        private bool PlayGoldenVictory(GameManager gm)
        {
            var winner = FindPlayer(gm, SlotMap.Mirror(Session.GoldenWinner));
            if (!winner) return false;
            // 可靠比分已含本次得分。只复现 AddGoldenDiscPoint 后半段，避免客机再加一分。
            if (Session.GoldenMatchWon && !gm.matchWinners.Contains(winner.playerID))
                gm.matchWinners.Add(winner.playerID);
            try
            {
                var end = AccessTools.Method(typeof(GameManager), "EndGoldenDiscRound");
                gm.StartCoroutine((IEnumerator)end.Invoke(gm, new object[] { winner }));
                winner.WinMatch();
                Plugin.Log.LogInfo($"[金镖胜利] 回合={Session.LoadedRound} 得分槽={Session.GoldenWinner} 整场={Session.GoldenMatchWon}");
                return true;
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("[金镖胜利] 专用结算异常，改用普通结算 " + ex.Message);
                return false;
            }
        }
    }
}
