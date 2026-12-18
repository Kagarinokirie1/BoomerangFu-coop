using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 只在三人组队专项使用。按房主槽安排站位和输入，选队、攻击、救援和判分均走游戏流程。
    internal static class TeamScenario
    {
        private static bool Kills => ScenarioCheck.TeamKills;
        // 击杀局先让蓝队拿到一分，次局误杀才会真实扣分。
        private static bool Special => _round == (Kills ? 2 : 1);
        private static int _round, _step, _attack, _bucket, _menu, _continued;
        private static float _menuAt, _entered;
        private static bool _picked, _finished;
        internal static bool Continuing { get; private set; }
        private static byte Pick(int slot) => (byte)(slot == 0 || Kills && slot == 2 ? 2 : 1);
        private static int View(OnlineSession s) => s.Role == NetRole.Host ? 0 : SlotMap.MySlotInHostView;

        internal static void Configure(OnlineSession s)
        {
            var sm = Singleton<SettingsManager>.Instance;
            sm.MatchSettings.victoryConditionTeamUp = Kills ? VictoryCondition.Kills : VictoryCondition.Survival;
            sm.MatchSettings.teamRevives = !Kills;
            sm.MatchSettings.friendlyFire = Kills;
            sm.matchScoreGoal = 2;
            s.SetHostTeam(Pick(0));
        }

        internal static bool Ready(OnlineSession s) =>
            s.Teams[0] == Pick(0) && s.Teams[1] == Pick(1) && s.Teams[2] == Pick(2);

        internal static void Inject(PlayerInput input, OnlineSession s, float t)
        {
            if (s.LoadedRound != _round || _round == 0) return;
            int slot = View(s);
            int move = !Special ? 1 : t >= 17f && !Kills ? 3 : t >= 7f ? 2 : 1;
            float at = move == 3 ? 17.8f : move == 2 ? 7.8f : 4.8f;
            int who = !Special ? 2 : Kills ? (move == 1 ? 2 : 1) : (move == 1 ? 1 : move == 2 ? 0 : 2);
            if (slot != who || _attack == move || t < at) return;
            input.inputMove = Vector2.right;
            input.inputAttack = true;
            _attack = move;
            Plugin.Log.LogInfo($"[组队出刀] 回合={_round} 槽={slot} 步={move}");
        }

        private static void Face(Player[] players, int attacker, int target)
        {
            int spare = 3 - attacker - target;
            if (players[spare].actorState == Actor.ActorState.Alive)
                ScenarioCheck.Place(players[spare], new Vector2(15f, 15f));
            ScenarioCheck.Place(players[attacker], new Vector2(-15f, -15f));
            ScenarioCheck.Place(players[target], new Vector2(-13.4f, -15f));
            Physics2D.SyncTransforms();
        }

        internal static void Tick(OnlineSession s, GameManager gm, float t)
        {
            if (!s.WorldReady) return;
            var sm = Singleton<SettingsManager>.Instance;
            int view = View(s);
            if (_round != s.LoadedRound)
            {
                _round = s.LoadedRound;
                _entered = 0;
                _step = _attack = 0;
                _bucket = -1;
                Plugin.Log.LogInfo($"[组队开局] 回合={_round} 观察={view} 胜利={sm.GetVictoryCondition} 友伤={sm.MatchSettings.friendlyFire} 救援={sm.MatchSettings.teamRevives} 目标={sm.matchScoreGoal} 队表={s.Teams[0]}{s.Teams[1]}{s.Teams[2]}");
            }
            if (_bucket == (int)(t * 4)) return;
            _bucket = (int)(t * 4);
            var players = new Player[3];
            foreach (var p in gm.players) players[view == 0 ? p.playerID : SlotMap.Unmirror(p.playerID)] = p;
            if (view == 0)
            {
                if (_step == 0 && t >= 4f)
                {
                    if (!Special) Face(players, 2, Kills ? 1 : 0);
                    else if (Kills) Face(players, 2, 0);
                    else Face(players, 1, 2);
                    _step++;
                }
                if (Special && _step == 1 && t >= 7f)
                {
                    Face(players, Kills ? 1 : 0, 2);
                    _step++;
                }
                // 倒地动画结束后才开放救援。等碰撞体启用并真正积累进度再离开。
                if (_round == 1 && !Kills && _step == 2 && t >= 11f &&
                    players[2].actorState == Actor.ActorState.Dead && players[2].deathCollider.enabled)
                {
                    ScenarioCheck.Place(players[0], new Vector2(15f, 15f));
                    ScenarioCheck.Place(players[1], players[2].deathCollider.transform.position);
                    Physics2D.SyncTransforms();
                    _step++;
                }
                if (_step == 3 && players[2].reviveTimer >= Actor.reviveDuration * 0.4f)
                {
                    ScenarioCheck.Place(players[1], new Vector2(0f, -15f));
                    _step++;
                }
                if (_step == 4 && t >= 13f && players[2].reviveTimer <= 0f)
                {
                    ScenarioCheck.Place(players[1], players[2].deathCollider.transform.position);
                    Physics2D.SyncTransforms();
                    _step++;
                }
                if (_step == 5 && t >= 17f && players[2].actorState == Actor.ActorState.Alive)
                {
                    Face(players, 2, 0);
                    _step++;
                }
            }
            var red = gm.matchScores[1];
            var blue = gm.matchScores[2];
            string states = "";
            foreach (var p in players)
            {
                var circle = p.transform.Find("DeathCollider/UIRevive/Time").GetComponent<UnityEngine.UI.Image>();
                bool shown = circle.transform.parent.GetComponent<Animator>().GetBool("IsVisible");
                states += $" {p.team}/{p.actorState}/{p.character.IsVisible}/{(shown ? circle.fillAmount : 0):F2}/{p.IsAttacking}/{p.IsShielded}";
            }
            Plugin.Log.LogInfo($"[组队采样] 回合={_round} 秒={(int)t} 观察={view} 人员={states} 红={red.Points}/{red.TeamKills} 蓝={blue.Points}/{blue.TeamKills}");
        }

        internal static int Lit(UIScoreRow row)
        {
            if (!row.gameObject.activeInHierarchy || row.canvasGroup.alpha <= 0f) return -1;
            int count = 0;
            foreach (var point in row.outline.GetComponentsInChildren<UIScorePoint>())
                if (point.image && point.image.enabled && point.image.sprite == point.pointSprite &&
                    point.image.color == point.activeColor) count++;
            return count;
        }

        internal static void Menu(OnlineSession s, GameManager gm)
        {
            bool host = s.Role == NetRole.Host;
            if (!host && !_picked && s.HasMatchMode && s.MatchMode == QuickMatch.ModeTeamUp && View(s) > 0)
            {
                _picked = true;
                // 模拟快速切换阵营，最终选择必须覆盖先前的队表。
                s.SendMyTeam((byte)(3 - Pick(View(s))));
                s.SendMyTeam(Pick(View(s)));
            }
            if (_round == 0 || _finished || gm.gameState == GameManager.GameState.Playing) return;
            var current = Singleton<UIManager>.Instance?.GetCurrentMenu();
            int winner = gm.matchWinners.Count == 1 ? gm.matchWinners[0] : -1;
            if (current is UIMenuMatchEnd end)
            {
                Plugin.Log.LogInfo($"[组队完赛] 回合={_round} 胜队={winner} 标题={end.matchEndTitle.text}");
                _finished = true;
                return;
            }
            if (!(current is UIMenuRoundEnd menu)) return;
            if (_entered == 0) _entered = Time.realtimeSinceStartup;
            if (!menu.continueButton || !menu.continueButton.gameObject.activeInHierarchy)
            {
                if (Time.realtimeSinceStartup - _entered > 14f)
                {
                    _entered = float.PositiveInfinity;
                    Plugin.Log.LogError($"[组队演练] 结算未完成 回合={_round} 红={menu.uiScoreRows[0].rowScore.Total} 蓝={menu.uiScoreRows[1].rowScore.Total}");
                }
                return;
            }
            if (_menu != _round)
            {
                _menu = _round;
                _menuAt = Time.realtimeSinceStartup;
                var red = gm.matchScores[1];
                var blue = gm.matchScores[2];
                var rows = menu.uiScoreRows;
                Plugin.Log.LogInfo($"[组队结算] 回合={_round} 胜队={winner} 红={red.Points}/{red.TeamKills} 蓝={blue.Points}/{blue.TeamKills} 行={rows[0].RowID}/{rows[1].RowID} 显示={rows[0].rowScore.Total}/{rows[1].rowScore.Total} 亮点={Lit(rows[0])}/{Lit(rows[1])}");
            }
            if (!host || _continued == _round || !menu.continueButton.interactable || Time.realtimeSinceStartup - _menuAt < 2f) return;
            _continued = _round;
            Continuing = true;
            try { menu.UIResponse_Continue(); }
            finally { Continuing = false; }
        }
    }
}
