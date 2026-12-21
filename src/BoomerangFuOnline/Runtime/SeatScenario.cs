using System.IO;
using System.Collections.Generic;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 只在隔离桌面批处理演练生效，按控制器写入原版 PlayerInput。
    internal static partial class SeatScenario
    {
        internal static int Total;
        private static int _round;
        private static bool _done;
        private static readonly HashSet<int> Released = new HashSet<int>();
        private static readonly HashSet<int> Dashed = new HashSet<int>();
        private static readonly HashSet<int> Attacked = new HashSet<int>();

        internal static void Setup(OnlineSession session)
        {
            var args = File.ReadAllText(Path.Combine(BepInEx.Paths.ConfigPath, "bfo_seats.flag")).Trim().Split(' ');
            session.SetLocalCount(int.Parse(args[0]));
            Total = int.Parse(args[1]);
            _guestFirst = args.Length > 2 && args[2] == "2";
            _testCpu = args.Length > 2 && (_guestFirst || args[2] == "1") && Patches.SilentTestPatch.Enabled;
        }

        private static bool _picked;
        internal static void PickTeams(OnlineSession s)
        {
            if (_picked || !s.Connected || s.MatchMode != QuickMatch.ModeTeamUp ||
                !(Singleton<UIManager>.Instance?.GetCurrentMenu() is UIMenuMatchSettings)) return;
            _picked = true;
            for (int i = 0; i < SlotMap.MaxSlots; i++)
            {
                if (!s.CanEditSeat(i)) continue;
                byte team = (byte)(1 + (s.FirstSlot + i) % 2);
                if (s.Role == NetRole.Host) s.SetHostTeam(team, i);
                else s.SendMyTeam(team, i);
            }
        }

        internal static bool TeamsReady(OnlineSession s)
        {
            for (int i = 0; i < Total; i++)
                if (s.Teams[i] != 1 + i % 2) return false;
            return true;
        }

        internal static void Inject(PlayerInput input, float t)
        {
            int id = input.player.playerID;
            if (t < 0.6f) return;
            if (t < 0.85f) input.inputMove = new Vector2(id % 2 == 0 ? -1 : 1, 0);
            if (id % 2 == 0)
            {
                if (t >= 1f && t < 2f) input.inputThrowHeld = true;
                if (t >= 2f && Released.Add(id)) input.inputThrow = true;
                if (t >= 3f && t < 4f) input.inputThrowHeld = true;
            }
            else
            {
                if (t >= 1.1f && Dashed.Add(id)) input.inputDash = true;
                if (t >= 1.7f && Attacked.Add(id)) input.inputAttack = true;
            }
        }

        internal static void Tick(OnlineSession s, GameManager gm, float t)
        {
            if (!s.WorldReady) return;
            if (_round != s.LoadedRound)
            {
                _round = s.LoadedRound;
                _done = false;
                Released.Clear();
                Attacked.Clear();
                Dashed.Clear();
                var controllers = new HashSet<int>();
                var inputs = new HashSet<PlayerInput>();
                foreach (var p in gm.players)
                {
                    int id = p.playerID, slot = SlotMap.Unmirror(id);
                    if (ScenarioCheck.SeatTeam && (p.team != 1 + slot % 2 || !Singleton<SettingsManager>.Instance.teamMatch))
                        Plugin.Log.LogError($"[同屏队伍] 槽={slot} 队伍={p.team} 与队表不符");
                    if (!s.IsLocal(id)) continue;
                    var c = p.GetComponent<RewiredController>();
                    if (!c || !c.enabled || !p.playerInput || p.playerType != PlayerType.Human ||
                        !controllers.Add(c.rewiredID) || !inputs.Add(p.playerInput) || SlotMap.Mirror(slot) != id)
                        Plugin.Log.LogError("[同屏检查] 设备或映射重复");
                    Plugin.Log.LogInfo($"[同屏真人] 名单={s.RosterVersion} 槽={slot} 本地={id} Rewired={c.rewiredID} 控制器={c.GetInstanceID()} 输入={p.playerInput.GetInstanceID()} 角色={p.character.characterType} 队伍={p.team}");
                }
                if (inputs.Count != s.LocalCount) Plugin.Log.LogError("[同屏检查] 真人数错误");
            }
            if (_testCpu && t > 0.3f) CheckCpu(s, gm, t);
            if (!_done && t > 5f)
            {
                _done = true;
                if (s.Role == NetRole.Client && s.LatestSnapshot != null)
                    for (int i = 0; i < s.LatestSnapshot.PlayerCount; i++)
                    {
                        var frame = s.LatestSnapshot.Players[i];
                        if (s.Owns(frame.Id)) Plugin.Log.LogInfo($"[同屏确认] 槽={frame.Id} 序号={frame.InputAck}");
                    }
                Plugin.Log.LogInfo($"[同屏完成] 人数={s.LocalCount} 回合={_round} 连接={s.ActivePeerCount} 总人数={gm.players.Count}");
            }
        }
    }
}
