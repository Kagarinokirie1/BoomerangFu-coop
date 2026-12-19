using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 仅在隔离演练下调用原版碰撞入口。前两次 P3 旁观，第三次 P2 旁观。
    internal static class ClashScenario
    {
        private static int _stage, _round, _lines, _menu;
        private static float _min = 1f, _seen, _continueAt;
        internal static bool Continuing;

        internal static void Configure()
        {
            Singleton<SettingsManager>.Instance.matchScoreGoal = 6;
            var lobby = Singleton<UIManager>.Instance.GetMenu(UIMenuBase.MenuType.Lobby) as UIMenuLobby;
            foreach (var c in Singleton<GameManager>.Instance.characters)
                if (c && c.characterType == CharacterType.Coconut) lobby.uiPlayers[0].character = c;
        }

        internal static void Observe(ImpactLine line)
        {
            if (!line.gameObject.activeInHierarchy || !line.name.StartsWith("ImpactLine")) return;
            _lines++;
            _seen = Time.realtimeSinceStartup;
            _min = 1f;
            Plugin.Log.LogInfo($"[拼刀白光] 次={_lines} 坐标={line.transform.position} 角度={line.transform.eulerAngles.z:F1}");
        }

        internal static void Tick(OnlineSession s, GameManager gm, float t)
        {
            if (s.LoadedRound != _round)
            {
                _round = s.LoadedRound;
                _stage = 0;
                bool locked = gm.players.Exists(p => p.character.characterType == CharacterType.Coconut);
                Plugin.Log.LogInfo($"[共同角色核对] 轮={_round} 使用锁定角色={locked} 可选椰子={OnlineSession.Allows(s.CommonCharacters(), (int)CharacterType.Coconut)}");
            }
            if (_seen > 0)
            {
                if (Time.timeScale > 0) _min = Mathf.Min(_min, Time.timeScale);
                if (Time.realtimeSinceStartup - _seen > 1.1f)
                {
                    Plugin.Log.LogInfo($"[拼刀慢放] 次={_lines} 观察={(s.Role == NetRole.Host ? 0 : SlotMap.MySlotInHostView)} 最低={_min:F2} 恢复={Time.timeScale:F2}");
                    _seen = 0;
                }
            }
            if (s.Role != NetRole.Host || !s.WorldReady) return;
            var a = gm.players.Find(p => p.playerID == 0);
            var b = gm.players.Find(p => p.playerID == 1);
            var c = gm.players.Find(p => p.playerID == 2);
            if (_round == 1 && _stage < 3 && t >= 3f + _stage * 2.5f)
            {
                // 房主投镖，第三次改由 P3 格挡。代理的 ThrowDisc 按联机规则会被拦截。
                if (_stage == 2) b = c;
                Vector2 home = a.transform.position;
                Vector2 pos = b.transform.position;
                ScenarioCheck.Place(a, pos + Vector2.right * 2f);
                a.RotateSnapTo(Vector2.left);
                b.RotateSnapTo(Vector2.right);
                Physics2D.SyncTransforms();
                if (_stage++ == 0)
                {
                    a.IsAttacking = b.IsAttacking = true;
                    b.OnMeleeColliderTriggered(a.meleeCollider);
                    a.IsAttacking = b.IsAttacking = false;
                }
                else
                {
                    a.aimPower = _stage == 2 ? 1f : 0.3f;
                    a.ThrowDisc();
                    var disc = gm.activeDiscs.Find(x => x && x.DiscOwner == a);
                    if (!disc) { Plugin.Log.LogError("[拼刀] 缺少投出的镖"); return; }
                    b.IsAttacking = true;
                    b.OnMeleeColliderTriggered(disc.GetComponent<CircleCollider2D>());
                    b.IsAttacking = false;
                    // 立即回池，避免 Vanish 的延迟期间继续命中测试角色。
                    disc.GetPickedUp();
                    a.HasDiscs = 1;
                    a.attacksLeft = 1;
                }
                ScenarioCheck.Place(a, home);
                ScenarioCheck.Place(b, pos);
                Physics2D.SyncTransforms();
            }
            if (_round == 1 && _stage == 3 && t > 11f) { _stage++; c.killer = b; c.Die(Actor.DeathType.melee); }
            if (_round == 1 && _stage == 4 && t > 12f) { _stage++; a.killer = b; a.Die(Actor.DeathType.melee); }
            if (_round == 2 && _stage == 0 && t > 4f) { _stage++; b.killer = b; b.Die(Actor.DeathType.explosion); }
            if (_round == 2 && _stage == 1 && t > 5f) { _stage++; c.killer = a; c.Die(Actor.DeathType.melee); }
        }

        internal static void Menu(OnlineSession s, GameManager gm)
        {
            if (_round == 0 || gm.gameState != GameManager.GameState.Menu ||
                !(Singleton<UIManager>.Instance.GetCurrentMenu() is UIMenuRoundEnd menu) ||
                !menu.continueButton.gameObject.activeInHierarchy || !menu.continueButton.interactable) return;
            if (_menu != _round)
            {
                _menu = _round;
                _continueAt = Time.realtimeSinceStartup + 2f;
                var rows = menu.uiScoreRows;
                Plugin.Log.LogInfo($"[拼刀结算] 轮={_round} 白光={_lines} 亮点={TeamScenario.Lit(rows[0])}/{TeamScenario.Lit(rows[1])}/{TeamScenario.Lit(rows[2])}");
            }
            if (_round != 1 || s.Role != NetRole.Host || Time.realtimeSinceStartup < _continueAt) return;
            _continueAt = float.PositiveInfinity;
            Continuing = true;
            try { menu.UIResponse_Continue(); }
            finally { Continuing = false; }
        }
    }
}
