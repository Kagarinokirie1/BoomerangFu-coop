using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 三人专项。只安排站位和追捕者的输入，等待原版耗尽次数、揭晓和计分。
    internal static class HideScenario
    {
        private static int _round, _first = -1, _attack, _placed, _menu, _continued;
        private static float _sample, _menuAt;
        private static bool _finished, _airborne;
        internal static bool Continuing { get; private set; }

        internal static void Configure()
        {
            var sm = Singleton<SettingsManager>.Instance;
            sm.MatchSettings.hideAndSeekAttempts = ScenarioCheck.HideTime ? HideAndSeekAttempts.Normal :
                ScenarioCheck.HideCatch ? HideAndSeekAttempts.Unlimited : HideAndSeekAttempts.Few;
            sm.MatchSettings.hideAndSeekHideTime = ScenarioCheck.HideTime ? HideAndSeekHideTime.Long :
                ScenarioCheck.HideCatch ? HideAndSeekHideTime.Short : HideAndSeekHideTime.Medium;
            sm.MatchSettings.hideAndSeekTimeLimit = HideAndSeekTimeLimit.Short;
            sm.matchScoreGoal = ScenarioCheck.HideTime ? 1 : 2;
        }

        private static int Slot(OnlineSession s, int id) => s.Role == NetRole.Host ? id : SlotMap.Unmirror(id);

        internal static void Inject(PlayerInput input, GameManager gm, float t)
        {
            if (ScenarioCheck.HideTime || gm.gameState != GameManager.GameState.Playing || !gm.IsInSeekingPhase ||
                !input.player.IsSeeker || _attack >= (ScenarioCheck.HideCatch ? 2 : 5) || t < 2.5f + 1.8f * _attack) return;
            input.inputMove = Vector2.right;
            if (ScenarioCheck.HideThrow && _attack == 4)
            {
                input.inputMove = Vector2.down;
                if (t < 10.3f) { input.inputThrowHeld = true; return; }
                input.inputThrow = true;
                _attack++;
                Plugin.Log.LogInfo($"[捉人投镖] 回合={_round} 次序={_attack}");
                return;
            }
            input.inputAttack = true;
            _attack++;
            Plugin.Log.LogInfo($"[捉人出刀] 回合={_round} 次序={_attack}");
        }

        internal static void Tick(OnlineSession s, GameManager gm, float t)
        {
            if (!s.WorldReady) return;
            var sm = Singleton<SettingsManager>.Instance;
            var seeker = gm.GetSeeker();
            if (!seeker) return;
            int slot = Slot(s, seeker.playerID);
            if (_round != s.LoadedRound)
            {
                _round = s.LoadedRound;
                _placed = _attack = 0;
                _airborne = false;
                if (_first < 0) _first = slot;
                var ms = sm.MatchSettings;
                Plugin.Log.LogInfo($"[捉人开局] 回合={_round} 观察={Slot(s,s.LocalPlayerId)} 追捕={slot} 躲藏={ms.hideAndSeekHideTime} 搜索={ms.hideAndSeekTimeLimit} 次数={ms.hideAndSeekAttempts} 目标={sm.matchScoreGoal}");
            }
            if (ScenarioCheck.HideThrow && !_airborne && s.Role == NetRole.Host &&
                gm.IsInSeekingPhase && seeker.seekAttemptsRemaining == 0)
            {
                foreach (var d in gm.activeDiscs)
                {
                    if (!d || d.DiscOwner != seeker || (uint)d.movement > 2) continue;
                    _airborne = true;
                    Plugin.Log.LogInfo($"[末镖在空中] 回合={_round} 追捕={slot} 剩余=0 状态={d.movement}");
                    break;
                }
            }
            if (Time.realtimeSinceStartup < _sample) return;
            _sample = Time.realtimeSinceStartup + 0.2f;
            string phase = gm.IsInHidingPhase ? "藏" : gm.IsInSeekingPhase ? "找" : "揭晓";
            if (ScenarioCheck.HideThrow && s.Role == NetRole.Host && gm.IsInSeekingPhase && _placed == 2 && t >= 9f)
            {
                // 最后一镖对空投掷，避免误中幸存者使全抓结算盖过次数耗尽。
                foreach (var p in gm.players)
                    if (p.actorState == Actor.ActorState.Alive)
                        ScenarioCheck.Place(p, p == seeker ? new Vector2(-19, -10) : new Vector2(19, p.playerID == (slot+1)%3 ? 10 : 12));
                Physics2D.SyncTransforms();
                _placed++;
            }
            if (!ScenarioCheck.HideTime && s.Role == NetRole.Host && gm.IsInSeekingPhase && t >= 1.5f + 1.8f * _placed && _placed < 2)
            {
                int target = ScenarioCheck.HideCatch ? (slot + 1 + _placed) % 3 : _round == 2 && _placed == 0 ? _first : -1;
                foreach (var p in gm.players)
                {
                    if (p.actorState != Actor.ActorState.Alive) continue;
                    var pos = p == seeker ? new Vector2(-19, -10) : p.playerID == target
                        ? new Vector2(-17.4f, -10) : new Vector2(19, p.playerID == (slot+1)%3 ? -10 : 12);
                    ScenarioCheck.Place(p, pos);
                }
                Physics2D.SyncTransforms();
                _placed++;
            }
            if (ScenarioCheck.HideThrow && gm.IsInSeekingPhase && t >= 14f && seeker.seekAttemptsRemaining > 0)
            {
                Plugin.Log.LogError($"[捉人投镖] 末次未扣 回合={_round} 追捕={slot} 剩余={seeker.seekAttemptsRemaining}");
                return;
            }
            var bar = gm.seekAttemptBar;
            int follow = bar && bar.player ? Slot(s, bar.player.playerID) : -1;
            string text = bar && bar.gameObject.activeInHierarchy ? bar.text.text : "-";
            var states = new string[3];
            foreach (var p in gm.players)
            {
                string model = "-";
                if (p.IsDisguised && p.disguises != null)
                    foreach (var item in p.disguises)
                        if (item != null && item.gameObject.activeInHierarchy) model = item.type.ToString();
                states[Slot(s,p.playerID)] = $"{p.actorState}/{model}/{p.character.IsVisible}";
            }
            Plugin.Log.LogInfo($"[捉人采样] 回合={_round} 阶段={phase} 秒={(int)t} 追捕={slot} 剩余={seeker.seekAttemptsRemaining} 绑定={follow} 显示={text} 人员={string.Join(" ",states)}");
        }

        internal static void Menu(OnlineSession s, GameManager gm)
        {
            if (_round == 0 || _finished || gm.gameState == GameManager.GameState.Playing) return;
            var current = Singleton<UIManager>.Instance?.GetCurrentMenu();
            if (!(current is UIMenuRoundEnd) && !(current is UIMenuMatchEnd)) return;
            int winners = 0;
            foreach (int id in gm.matchWinners) winners |= 1 << Slot(s,id);
            if (current is UIMenuMatchEnd end)
            {
                Plugin.Log.LogInfo($"[捉人完赛] 回合={_round} 胜者={winners} 标题={end.matchEndTitle.text}");
                _finished = true;
                return;
            }
            var menu = (UIMenuRoundEnd)current;
            if (!menu.continueButton.gameObject.activeInHierarchy) return;
            if (_menu != _round)
            {
                _menu = _round;
                _menuAt = Time.realtimeSinceStartup;
                var scores = new int[3];
                var points = new int[3];
                var lights = new int[3];
                for (int i = 0; i < 3; i++)
                {
                    var row = menu.uiScoreRows[i];
                    int slot = Slot(s,row.RowID);
                    scores[slot] = gm.matchScores[row.RowID].Points;
                    points[slot] = row.rowScore.Total;
                    lights[slot] = TeamScenario.Lit(row);
                }
                Plugin.Log.LogInfo($"[捉人结算] 回合={_round} 胜者={winners} 分数={string.Join("/",scores)} 显示={string.Join("/",points)} 亮点={string.Join("/",lights)}");
            }
            if (s.Role != NetRole.Host || _continued == _round || !menu.continueButton.interactable ||
                Time.realtimeSinceStartup - _menuAt < 2f) return;
            _continued = _round;
            Continuing = true;
            try { menu.UIResponse_Continue(); }
            finally { Continuing = false; }
        }
    }
}
