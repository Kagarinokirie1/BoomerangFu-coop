using System.Linq;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 只在三端专项演练调用。投掷与冲刺走真实输入，主机摆放静止的目标镖。
    internal static class ActionScenario
    {
        private static bool _thrown, _dash, _prepared, _started;
        private static ushort _target;
        private static int _placed, _last = -1;

        // 可重复制造从发包到接收之间刚好转为公共镖的边界。
        internal static void BeforeCheck(Player player, Disc disc)
        {
            if (!ScenarioCheck.TestPublic || player.playerID != 1 || disc.DiscOwner != player) return;
            player.thrownDiscs.Remove(disc);
            disc.DiscOwner = null;
        }

        internal static void Inject(PlayerInput input, float t, bool frag)
        {
            if (frag && Plugin.Instance.Session.Role == NetRole.Host) return;
            if (frag && SlotMap.MySlotInHostView != 1) return;
            input.inputThrowHeld = t >= 1.6f && t < 2.2f;
            if (t >= 2.2f && !_thrown) input.inputThrow = _thrown = true;
            if (t >= 4f && !_dash) input.inputDash = _dash = true;
        }

        internal static void Tick(OnlineSession s, GameManager gm, float t, string mode)
        {
            if (s.LoadedRound != 1) return;
            bool host = s.Role == NetRole.Host;
            int sec = Mathf.FloorToInt(t);
            if (mode == "floor")
            {
                var level = Singleton<LevelManager>.Instance.level;
                if (host && !_started)
                {
                    _started = true;
                    level.fallingFloorPlaylist.Clear();
                    foreach (var tile in level.allFallingFloors.OrderByDescending(f =>
                        gm.players.Min(p => Vector2.Distance(p.transform.position, f.transform.position))).Take(2))
                        tile.StartFalling();
                }
                if (sec == _last) return;
                _last = sec;
                var tiles = level.allFallingFloors.Where(f => f.fallState != FallingFloor.FallState.Idle)
                    .Select(f => WorldCodec.Key(WorldKey.Path(f.transform)) + "=" + f.fallState).OrderBy(x => x);
                Plugin.Log.LogInfo($"[地板核对] 秒={sec} 总数={level.allFallingFloors.Length} 状态={string.Join(",",tiles)}");
                return;
            }
            if (mode == "teleport")
            {
                // 记下自己的真实目标编号。待目标回手后另发一条新请求，验证主机拒绝时没有副作用。
                if (!host && t < 4f)
                    for (int i = 0; i < s.PeerDiscCount; i++)
                        if (s.PeerDiscs[i].OwnerId == SlotMap.MySlotInHostView) _target = s.PeerDiscs[i].NetId;
                if (!_started && t >= 8f)
                {
                    _started = true;
                    if (host)
                        foreach (var player in gm.players) gm.KillDecoy(player);
                    else if (s.SendClientTeleport(_target))
                        Plugin.Log.LogInfo($"[失效目标核对] 再次请求已回手的镖={_target}");
                }
                if (!host && sec == 11 && _last != sec)
                    Plugin.Log.LogInfo($"[失效目标核对] 待确认={s.PendingConfirmations}");
            }
            if (host && !_prepared && t > 0.5f)
            {
                _prepared = true;
                if (mode == "edge" && Patches.MatchLaunchGuardPatch.Busy(gm))
                {
                    // 演练延迟按钮在开局后才到达。保护应拦在过渡动画和创建玩家之前。
                    var ui = Singleton<UIManager>.Instance;
                    ui.StartCoroutine(ui.WaitForMatchStartThenClose());
                }
                foreach (var p in gm.players)
                {
                    p.ClearPowerups();
                    p.StartPowerup(PowerupType.TeleportDisc);
                    p.StartPowerup(PowerupType.Decoy);
                    if (mode == "edge" && p.playerID == 2) p.StartPowerup(PowerupType.ExplosiveDisc);
                }
            }
            if (host && t >= 2f && t < 3.9f)
            {
                foreach (var p in gm.players)
                {
                    var disc = p.thrownDiscs.FirstOrDefault();
                    if (disc == null) continue;
                    int bit = 1 << p.playerID;
                    var dest = (Vector2)p.transform.position - ((Vector2)p.transform.position).normalized * 6f;
                    if (mode == "frag")
                    {
                        dest = gm.players.Find(x => x.playerID == 2).transform.position;
                        disc.GetComponent<Collider2D>().enabled = false;
                    }
                    disc.transform.position = new Vector3(dest.x,dest.y,disc.transform.position.z);
                    var body = disc.GetComponent<Rigidbody2D>();
                    if (body != null) body.position = dest;
                    disc.GetComponent<InterpolatedTransform>()?.ForgetPreviousTransforms();
                    if (mode == "edge" && disc.grenadeInstance != null)
                        disc.grenadeInstance.explosiveTimer = 2f;
                    disc.velocity = Vector2.zero;
                    disc.movement = Projectile.Movement.Free;
                    Physics2D.SyncTransforms();
                    if ((_placed & bit) == 0)
                        Plugin.Log.LogInfo($"[瞬移摆位] 槽={p.playerID} 目标={dest} 危险={p.IsPositionOverHazard(dest)}");
                    _placed |= bit;
                }
            }
            if (_last == sec) return;
            _last = sec;
            foreach (var p in gm.players)
            {
                int id = host ? p.playerID : SlotMap.Unmirror(p.playerID);
                var copies = gm.activeDecoys.Where(d => d != null && d.owner == p &&
                    d.gameObject.activeInHierarchy && d.character != null && d.character.IsVisible).ToArray();
                int moving = copies.Count(d => d.character.anim.GetFloat("MoveSpeed") > 0.01f);
                Plugin.Log.LogInfo($"[瞬移核对] 秒={sec} 槽={id} 位置={(Vector2)p.transform.position} 手中={p.HasDiscs} 状态={p.actorState} 分身={copies.Length} 移动={moving} 次数={p.metadata.Teleports} 得分={gm.matchScores[p.playerID].Total}");
            }
        }
    }
}