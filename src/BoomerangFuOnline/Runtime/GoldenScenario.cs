using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 只在专项中将角色放到原版生成的金镖上。归属、扣时、计分、复活和结算均由游戏执行。
    internal static class GoldenScenario
    {
        private static int _round, _step, _bucket, _menu, _continued;
        private static float _menuAt;
        private static bool _loss, _throw, _finished;
        private static string _last;
        internal static bool Continuing { get; private set; }

        internal static void Inject(PlayerInput input, OnlineSession s, float t)
        {
            if (s.LoadedRound != 2 || SlotMap.MySlotInHostView != 1 || _throw || t < 4f) return;
            input.inputMove = Vector2.right;
            if (t < 4.6f) input.inputThrowHeld = true;
            else input.inputThrow = _throw = true;
        }

        internal static void Tick(OnlineSession s, GameManager gm, float t)
        {
            if (!s.WorldReady) return;
            if (_round != s.LoadedRound)
            {
                _round = s.LoadedRound;
                _step = 0;
                _bucket = -1;
                _last = "";
                Plugin.Log.LogInfo($"[金镖开局] 回合={_round} 观察槽={SlotMap.MySlotInHostView} 目标={gm.goldenGoalScore:F2} 胜局={Singleton<SettingsManager>.Instance.matchScoreGoal}");
            }
            int view = s.Role == NetRole.Host ? 0 : SlotMap.MySlotInHostView;
            if (view == 2 && !_loss && _round == 1 && t >= 10f)
            {
                _loss = true;
                NetSim.InterruptForTest(3);
                Plugin.Log.LogInfo("[金镖演练] 旁观客机断流三秒");
            }
            Disc gold = null;
            int count = 0;
            foreach (var d in gm.activeDiscs)
                if (d && d.IsGoldenDisc && d.gameObject.activeInHierarchy) { count++; gold = d; }
            string state = "";
            var players = new Player[3];
            foreach (var p in gm.players)
            {
                int slot = view == 0 ? p.playerID : SlotMap.Unmirror(p.playerID);
                players[slot] = p;
                state += $"{slot}{p.HasGoldenDisc}{p.actorState}";
            }
            if (view == 1 && !_loss && _round == 2 && players[1].goldenHoldTime >= gm.goldenGoalScore - 1.2f)
            {
                _loss = true;
                NetSim.InterruptForTest(2);
                Plugin.Log.LogInfo("[金镖演练] 得分客机断流两秒");
            }
            if (view == 0 && _round <= 2)
            {
                int slot = _round == 1 && _step == 2 ? 2 : 1;
                var p = players[slot];
                if ((_step == 0 && t >= 2f || _round == 1 && (_step == 2 && t >= 7f || _step == 4 && t >= 11f)) &&
                    gold && gold.canBePickedUp && p.actorState == Actor.ActorState.Alive)
                {
                    ScenarioCheck.Place(p, gold.transform.position);
                    Physics2D.SyncTransforms();
                    Plugin.Log.LogInfo($"[金镖演练] 回合={_round} 步={_step} 槽={slot} 到达金镖");
                    _step++;
                }
                if (_round == 2 && _step == 1 && t >= 3f && p.HasGoldenDisc == Player.HoldingGoldenDisc.IsHolding)
                {
                    ScenarioCheck.Place(p, new Vector2(-12f, 0f));
                    _step++;
                }
                // 投掷后可能撞箱落地，也可能自动接回。等落地扣时稳定后再走到镖上。
                if (_round == 2 && _step == 2 && t >= 8f && gold && gold.canBePickedUp &&
                    p.HasGoldenDisc == Player.HoldingGoldenDisc.IsDropped)
                {
                    ScenarioCheck.Place(p, gold.transform.position);
                    Physics2D.SyncTransforms();
                    Plugin.Log.LogInfo("[金镖演练] 槽=1 再次拾取落地金镖");
                    _step++;
                }
                if (_round == 1 && (_step == 1 && t >= 5f || _step == 3 && t >= 9f))
                {
                    p = players[_step == 1 ? 1 : 2];
                    if (p.HasGoldenDisc == Player.HoldingGoldenDisc.IsHolding)
                    {
                        p.Die(Actor.DeathType.outofbounds);
                        _step++;
                    }
                }
            }
            if (_bucket == (int)(t * 4) && _last == state) return;
            _bucket = (int)(t * 4);
            _last = state;
            int shadow = DiscSync.GoldenVisible();
            for (int id = 0; id < 3; id++)
            {
                var p = players[id];
                var clock = p.transform.Find("UIGoldenTimer/Time").GetComponent<UnityEngine.UI.Image>();
                var canvas = p.transform.Find("UIGoldenTimer").GetComponent<Canvas>();
                Plugin.Log.LogInfo($"[金镖采样] 回合={_round} 秒={t:F2} 观察={view} 槽={id} 状态={p.actorState} 金镖={p.HasGoldenDisc} 蓄时={p.goldenHoldTime:F3} 目标={gm.goldenGoalScore:F2} 圈={canvas.enabled} 填充={clock.fillAmount:F3} 手持={p.character.IsHoldingGoldenDisc} 真镖={count} 影镖={shadow} 可见={p.character.IsVisible} 位置={p.transform.position.x:F2},{p.transform.position.y:F2}");
            }
        }

        internal static void Menu(OnlineSession s, GameManager gm)
        {
            if (_round == 0 || _finished || gm.gameState == GameManager.GameState.Playing) return;
            var current = Singleton<UIManager>.Instance?.GetCurrentMenu();
            bool host = s.Role == NetRole.Host;
            int winner = gm.matchWinners.Count == 1 ? (host ? gm.matchWinners[0] : SlotMap.Unmirror(gm.matchWinners[0])) : -1;
            if (current is UIMenuMatchEnd end)
            {
                if (!VictoryScenario.Check(s, end)) return;
                Plugin.Log.LogInfo($"[金镖完赛] 回合={_round} 赢家={winner}");
                _finished = true;
                return;
            }
            // 断流恢复时，客机可能在按钮动画结束前收到整场结束。结算页打开时就核对比分。
            if (!(current is UIMenuRoundEnd menu)) return;
            if (host && (!menu.continueButton || !menu.continueButton.gameObject.activeInHierarchy)) return;
            if (_menu != _round)
            {
                _menu = _round;
                _menuAt = Time.realtimeSinceStartup;
                string score = "";
                for (int i = 0; i < 3; i++) score += " " + gm.matchScores[host ? i : SlotMap.Mirror(i)].Points;
                Plugin.Log.LogInfo($"[金镖结算] 回合={_round} 胜者={winner} 比分={score}");
            }
            if (!host || _continued == _round || !menu.continueButton.interactable || Time.realtimeSinceStartup - _menuAt < 2f) return;
            _continued = _round;
            Continuing = true;
            try { menu.UIResponse_Continue(); }
            finally { Continuing = false; }
        }
    }

    internal static partial class DiscSync
    {
        internal static int GoldenVisible()
        {
            int count = 0;
            foreach (var shadow in _shadows.Values)
                if ((shadow.Flags & 2) != 0 && shadow.Go && shadow.Go.activeInHierarchy &&
                    shadow.Main && shadow.Main.enabled) count++;
            return count;
        }
    }
}
