using System.Collections.Generic;
using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;
using UnityEngine.UI;

namespace BoomerangFuOnline.Runtime
{
    public sealed partial class NetSyncBehaviour
    {
        private readonly Dictionary<int, Image> _reviveCircles = new Dictionary<int, Image>();

        // 只同步显示。写入 reviveTimer 会使原版 FixedUpdate 在没有接触时反复衰减并关闭进度圈。
        private void ApplyReviveProgress()
        {
            var snap = Session.LatestSnapshot;
            if (!Session.WorldReady || snap == null || !snap.TeamRevives) return;
            var gm = Singleton<GameManager>.Instance;
            if (!gm || gm.gameState != GameManager.GameState.Playing) return;
            for (int i = 0; i < snap.PlayerCount; i++)
            {
                var frame = snap.Players[i];
                var p = FindPlayer(gm, SlotMap.Mirror(frame.Id));
                if (!p) continue;
                if (p.actorState != Actor.ActorState.Dead || frame.ReviveProgress == 0)
                {
                    HideReviveCircle(p);
                    continue;
                }
                if (!_reviveCircles.TryGetValue(p.playerID, out var image) || !image ||
                    !image.transform.IsChildOf(p.transform))
                {
                    image = p.transform.Find("DeathCollider/UIRevive/Time")?.GetComponent<Image>();
                    if (!image) continue;
                    _reviveCircles[p.playerID] = image;
                    image.transform.parent.GetComponent<Animator>()?.SetBool("IsVisible", true);
                    p.revivingPFX?.Play();
                }
                image.fillAmount = frame.ReviveProgress / 255f;
            }
        }

        private void HideReviveCircle(Player p)
        {
            if (!_reviveCircles.TryGetValue(p.playerID, out var image)) return;
            _reviveCircles.Remove(p.playerID);
            if (!image) return;
            image.fillAmount = 0f;
            image.transform.parent.GetComponent<Animator>()?.SetBool("IsVisible", false);
            p.revivingPFX?.Stop();
        }

        private void ApplyTeamRescue(Player p, Vector2 pos)
        {
            HideReviveCircle(p);
            _reviveHoldUntil.Remove(p.playerID);
            if (p.actorState == Actor.ActorState.Dead)
            {
                // 走原版救援，保留镖数并刷新碰撞体、镜头、特效。之后用房主坐标覆盖本地尸体偏移。
                AccessTools.Method(typeof(Player), "Revive").Invoke(p, null);
                p.reviveTimer = 0f;
            }
            if (p.playerID != Session.LocalPlayerId) _proxyState[p.playerID] = Actor.ActorState.Alive;
            PlaceRespawn(p, pos);
            Plugin.Log.LogInfo($"[组队救援] 房主槽={SlotMap.Unmirror(p.playerID)} 状态={p.actorState} 可见={p.character.IsVisible}");
        }
    }
}
