using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 走原版结算和获胜页按钮。直接调用 StartMatch 会漏掉菜单栈残留。
    internal static class RematchScenario
    {
        private static int _round, _step, _continued, _end, _clicked, _dash, _checked;
        private static float _endAt, _buttonAt;
        private static bool _sent, _swung;
        private static int _overlay;
        internal static bool Clicking { get; private set; }

        internal static void Inject(PlayerInput input, OnlineSession s, float time)
        {
            if (_round < 2 || s.Role != NetRole.Client) return;
            if (ScenarioCheck.AwardTest != "")
            {
                if (time >= 0.7f && time < 0.88f) input.inputMove = -((Vector2)input.player.transform.position).normalized;
                if (time >= 1.1f && !_swung) input.inputAttack = _swung = true;
            }
            if (_sent || time < 2f) return;
            input.inputMove = -((Vector2)input.player.transform.position).normalized;
            input.inputDash = _sent = true;
        }

        internal static void Menu(OnlineSession s, GameManager gm)
        {
            if (_round == 0 || gm.gameState != GameManager.GameState.Menu) return;
            var menu = Singleton<UIManager>.Instance.GetCurrentMenu();
            bool host = s.Role == NetRole.Host;
            if (menu is UIMenuUnlocked unlock)
            {
                bool keep = ScenarioCheck.AwardTest != "" || !ScenarioCheck.SeatRematch && !host && SlotMap.MySlotInHostView == (ScenarioCheck.UnlockQuit ? 1 : 2) && _round == 1;
                if (_overlay != _round)
                {
                    _overlay = _round;
                    Plugin.Log.LogInfo($"[重开解锁] 回合={_round} 留在解锁页={keep}");
                }
                if (!keep && unlock.continueButton.gameObject.activeInHierarchy && unlock.continueButton.interactable)
                    unlock.UIResponse_Close();
                return;
            }
            if (menu is UIMenuRoundEnd scores && host && _continued != _round &&
                scores.continueButton.gameObject.activeInHierarchy && scores.continueButton.interactable)
            {
                _continued = _round;
                Clicking = true;
                try { scores.UIResponse_Continue(); }
                finally { Clicking = false; }
            }
            if (!(menu is UIMenuMatchEnd end)) return;
            if (ScenarioCheck.SeatRematch) VictoryScenario.Check(s, end);
            if (_end != _round)
            {
                _end = _round;
                if (ScenarioCheck.UnlockQuit) Plugin.Instance.StartCoroutine(CheckDisconnect(s));
                _endAt = Time.realtimeSinceStartup;
                _buttonAt = 0;
                int winner = gm.matchWinners.Count == 1 ? gm.matchWinners[0] : -1;
                if (!host && winner >= 0) winner = SlotMap.Unmirror(winner);
                Plugin.Log.LogInfo($"[重开胜利] 回合={_round} 胜者={winner}");
            }
            if (ScenarioCheck.AwardTest == "awardlocal")
            {
                if (!host) AwardScenario.GuestQuit(end);
                if (!host || Time.realtimeSinceStartup - _endAt < 26f) return;
            }
            if (ScenarioCheck.AwardTest != "" && (!host || Time.realtimeSinceStartup - _endAt < 10f)) return;
            if (_clicked == _round || !end.rematchButton.gameObject.activeInHierarchy ||
                !end.rematchButton.interactable || Time.realtimeSinceStartup - _endAt < (host ? 5f : 3f)) return;
            if (_buttonAt == 0) _buttonAt = Time.realtimeSinceStartup;
            if (ScenarioCheck.UnlockQuit)
            {
                if (host && Time.realtimeSinceStartup - _buttonAt >= 3f)
                {
                    _clicked = _round;
                    s.Stop();
                    Plugin.Instance.Sync.ClearAll();
                    Plugin.Instance.ReturnToMainMenu("解锁断线演练");
                }
                return;
            }
            if (host && _round == 2 && Time.realtimeSinceStartup - _buttonAt < 2f) return;
            if (!host && (_round != 2 || SlotMap.MySlotInHostView != 1)) return;
            _clicked = _round;
            Plugin.Log.LogInfo($"[重开点击] 回合={_round} 身份={s.Role}");
            Clicking = true;
            try { end.UIResponse_Rematch(); }
            finally { Clicking = false; }
        }

        private static System.Collections.IEnumerator CheckDisconnect(OnlineSession s)
        {
            while (s.Connected) yield return null;
            yield return new WaitForSecondsRealtime(1f);
            var ui = Singleton<UIManager>.Instance;
            var menu = ui.GetCurrentMenu();
            Plugin.Log.LogInfo($"[解锁断线] 菜单={menu?.MenuID} 解锁={ui.IsOverlayMenu(ui.GetMenu(UIMenuBase.MenuType.Unlocked))} 导航={ui.eventSystem.sendNavigationEvents}");
        }

        internal static void Tick(OnlineSession s, GameManager gm, float t)
        {
            if (!s.WorldReady) return;
            if (_round != s.LoadedRound)
            {
                _round = s.LoadedRound;
                _step = _dash = 0;
                _sent = _swung = false;
            }
            bool host = s.Role == NetRole.Host;
            foreach (var p in gm.players)
                if (p.IsDashing) _dash |= 1 << (host ? p.playerID : SlotMap.Unmirror(p.playerID));
            if (_checked != _round && t >= 3.2f)
            {
                _checked = _round;
                var ui = Singleton<UIManager>.Instance;
                int alive = 0, score = 0;
                foreach (var p in gm.players)
                {
                    if (p.actorState == Actor.ActorState.Alive && p.gameObject.activeInHierarchy && p.character.IsVisible) alive++;
                    score += gm.matchScores[p.playerID].Points;
                }
                var cur = ui.GetCurrentMenu();
                bool old = ui.IsMenu(ui.GetMenu(UIMenuBase.MenuType.MatchEnd)) || ui.IsMenu(ui.GetMenu(UIMenuBase.MenuType.RoundEnd));
                Plugin.Log.LogInfo($"[重开检查] 回合={_round} 人数={alive} 旧菜单={old} 当前={cur?.MenuID.ToString() ?? "无"} 胜者数={gm.matchWinners.Count} 分数={score} 冲刺={_dash} 时间={Time.timeScale:F2}");
                if (old || cur != null) Plugin.Log.LogError("[重开检查] 上局菜单仍在");
            }
            if (ScenarioCheck.AwardTest != "" && _round >= 2 && !AwardScenario.Playing(s, gm, t)) return;
            int limit = ScenarioCheck.SeatRematch ? 4 : 3;
            if (!host || _round >= limit || _step >= gm.players.Count - 1 || t < (ScenarioCheck.SeatRematch ? 5.5f : ScenarioCheck.UnlockQuit ? 10f : 4.3f) + _step * 0.65f) return;
            int winner = _round - 1;
            var victim = gm.players.Find(p => p.playerID == (winner + 1 + _step) % gm.players.Count);
            victim.killer = gm.players.Find(p => p.playerID == winner);
            _step++;
            victim.Die(Actor.DeathType.melee);
        }
    }
}
