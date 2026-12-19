using System;
using System.Collections;
using System.Collections.Generic;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    public sealed partial class NetSyncBehaviour
    {
        // 只有主机查到可用真镖后才进入原版 Dash。临时只给 Teleport 一个候选，
        // 避免双镖时原版重新随机选择。拾取、爆炸、击杀、救起与分身都由原版处理。
        internal static void OnPeerTeleport(int fromSlot, ushort netId)
        {
            var s = Plugin.Instance?.Session;
            var gm = Singleton<GameManager>.Instance;
            if (s?.Role != NetRole.Host || !s.WorldReady || gm == null ||
                gm.gameState != GameManager.GameState.Playing || gm.players == null) return;
            var player = FindPlayer(gm, fromSlot);
            if (player == null || !player.activePowerup.HasPowerup(PowerupType.TeleportDisc) ||
                player.actorState != Actor.ActorState.Alive && player.actorState != Actor.ActorState.Falling ||
                player.IsStunned || player.isShowingOff || player.IsInManhole || player.isLunging) return;

            var owned = player.thrownDiscs;
            var disc = gm.activeDiscs.Find(d => d != null && DiscSync.NetIdOfMapped(d) == netId);
            if (disc == null || !disc.gameObject.activeInHierarchy || disc.isDrilling || disc.isMiniDisc ||
                disc.IsGoldenDisc || disc.movement == Projectile.Movement.Squished ||
                player.IsPositionOverHazard(disc.transform.position)) return;
            ActionScenario.BeforeCheck(player, disc);
            bool wasPublic = disc.DiscOwner == null;
            if (wasPublic ? !DiscSync.RecentlyOwned(netId, player) :
                disc.DiscOwner != player || !owned.Contains(disc)) return;
            if ((player.transform.position - disc.transform.position).magnitude < player.physicsColliderRadius * 3f &&
                player.IsInLineOfSight(disc.transform.position)) return;

            bool explosive = disc.discPowerup.HasPowerup(PowerupType.ExplosiveDisc);
            var before = player.metadata.Teleports;
            try
            {
                player.thrownDiscs = new List<Disc> { disc };
                // 公共镖仍须在场且有归属证据，绝不凭缺失的编号发镖。
                if (wasPublic) disc.DiscOwner = player;
                player.Dash();
                if (player.metadata.Teleports != before)
                    Plugin.Log.LogInfo($"[瞬移确认] 槽={fromSlot} 镖={netId} 公共={wasPublic} 爆炸={explosive} 位置={(Vector2)player.transform.position} 分身={player.hasCreatedDecoy}");
            }
            catch (Exception ex)
            {
                Plugin.Log.LogError("[瞬移] 原版执行失败 " + ex);
            }
            finally
            {
                if (!player.thrownDiscs.Contains(disc) || !gm.activeDiscs.Contains(disc)) owned.Remove(disc);
                else if (wasPublic) disc.DiscOwner = null;
                player.thrownDiscs = owned;
            }
        }

        private readonly Dictionary<byte, byte> _teleports = new Dictionary<byte, byte>();

        // 跟随插值缓冲的播放时间。丢掉动作当帧时，后续快照仍携带变化后的计数。
        private bool PlayTeleport(Player player, PlayerState frame, Vector3 to)
        {
            bool changed = _teleports.TryGetValue(frame.Id, out var last) && last != frame.TeleportSeq;
            _teleports[frame.Id] = frame.TeleportSeq;
            if (!changed || player.actorState == Actor.ActorState.Dead ||
                frame.ActorState != (byte)Actor.ActorState.Alive || player.character == null) return false;
            player.metadata.Teleports++;
            to.z = player.transform.position.z;
            var particles = Singleton<ParticleManager>.Instance;
            particles?.PlayPFX(PFXType.Teleport, player.transform.position, player.character.Color);
            particles?.PlayPFX(PFXType.TeleportExit, to, player.character.Color);
            player.character.anim?.SetTrigger("Teleport");
            player.transform.SetParent(null, true);
            if (((PowerupType)frame.Powerup).HasPowerup(PowerupType.FireDisc))
            {
                Singleton<CellManager>.Instance.ExtinguishCellsAt(to, CellManager.CellType.Fire, true, 10);
                Patches.ClientTeleportPatch.FireBlockCenter[player.playerID] = to;
                Patches.ClientTeleportPatch.FireBlockUntil[player.playerID] = Time.realtimeSinceStartup + 0.5f;
            }
            if (Session.IsLocal(player.playerID))
            {
                player.attackCooldownTimer = 0f;
                player.velocity = player.velocityStored = Vector2.zero;
                player.lastTeleportTimestamp = Singleton<TimeKeeper>.Instance.CurrentTime;
                Patches.ClientTeleportPatch.TrackUntil = Time.realtimeSinceStartup + 0.4f;
            }
            Plugin.Log.LogInfo($"[瞬移回放] 槽={frame.Id} 次数={frame.TeleportSeq} 位置={(Vector2)to}");
            return true;
        }
        internal static void OnPeerDiscRecycled(int fromSlot, float x, float y)
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || plugin.Session.Role != NetRole.Host)
            {
                return;
            }
            var gm = Singleton<GameManager>.Instance;
            if (gm == null)
            {
                return;
            }
            // ★ 2.25.23：按包的来源槽找代理。
            // 以前 `SlotMap.Unmirror(LocalPlayerId=0)` 在主机上恒等于 1，
            // 所有客机的回收都拿去第一个客机的镖里找 —— P3 的镖收不回来。
            var proxy = FindPlayer(gm, fromSlot);
            if (proxy == null || proxy.thrownDiscs == null || proxy.thrownDiscs.Count == 0)
            {
                return;
            }
            var want = new Vector2(x, y);
            Disc best = null;
            float bestDist = 4f;   // 容差 4 格：回收那一刻两边位置本来就有 1~3 格延迟
            for (int i = 0; i < proxy.thrownDiscs.Count; i++)
            {
                var d = proxy.thrownDiscs[i];
                if (d == null)
                {
                    continue;
                }
                float dist = Vector2.Distance((Vector2)d.transform.position, want);
                if (dist < bestDist)
                {
                    bestDist = dist;
                    best = d;
                }
            }
            if (best == null)
            {
                return;
            }
            try
            {
                best.GetPickedUp(true);
                if (_recycledDiag++ < 20)
                {
                    Plugin.Log.LogInfo(
                        $"[镖回收同步] 客机报回手 ({x:F2},{y:F2}) → 主机就近销毁距离 {bestDist:F2} 格");
                }
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[镖回收同步] 销毁失败：" + ex.Message);
            }
        }

        /// <summary>
        /// 客机：按主机下发的中心点开始缩圈。
        ///
        /// 缩圈目标点是 LevelManager.GetRandomPointInLevelBounds()，两边各自随机 ——
        /// 所以两边圈收向不同位置，最后能站的地方都不一样（实测）。
        /// </summary>
        private void ApplyShrink()
        {
            if (Session.Role != NetRole.Client || !Session.WorldReady || !Session.HasShrink || Session.ShrinkSeq == _lastShrinkSeq)
            {
                return;
            }
            _lastShrinkSeq = Session.ShrinkSeq;

            var lm = Singleton<LevelManager>.Instance;
            if (lm == null)
            {
                return;
            }
            Plugin.Log.LogInfo(
                $"[缩圈同步] 收到主机缩圈中心 ({Session.ShrinkX:F2},{Session.ShrinkY:F2})，客机按同一点执行");
            try
            {
                ApplyingHostShrink = true;
                lm.StartShrinkingLevelBoundary(
                    new Vector3(Session.ShrinkX, Session.ShrinkY, 0f), true, null);
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[缩圈同步] 客机执行缩圈失败：" + ex.Message);
            }
            finally
            {
                ApplyingHostShrink = false;
            }
        }
    }
}
