using System.Collections.Generic;
using System.IO;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 仅供三端本机演练。正式对局既不改模式，也不摆位或授予技能。
    internal static class ScenarioCheck
    {
        private static int _surveyFrom = 1;
        internal static int SkirmishSeed { get; private set; }
        private static readonly string Mode = ReadMode();
        internal static bool SeatRematch => Patches.SilentTestPatch.Enabled && Mode == "seatrematch";
        internal static bool SeatTeam => Patches.SilentTestPatch.Enabled && Mode == "seatteam";
        internal static bool GoldVisual => Patches.SilentTestPatch.Enabled && Mode == "goldvisual";
        internal static bool Seats => GoldVisual || SeatTeam || SeatRematch || Patches.SilentTestPatch.Enabled && Mode == "seats";
        internal static bool Active => Mode != "";
        internal static bool Clash => Patches.SilentTestPatch.Enabled && Mode == "clash";
        internal static bool Keys => Mode == "keys";
        internal static bool Team => Mode == "team" || TeamKills;
        internal static bool TeamKills => Mode == "teamkills";
        internal static bool HideCatch => Mode == "hidecatch";
        internal static bool HideTime => Mode == "hidetime";
        internal static bool HideThrow => Mode == "hidethrow";
        internal static bool HidePlay => Mode == "hideplay" || HideCatch || HideTime || HideThrow;
        private static bool Rules => Mode == "rules";
        private static bool Homing => Mode == "homing" || Mode == "homingoff";
        internal static bool UnlockQuit => Mode == "unlockquit";
        internal static readonly string AwardTest = Patches.SilentTestPatch.Enabled && Mode.StartsWith("award") ? Mode : "";
        internal static bool Rematch => SeatRematch || Mode == "rematch" || UnlockQuit || AwardTest != "";
        internal static bool Late => Mode == "late";
        internal static bool GoldPaths => Mode == "goldpaths";
        internal static bool GoldLoss => Mode == "goldloss" || GoldPaths;
        internal static bool Water => Mode == "goldwater";
        internal static bool Golden => Mode == "golden";
        internal static bool TestTemplate => Mode == "replicas" && _start != 0;
        internal static bool Survey => Mode == "survey" || Mode == "machinery";
        internal static bool TestSpawn => Mode == "machinery" || Mode == "guard" || Mode == "dual" || Mode == "revive";
        internal static bool TestRoller => Mode == "roller";
        internal static bool TestRoute => Mode == "roam" || Mode == "outage";
        internal static bool TestPublic => Mode == "edge";
        internal static bool Skirmish => Mode == "skirmish";
        internal static bool Rescue => Mode == "rescue";
        internal static bool TestVoyage => Mode == "voyage" || Skirmish || Rescue;
        internal static bool TestLives => Mode == "revive";
        private static bool Combat => Mode == "combat" || TestLives;
        private static readonly System.Reflection.FieldInfo Timer =
            HarmonyLib.AccessTools.Field(typeof(Player), "powerupTimer");
        private static float _start, _next;
        private static int _step;
        private static bool _attacked, _dashed, _reviveChecked;

        internal static void Inject(PlayerInput input)
        {
            if (Mode == "" || input == null || input.player == null) return;
            var s = Plugin.Instance?.Session;
            if (s == null || !s.Connected || !s.IsLocal(input.player.playerID)) return;
            var gm = Singleton<GameManager>.Instance;
            if (gm == null || gm.gameState != GameManager.GameState.Playing &&
                gm.gameState != GameManager.GameState.TransitionIn) return;
            // 三开窗口可能共用键盘。只在场景演练时隔离外部按键，仍走正常玩家动作与网络输入。
            input.inputMove = Vector2.zero;
            input.inputThrow = input.inputThrowHeld = input.inputWave = false;
            input.inputDash = input.inputAttack = false;
            if (_start == 0) return;
            if (GoldVisual) return;
            if (Seats) { SeatScenario.Inject(input, Time.realtimeSinceStartup - _start); return; }
            if (Keys) { KeyScenario.Inject(s, input, Time.realtimeSinceStartup - _start); return; }
            if (Mode == "walk") { WalkScenario.Inject(s, input, Time.realtimeSinceStartup - _start); return; }
            if (Homing) { HomingScenario.Inject(input, Time.realtimeSinceStartup - _start); return; }
            if (Rules) { RuleScenario.Inject(input, Time.realtimeSinceStartup - _start); return; }
            if (HidePlay) { HideScenario.Inject(input, gm, Time.realtimeSinceStartup - _start); return; }
            if (Team) { TeamScenario.Inject(input, s, Time.realtimeSinceStartup - _start); return; }
            if (Rematch) { RematchScenario.Inject(input, s, Time.realtimeSinceStartup - _start); return; }
            if (GoldPaths) return;
            if (Late || Water || GoldLoss) { FeedbackScenario.Inject(input, s, Time.realtimeSinceStartup - _start, Water || GoldLoss); return; }
            if (Golden) { GoldenScenario.Inject(input, s, Time.realtimeSinceStartup - _start); return; }
            if (Mode == "outage") { RouteScenario.MoveAfterRecovery(input, s, Time.realtimeSinceStartup - _start); return; }
            if (Mode == "elements") { ElementScenario.Inject(input, s, Time.realtimeSinceStartup - _start); return; }
            if (Mode == "dual") { DualScenario.Inject(input, s, Time.realtimeSinceStartup - _start); return; }
            if (TestVoyage || Mode == "combo")
            {
                float elapsed = Time.realtimeSinceStartup - _start;
                if (Skirmish) SkirmishScenario.Inject(input, elapsed);
                else if (TestVoyage) VoyageScenario.Inject(input, elapsed);
                else CombinationScenario.Inject(input, elapsed);
                return;
            }
            if (Mode == "teleport" || Mode == "edge" || Mode == "frag")
            {
                ActionScenario.Inject(input, Time.realtimeSinceStartup - _start, Mode == "frag");
                return;
            }
            if (Mode == "recall")
            {
                RecallScenario.Inject(input, Time.realtimeSinceStartup - _start);
                return;
            }
            if (Mode == "replicas")
            {
                if (!_dashed && Time.realtimeSinceStartup - _start >= 3f && s.PendingLevelPathStamp == 1)
                {
                    input.inputMove = -((Vector2)input.player.transform.position).normalized;
                    input.inputDash = _dashed = true;
                }
                return;
            }
            if (s.Role != NetRole.Client) return;
            float t = Time.realtimeSinceStartup - _start;
            if (Mode == "well")
            {
                int slot = SlotMap.MySlotInHostView;
                float since = t - slot * 2f;
                if (since >= 0.12f && since < 0.72f)
                    input.inputMove = slot == 1 ? Vector2.right : Vector2.left;
                return;
            }
            if (!Combat || SlotMap.MySlotInHostView != 1) return;
            if (!_dashed && t >= 8f)
            {
                input.inputMove = Vector2.up;
                input.inputDash = _dashed = true;
                Plugin.Log.LogInfo("[场景演练] 客机槽1发送冲刺");
            }
            if (!_attacked && t >= 11f)
            {
                input.inputMove = Vector2.right;
                input.inputAttack = _attacked = true;
                Plugin.Log.LogInfo("[场景演练] 客机槽1发送近战");
            }
        }
        private static readonly Dictionary<int, Vector2> Last = new Dictionary<int, Vector2>();
        private static readonly Dictionary<int, string> Effects = new Dictionary<int, string>();

        private static string ReadMode()
        {
            var path = Path.Combine(BepInEx.Paths.ConfigPath, "bfo_scenario.flag");
            string value = File.Exists(path) ? File.ReadAllText(path).Trim() : "";
            if (value.StartsWith("skirmish ") && int.TryParse(value.Substring(9), out int seed) && seed > 0)
            {
                SkirmishSeed = seed;
                return "skirmish";
            }
            if (value.StartsWith("survey ") && int.TryParse(value.Substring(7), out int first) && first >= 1)
            {
                _surveyFrom = first;
                return "survey";
            }
            return value;
        }

        internal static void SelectMode(OnlineSession s)
        {
            if (Mode == "" || s.Role != NetRole.Host) return;
            byte mode = Team || SeatTeam ? QuickMatch.ModeTeamUp : GoldVisual || Golden || Water || GoldLoss ? QuickMatch.ModeGoldenDisc : Mode == "hide" || HidePlay ? QuickMatch.ModeHideAndSeek : QuickMatch.ModeDeathMatch;
            var settings = Singleton<UIManager>.Instance.GetMenu(UIMenuBase.MenuType.MatchSettings) as UIMenuMatchSettings;
            QuickMatch.ApplyMode(settings, mode);
            if (GoldVisual || Golden || Water || GoldLoss)
            {
                var sm = Singleton<SettingsManager>.Instance;
                sm.MatchSettings.victoryConditionGoldenBoomerang = VictoryCondition.Survival;
                sm.matchScoreGoal = 2;
            }
            if (Clash) ClashScenario.Configure();
            if (Rematch) Singleton<SettingsManager>.Instance.matchScoreGoal = 2;
            if (Team) TeamScenario.Configure(s);
            if (Rules || TeamKills) RuleScenario.Configure(Rules);
            if (Homing) Singleton<SettingsManager>.Instance.MatchSettings.homingEnabled = Mode == "homing";
            if (HidePlay) HideScenario.Configure();
            s.SendMatchMode(mode);
        }

        internal static void ChooseMap(LevelManager lm, List<LevelAsset> list)
        {
            if (Mode == "") return;
            if (Survey) { MapSurvey.Choose(list, Mode == "machinery", _surveyFrom); return; }
            if (TestVoyage)
            {
                VoyageScenario.Choose(lm, list);
                return;
            }
            if (TestRoute)
            {
                RouteScenario.ChooseMaps(lm, list);
                return;
            }
            string name = Water ? "LevelCityCanals" : Clash || Rules || Rematch || Late || Golden || GoldLoss || Team ? "LevelCrate" : TestRoller ? "LevelRollerSweep" : Mode == "floor" ? "LevelFalling" : Mode == "teleport" || Mode == "edge" || Mode == "frag" || Combat || Mode == "recall" || Mode == "skills" || Mode == "combo" || Mode == "replicas" || Mode == "dual" || Mode == "guard" || Mode == "elements" ? "LevelCrate" : "LevelCityManholeCircle";
            if (Homing || Seats) name = "LevelCrate";
            if (GoldVisual) name = "LevelRooms";
            if (Mode == "walk" || Keys) name = "LevelMiniIsland";
            var asset = lm.levelAssets.Find(a => a != null && a.path.EndsWith("/" + name + ".unity"));
            if (asset == null) { Plugin.Log.LogError("[场景演练] 缺少地图 " + name); return; }
            list[0] = asset;
            if ((Golden || HidePlay) && list.Count > 1) list[1] = asset;
            if (Rematch && list.Count > 2)
            {
                list[1] = asset;
                list[2] = lm.levelAssets.Find(a => a != null && a.path.EndsWith("/LevelTurnstile.unity"));
            }
            if (Team) for (int i = 1; i < list.Count && i < 4; i++) list[i] = asset;
        }

        internal static void Tick(OnlineSession s)
        {
            if (Mode == "") return;
            var gm = Singleton<GameManager>.Instance;
            if (AwardTest != "" && gm) AwardScenario.Observe(s, gm);
            if (Clash && gm) ClashScenario.Menu(s, gm);
            if (Rematch && gm) RematchScenario.Menu(s, gm);
            if (Team && gm) TeamScenario.Menu(s, gm);
            if (SeatTeam) SeatScenario.PickTeams(s);
            if (HidePlay && gm) HideScenario.Menu(s, gm);
            if (Golden && gm) GoldenScenario.Menu(s, gm);
            if (Survey) MapSurvey.Menu(s, gm);
            if (TestVoyage) VoyageScenario.Menu(s, gm);
            if (gm == null || gm.gameState != GameManager.GameState.Playing || gm.players.Count != (Seats ? SlotMap.PlayerCount : 3))
            {
                _step = 0;
                _attacked = _dashed = false;
                _start = 0;
                Last.Clear();
                Effects.Clear();
                return;
            }
            if (_start == 0)
            {
                if (Rules || TeamKills) RuleScenario.LogRules();
                if (TestVoyage || TestRoller || Mode == "combo") Plugin.Instance.Panel.enabled = false;
                _start = Time.realtimeSinceStartup;
                _next = 2f;
                Plugin.Log.LogInfo($"[场景演练] 开始={Mode} 模式={Singleton<SettingsManager>.Instance.matchType} 组队={Singleton<SettingsManager>.Instance.teamMatch} 胜利={Singleton<SettingsManager>.Instance.GetVictoryCondition} 剩余命数={gm.players[0].numLivesLeft} 井数={Singleton<LevelManager>.Instance.level.allManholes.Length}");
            }
            float t = Time.realtimeSinceStartup - _start;
            if (SeatRematch || Golden) VictoryScenario.Render(gm);
            if (GoldVisual) { DiscSync.ObserveGolden(gm, t); return; }
            if (Seats)
            {
                SeatScenario.Tick(s, gm, t);
                if (SeatRematch) RematchScenario.Tick(s, gm, t);
                return;
            }
            if (Clash) { ClashScenario.Tick(s, gm, t); return; }
            if (Keys) { KeyScenario.Tick(s, t); return; }
            if (Mode == "walk") { WalkScenario.Tick(s, gm, t); return; }
            if (Homing) { HomingScenario.Tick(s, gm, t); return; }
            if (Rules) { RuleScenario.Tick(s, gm, t); return; }
            if (Team) { TeamScenario.Tick(s, gm, t); return; }
            if (HidePlay) { HideScenario.Tick(s, gm, t); return; }
            if (Rematch) { RematchScenario.Tick(s, gm, t); return; }
            if (GoldPaths) { GoldPathScenario.Tick(s, gm, t); return; }
            if (GoldLoss) { GoldLossScenario.Tick(s, gm, t); return; }
            if (Late || Water) { FeedbackScenario.Tick(s, gm, t, Water); return; }
            if (Golden) { GoldenScenario.Tick(s, gm, t); return; }
            if (Mode == "outage") { RouteScenario.Outage(s, gm, t); return; }
            if (Mode == "elements") { ElementScenario.Tick(s, gm, t); return; }
            if (Mode == "guard") { GuardScenario.Tick(s, gm, t); return; }
            if (Mode == "dual") { DualScenario.Tick(s, gm, t); return; }
            if (Survey) { MapSurvey.Tick(s, gm, t); return; }
            if (TestRoller) { RollerScenario.Tick(t); return; }
            foreach (var p in gm.players)
            {
                if (p == null || p.character == null) continue;
                int id = s.Role == NetRole.Host ? p.playerID : SlotMap.Unmirror(p.playerID);
                Vector2 pos = p.transform.position;
                if (Last.TryGetValue(id, out var before) && Vector2.Distance(pos, before) > 1.5f)
                    Plugin.Log.LogInfo($"[位移核对] 秒={t:F2} 槽={id} 距离={Vector2.Distance(pos,before):F2} 从={before} 到={pos} 状态={p.actorState}");
                Last[id] = pos;
                string model = "-";
                if (p.IsDisguised && p.disguises != null)
                    foreach (var d in p.disguises)
                        if (d != null && d.gameObject.activeSelf) model = $"{d.type}/{d.gameObject.transform.localScale}";
                bool timer = Combat && Timer != null && (float)Timer.GetValue(p) > 0f;
                string state = $"技能={(int)p.activePowerup} 盾={p.IsShielded} 冻={p.IsFrozen} 伪装={p.IsDisguised} 冲刺={p.IsDashing} 挥刀={p.IsAttacking} 进井={p.character.anim.GetBool("IsEnteringManhole")} 缩小={p.character.transform.localScale.x < 0.25f} 状态={p.actorState} 颠倒计时={timer} 模型={model}";
                if (!Effects.TryGetValue(id, out string old) || old != state)
                {
                    Effects[id] = state;
                    Plugin.Log.LogInfo($"[视角核对] 秒={t:F2} 槽={id} {state}");
                }
            }
            if (TestVoyage || Mode == "combo")
            {
                if (Skirmish) SkirmishScenario.Tick(s, gm, t);
                if (TestVoyage) VoyageScenario.Tick(s, gm, t);
                else CombinationScenario.Tick(s, gm, t);
                return;
            }
            if (TestLives && t >= 17f && !_reviveChecked)
            {
                var target = gm.players.Find(x => (s.Role == NetRole.Host ? x.playerID : SlotMap.Unmirror(x.playerID)) == 2);
                if (target != null)
                {
                    _reviveChecked = true;
                    Plugin.Log.LogInfo($"[复活核对] 槽=2 状态={target.actorState} 可见={target.character.IsVisible} 位置={(Vector2)target.transform.position}");
                }
            }
            if (Mode == "teleport" || Mode == "edge" || Mode == "frag" || Mode == "floor")
            {
                ActionScenario.Tick(s, gm, t, Mode);
                return;
            }
            if (Mode == "roam")
            {
                RouteScenario.Tick(s, gm, t);
                return;
            }
            if (Mode == "recall")
            {
                RecallScenario.Tick(s, gm, t);
                return;
            }
            if (Mode == "replicas")
            {
                ReplicaScenario.Tick(s, gm, t);
                return;
            }
            if (s.Role != NetRole.Host || t < _next || Mode == "hide") return;
            _next = t + 2f;
            var a = gm.players.Find(x => x.playerID == 1);
            var b = gm.players.Find(x => x.playerID == 2);
            if (a == null || b == null) return;
            if (Mode == "well")
            {
                var holes = Singleton<LevelManager>.Instance.level.allManholes;
                if (_step >= 3 || holes.Length < 2) return;
                var p = gm.players.Find(x => x.playerID == (_step + 1) % 3);
                var lid = holes[_step % holes.Length];
                float offset = _step == 0 ? -3f : (_step == 1 ? 3f : 0.2f);
                Place(p, (Vector2)lid.collider.bounds.center + Vector2.right * offset);
                Physics2D.SyncTransforms();
                Plugin.Log.LogInfo($"[场景演练] 秒={t:F2} 井口摆位={p.playerID} 井={lid.transform.position} 碰撞中心={lid.collider.bounds.center} 可入={lid.IsEnterable}");
                if (_step == 2) p.OnTriggerEnter2D(lid.collider);
                _step++;
                return;
            }
            if (Mode == "skills")
            {
                if (_step >= 6) return;
                var masks = new[] { 2 | 4, 32 | 64, 128 | 256, 512 | 1024, 4096 | 8192, 32768 | 65536 };
                foreach (var player in gm.players)
                {
                    player.ClearPowerups();
                    player.activePowerup = (PowerupType)masks[(_step + player.playerID * 2) % masks.Length];
                    player.IsFrozen = _step == player.playerID;
                }
                _step++;
                return;
            }
            if (!Combat) return;
            Plugin.Log.LogInfo($"[场景演练] 秒={t:F2} 步骤={_step}");
            switch (_step++)
            {
                case 0:
                    a.StartPowerup(PowerupType.MoveFaster);
                    b.StartPowerup(PowerupType.MultiDisc);
                    foreach (var p in gm.players) p.StartPowerup(PowerupType.Shield);
                    break;
                case 1:
                    foreach (var p in gm.players) { p.IsShielded = false; p.ClearPowerups(); }
                    break;
                case 2:
                    foreach (var p in gm.players) p.StartPowerup(PowerupType.ReverseInputs);
                    break;
                case 3:
                    // 槽 1 经真实网络发送冲刺。
                    break;
                case 4:
                    foreach (var p in gm.players) p.ClearPowerups();
                    Place(b, (Vector2)a.transform.position + Vector2.right * 1.6f);
                    Physics2D.SyncTransforms();
                    _next = t + 0.6f;
                    break;
                case 5:
                    Vector2 dir = (b.transform.position - a.transform.position).normalized;
                    a.RotateSnapTo(dir);
                    Plugin.Log.LogInfo($"[场景演练] 攻击者={a.playerID} 目标={b.playerID} 距离={Vector2.Distance(a.transform.position,b.transform.position):F2} 等待客机近战");
                    break;
            }
        }

        // 物理步会恢复上次插值坐标，只改 Transform 会让越界或落水的镖立即回到原位。
        internal static void Place(Disc disc, Vector2 pos)
        {
            disc.velocity = Vector2.zero;
            disc.transform.position = new Vector3(pos.x, pos.y, disc.transform.position.z);
            disc.GetComponent<Rigidbody2D>().position = pos;
            disc.interpolatedTransform.ForgetPreviousTransforms();
            Physics2D.SyncTransforms();
        }

        internal static void Place(Player p, Vector2 pos)
        {
            p.transform.position = new Vector3(pos.x, pos.y, p.transform.position.z);
            var rb = p.GetComponent<Rigidbody2D>();
            if (rb != null) rb.position = pos;
            p.velocity = Vector2.zero;
            p.interpolatedTransform?.ForgetPreviousTransforms();
        }
    }
}
