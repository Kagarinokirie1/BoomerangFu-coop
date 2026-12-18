using System.Collections.Generic;
using System.Text;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    internal static partial class DiscSync
    {
        private static void CaptureHands(OnlineSession session)
        {
            var gm = Singleton<GameManager>.Instance;
            if (gm == null || gm.players == null)
            {
                return;
            }
            int participants = SlotMap.PlayerCount < 2 ? 2 : SlotMap.PlayerCount;
            for (int slot = 0; slot < participants && slot < SlotMap.MaxSlots; slot++)
            {
                var proxy = FindPlayer(slot);
                byte has = 0, pend = 0;
                if (proxy != null)
                {
                    has = (byte)Mathf.Clamp(proxy.HasDiscs, 0, 2);
                    pend = (byte)Mathf.Clamp(proxy.pendingDiscs, 0, 2);
                }
                session.SetDiscHands(slot, has, pend, session.GetThrowAck(slot), proxy ? (byte)proxy.HasGoldenDisc : (byte)0,
                    proxy ? proxy.goldenHoldTime : 0f);
            }
        }

        /// <summary>客机按自己的主机槽位对齐手持数。</summary>
        private static void ApplyHandsAuthority(OnlineSession session)
        {
            int slot = SlotMap.MySlotInHostView;
            if (slot <= 0 || slot >= SlotMap.MaxSlots) return;
            var st = session.DiscHands[slot];
            var local = FindPlayer(session.LocalPlayerId);
            if (st.Seq == 0 || local == null || !local.character || local.actorState == Actor.ActorState.Dead) return;
            // 投掷预测期间不能把旧帧中的镖塞回手里。拒投或丢包后以持续下发的全量帧纠正。
            int diff = (st.Ack - LocalThrowCount) & 0xFF;
            if (diff >= 128 && Time.realtimeSinceStartup - Patches.DiscThrowPatch.LastSelfThrowAt < 1f) return;
            int want = st.Has;
            if (local.HasDiscs != want)
            {
                Diag.Log(
                    $"[持镖同步] 本机 HasDiscs {local.HasDiscs} → {want}" +
                    $"（主机权威 ack={st.Ack} 槽 P{slot + 1}）");
                local.HasDiscs = want;
            }
            if (local.pendingDiscs != st.Pending)
            {
                local.pendingDiscs = st.Pending;
            }
        }

        /// <summary>
        /// 主机侧：客机报"我扔了一颗镖"，在本地生成一颗**真镖**。
        ///
        /// 影子镖没有碰撞，主机判不了命中 —— 这就是"客机打主机打不死、镖直接穿过去"的根因。
        /// 这里用游戏的 discPrefab.Spawn 生成真镖，owner 指向主机上的客机代理，
        /// 之后命中判定全部走游戏原本的流程。
        /// </summary>
        private static void SpawnFromPeerThrow(OnlineSession session)
        {
            if (ScenarioCheck.Keys) KeyScenario.Write("房主", session.ThrowFromSlot, "投掷");
            // ★ 2.25.22：确认数按槽记 —— 这是"我扔了几颗"的对账依据，
            // 以前全局只有一个数，第二个客机的对账永远对不上。
            session.BumpThrowAck(session.ThrowFromSlot);

            var gm = Singleton<GameManager>.Instance;
            if (gm == null || gm.discPrefab == null)
            {
                return;
            }

            // ★ 2.25.21：**按"这个投掷包从哪个端点来"找代理。**
            //
            // 以前写死成 Mirror(LocalPlayerId)= 槽 1，等于所有客机的投掷都记到第一个客机头上：
            // P3 扔的镖 → 主机给 P2 的代理建了一颗镖（颜色、得分、命中全算 P2），
            // 而 P3 自己那颗在主机上根本不存在 → 它砸中谁都不对，包括砸回自己。
            int throwSlot = session.ThrowFromSlot;
            var proxy = FindPlayer(throwSlot);
            if (proxy == null || proxy.actorState == Actor.ActorState.Dead)
            {
                Plugin.Log.LogWarning("[投掷同步] 找不到客机代理，丢弃这次投掷");
                return;
            }

            if (proxy.HasDiscs <= 0)
            {
                Plugin.Log.LogInfo($"[投掷同步] 槽={throwSlot} 已空手，忽略投掷事件={session.ThrowEventId}");
                return;
            }
            // 代理不执行 Player.ThrowDisc。房主要在创建实体前自行核对禁投、搜索阶段与次数。
            var settings = Singleton<SettingsManager>.Instance;
            if (!settings.MatchSettings.canThrowDiscs) return;
            bool hide = settings.matchType == SettingsManager.MatchType.HideAndSeek;
            bool limited = hide && settings.limitSeekAttempts;
            if (hide && (!gm.IsInSeekingPhase || !proxy.IsSeeker || (limited && proxy.seekAttemptsRemaining <= 0)))
                return;
            var dir = session.ThrowDir.sqrMagnitude > 0.01f ? session.ThrowDir.normalized : Vector2.up;
            var pos = new Vector3(session.ThrowFrom.x, session.ThrowFrom.y, Actor.zPos - 0.5f);

            // 镖的朝向和玩家一致：Actor 的 up 就是投掷方向（玩家 rotZ=0 时 up=(0,1)）
            float rotZ = Mathf.Atan2(dir.y, dir.x) * Mathf.Rad2Deg - 90f;
            var disc = gm.discPrefab.Spawn(pos, Quaternion.Euler(0f, 0f, rotZ));
            if (disc == null)
            {
                Plugin.Log.LogWarning("[投掷同步] Spawn 失败");
                return;
            }

            disc.DiscOwner = proxy;                       // DiscOwner 必须在 Init 之前设
            disc.throwDirection = dir;
            disc.aimPower = Mathf.Clamp01(session.ThrowAimPower);
            disc.timeScaler = 1f;
            disc.spinAngle = 0f;
            bool wasHoldingGolden = proxy.HasGoldenDisc == Player.HoldingGoldenDisc.IsHolding;
            disc.discPowerup = wasHoldingGolden ? PowerupType.None : proxy.activePowerup;
            gm.activeDiscs.Add(disc);
            disc.Init(isDropped: false, isMiniDisc: false, isGoldenDisc: wasHoldingGolden);
            if (limited)
            {
                // 末次让原版协程看到这枚正在飞的镖，等待命中或落地后再揭晓。
                proxy.seekAttemptsRemaining--;
                gm.OnSeekAttempted(proxy.seekAttemptsRemaining);
                if (ScenarioCheck.HideThrow)
                    Plugin.Log.LogInfo($"[捉人扣次] 回合={session.LoadedRound} 追捕={throwSlot} 剩余={proxy.seekAttemptsRemaining}");
            }

            if (wasHoldingGolden)
            {
                try
                {
                    proxy.HasGoldenDisc = Player.HoldingGoldenDisc.IsThrown;
                    Plugin.Log.LogInfo(
                        $"[金镖同步] 代理 #{proxy.playerID} 金镖已投出 → IsThrown（计时圈停表但保留）");
                }
                catch (System.Exception exGT)
                {
                    Plugin.Log.LogWarning("[金镖同步] 置 IsThrown 失败：" + exGT.Message);
                }
            }

            TraceThrow(disc);   // 2.5.0：追踪这颗镖接下来飞成什么样

            try
            {
                if (disc.grenadeInstance != null
                    && disc.discPowerup.HasPowerup(PowerupType.ExplosiveDisc)
                    && !disc.discPowerup.HasPowerup(PowerupType.MultiDisc)
                    && !wasHoldingGolden)
                {
                    disc.grenadeInstance.gameObject.SetActive(true);
                    disc.grenadeInstance.parentDisc = disc;
                    disc.grenadeInstance.discOwner = proxy;
                    Plugin.Log.LogInfo(
                        "[投掷同步] 客机的爆炸镖已挂上 Grenade 引信（1.33 秒后爆炸，火圈随之铺地）");
                }
            }
            catch (System.Exception exG)
            {
                Plugin.Log.LogWarning("[投掷同步] 挂 Grenade 引信失败：" + exG.Message);
            }

            // 2.5.3：记录"镖出生点"与"两个人的位置"，用来排查"镖飞得老远却把人杀了"。
            try
            {
                var hostPlayer = FindPlayer(session.LocalPlayerId);
                float dProxy = Vector2.Distance(
                    new Vector2(pos.x, pos.y), (Vector2)proxy.transform.position);
                float dHost = hostPlayer != null
                    ? Vector2.Distance(new Vector2(pos.x, pos.y), (Vector2)hostPlayer.transform.position)
                    : -1f;
                Plugin.Log.LogInfo(
                    $"[投掷追踪] 出生点=({pos.x:F2},{pos.y:F2}) 代理=({proxy.transform.position.x:F2},{proxy.transform.position.y:F2}) " +
                    $"距代理={dProxy:F2} 主机本体=({(hostPlayer != null ? hostPlayer.transform.position.x : 0):F2}," +
                    $"{(hostPlayer != null ? hostPlayer.transform.position.y : 0):F2}) 距主机={dHost:F2}");
            }
            catch { }

            // 代理自己不跑 ThrowDisc（ProxyThrowSuppressPatch 拦掉了），
            // 挥臂的那个 Animator trigger 就没人播 —— 不补的话镖会"凭空消失"。
            // 手的左右和游戏原逻辑一致（Player.ThrowDisc 里先看 HasDiscs 再减：
            // 2 → ThrowLeft，1 → ThrowRight）。
            try
            {
                if (proxy.character != null && proxy.character.anim != null)
                {
                    proxy.character.anim.SetFloat("AttackSpeed", 1.75f);
                    if (proxy.HasDiscs >= 2)
                    {
                        proxy.character.anim.SetTrigger("ThrowLeft");
                    }
                    else
                    {
                        proxy.character.anim.SetTrigger("ThrowRight");
                    }
                }
            }
            catch
            {
                // 角色还没挂好就算了，动作是表现层，不值得让它打断投掷同步
            }

            // ★ 2.11.8：代理不跑 ThrowDisc（ProxyThrowSuppressPatch 拦掉了），所以它手上那颗镖
            // 不会像原版那样自动 -1。这里替它扣掉 —— 否则代理永远"手里有镖"，
            // HandsState 下发一个恒为 1 的值，客机就变成"扔完立刻又有一颗"。
            try
            {
                if (proxy.HasDiscs > 0)
                {
                    proxy.HasDiscs = proxy.HasDiscs - 1;
                }
            }
            catch { }

            Plugin.Log.LogInfo(
                $"[投掷同步] 主机为客机生成了真镖 owner={proxy.playerID} " +
                $"事件={session.ThrowEventId} 位置=({pos.x:F2},{pos.y:F2}) " +
                $"方向=({dir.x:F2},{dir.y:F2}) 力度={disc.aimPower:F2} 手里={proxy.HasDiscs}");
        }

    }
}
