using System;
using System.Collections.Generic;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    public sealed partial class NetSyncBehaviour
    {
        /// <summary>
        /// 客机本机的护盾按主机快照同步（2.4.94）。
        ///
        /// 客机本地不做伤害判定（ClientIgnoreDamagePatch），所以主机的"这一下把护盾打掉了"
        /// 在客机本机这边完全没有反映 —— 护盾图标一直亮着，下一颗镖打过来本地也不认，
        /// 看起来就是"护盾是个摆设"。这里把主机视角里"代表客机"那个槽的 bit6 抄过来。
        /// </summary>
        private void ApplySelfShield()
        {
            if (Session == null || Session.Role != NetRole.Client)
            {
                return;
            }
            var gm = Singleton<GameManager>.Instance;
            if (gm == null)
            {
                return;
            }
            var self = FindPlayer(gm, Session.LocalPlayerId);
            if (self == null)
            {
                return;
            }
            if (!SampleRemote(SlotMap.MySlotInHostView, Time.realtimeSinceStartup,
                    out _, out _, out byte flags, out _, out _, out _, out byte ext, out _))
            {
                return;
            }
            ApplyShieldFlash(self, ext);
            bool wantShield = (flags & (1 << 6)) != 0;
            if (self.IsShielded != wantShield)
            {
                self.IsShielded = wantShield;
                Plugin.Log.LogInfo($"[保护罩同步] 本机 #{self.playerID} 护盾={wantShield}（按主机快照）");
            }
        }



        /// <summary>
        /// 2.24.0：玩家现在伪装成第几个子物体（1..N；0 = 没在伪装）。
        /// 原版没有保存这个下标（Player.cs:578-599 里 disguiseIndex 是局部变量），
        /// 只能反查「哪个 disguise 子物体是激活的」—— 这正是 TurnOnDisguise 的唯一副作用。
        /// </summary>
        private static byte DisguiseIndexOf(Player p)
        {
            try
            {
                if (p == null || p.disguises == null)
                {
                    return 0;
                }
                if (!p.IsDisguised)
                {
                    return 0;
                }
                for (int i = 0; i < p.disguises.Length; i++)
                {
                    var d = p.disguises[i];
                    if (d != null && d.gameObject != null && d.gameObject.activeSelf)
                    {
                        return (byte)(i + 1);
                    }
                }
            }
            catch { }
            return 0;
        }

        /// <summary>
        /// 2.24.0：客机按主机给的下标把伪装摆成同一个样子。
        ///
        /// 只做两件事：
        ///   · 0：如果本地还在伪装，IsDisguised = false（setter 会收起子物体、恢复角色可见）；
        ///   · N：先确保 IsDisguised = true（首次会走原版 setter，声音/不可见都照旧），
        ///        再用反射调 TurnOnDisguise(N-1) 强制指定**同一个**子物体。
        /// 随机缩放由 DisguiseScalePatch 用回合种子和主机槽位统一。
        /// </summary>
        private static System.Reflection.MethodInfo _turnOnDisguise;

        private static void ApplyDisguise(Player p, byte want)
        {
            try
            {
                // 记录主机口径（供 ClientProxyNoSelfDisguisePatch 判断「代理能不能自己戴伪装」）
                Patches.ClientProxyDisguiseGuard.HostDisguise[p != null ? p.playerID : -1] = want;
                if (p == null || p.disguises == null)
                {
                    return;
                }
                if (want == 0)
                {
                    if (p.IsDisguised)
                    {
                        p.IsDisguised = false;
                        Plugin.Log.LogInfo($"[伪装同步] #{p.playerID} 取消伪装（主机已收起）");
                    }
                    for (int i = 0; i < p.disguises.Length; i++)
                    {
                        var d = p.disguises[i];
                        if (d != null && d.gameObject != null && d.gameObject.activeSelf)
                        {
                            d.gameObject.SetActive(false);
                        }
                    }
                    return;
                }
                int idx = want - 1;
                if (idx < 0 || idx >= p.disguises.Length)
                {
                    return;
                }
                if (!p.IsDisguised)
                {
                    p.IsDisguised = true;   // 走原版 setter：收起角色、播声音、选一个默认形态
                }
                var cur = p.disguises[idx];
                bool already = cur != null && cur.gameObject != null && cur.gameObject.activeSelf;
                if (already)
                {
                    return;
                }
                if (_turnOnDisguise == null)
                {
                    _turnOnDisguise = typeof(Player).GetMethod("TurnOnDisguise",
                        System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic);
                }
                if (_turnOnDisguise != null)
                {
                    _turnOnDisguise.Invoke(p, new object[] { idx });
                    Plugin.Log.LogInfo($"[伪装同步] #{p.playerID} 伪装形态 → disguises[{idx}]（按主机）");
                }
            }
            catch { }
        }

        // 普通 SpawnIn 也有无敌，但只有破盾需要联机补播。复活由原版 Init(true) 播放。
        private readonly HashSet<Player> _shieldHits = new HashSet<Player>();
        private readonly Dictionary<Player, float> _shieldFlash = new Dictionary<Player, float>();

        internal void RecordShieldHit(Player player)
        {
            if (Session != null && Session.Connected && Session.Role == NetRole.Host && Session.WorldReady)
                _shieldHits.Add(player);
        }

        private bool ShieldFlashActive(Player player)
        {
            if (!player.IsInvulnerable || player.actorState != Actor.ActorState.Alive) _shieldHits.Remove(player);
            return _shieldHits.Contains(player);
        }

        private void ApplyShieldFlash(Player player, byte ext)
        {
            if (!player || !player.character) return;
            bool started = _shieldFlash.TryGetValue(player, out float elapsed);
            if (!started && (ext & 64) == 0) return;
            bool visible = player.actorState == Actor.ActorState.Alive && !player.IsDisguised &&
                !player.isSpawningIn && !player.IsInManhole;
            if ((ext & 64) != 0 && visible && elapsed < 0.85f)
            {
                if (!started)
                    Singleton<ParticleManager>.Instance.PlayPFX(PFXType.ShieldPop, player.transform.position, player.character.Color);
                elapsed = Mathf.Min(0.85f, elapsed + Time.unscaledDeltaTime);
                _shieldFlash[player] = elapsed;
                player.character.IsVisible = Mathf.Round(elapsed * 40f) % 2f == 1f;
            }
            else if (started)
            {
                // 断流时到期也收尾，等标记撤销才允许同一玩家重新开始。
                if ((ext & 64) == 0) _shieldFlash.Remove(player);
                else _shieldFlash[player] = 1f;
                if (visible && elapsed < 1f)
                {
                    player.character.IsVisible = true;
                    player.character.SetMeleeDiscs(player.HasDiscs);
                }
            }
        }

        private void ClearShieldFlash()
        {
            _shieldHits.Clear();
            foreach (var pair in _shieldFlash)
            {
                var p = pair.Key;
                if (p && p.character && pair.Value < 1f && p.actorState == Actor.ActorState.Alive &&
                    !p.IsDisguised && !p.IsInManhole && !p.isSpawningIn) p.character.IsVisible = true;
            }
            _shieldFlash.Clear();
        }
    }
}
