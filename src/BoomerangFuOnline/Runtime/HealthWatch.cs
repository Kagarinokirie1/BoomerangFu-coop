using System;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    internal static class HealthWatch
    {
        private static float _timer;
        private static float _maxStall;
        private static int _frames;
        private static int _prevHand = -1;
        private static int _goneCount;
        private static int _round, _generation;

        public static void Tick(OnlineSession session)
        {
            float dt = Time.unscaledDeltaTime;
            if (dt > _maxStall)
            {
                _maxStall = dt;
            }
            _frames++;
            _timer += dt;
            if (_timer < 10f)
            {
                return;
            }

            float span = _timer;
            _timer = 0f;
            int frames = _frames;
            _frames = 0;

            try
            {
                int hand = -1;
                int fly = -1;
                int localId = session != null ? session.LocalPlayerId : -1;
                var gm = Singleton<GameManager>.Instance;
                var p = gm != null && localId >= 0 ? gm.players?.Find(player => player && player.playerID == localId) : null;
                if (p)
                {
                    hand = p.HasDiscs;
                    fly = p.thrownDiscs != null ? p.thrownDiscs.Count : -1;
                }

                // 主机可能已进入 Playing，但原版 RespawnDiscRoutine 仍在排队发初始镖。
                // 两次采样跨房间、换图或角色死亡时不能把上一次的持镖数当作本次基准。
                bool playing = p && p.actorState == Actor.ActorState.Alive &&
                    gm.gameState == GameManager.GameState.Playing && session != null && session.WorldReady && session.Connected;
                if (playing && _generation == session.Generation && _round == session.LoadedRound &&
                    _prevHand >= 1 && hand == 0 && fly == 0 && p.pendingDiscs == 0)
                {
                    _goneCount++;
                    Plugin.Log.LogWarning(string.Format(
                        "[镖消失] 手上 {0}→{1} 飞行中={2} 累计第 {3} 次 帧间隔={4:F0}ms",
                        _prevHand, hand, fly, _goneCount, _maxStall * 1000f));
                }
                _prevHand = playing ? hand : -1;
                _round = session?.LoadedRound ?? 0;
                _generation = session?.Generation ?? 0;

                string role = session == null ? "无" : session.Role.ToString();
                int peers = session != null ? session.ActivePeerCount : -1;
                long recv = session != null ? session.PacketsRecv : -1;
                long sent = session != null ? session.PacketsSent : -1;
                float ago = session != null ? session.LastRecvAgo : -1f;

                Plugin.Log.LogInfo(string.Format(
                    "[健康] 角色={0} fps≈{1:F1} 最大帧间隔={2:F0}ms 手上={3} 飞行中={4} 收={5} 发={6} 最后收包距={7:F1}s 端点={8}",
                    role, frames / Mathf.Max(0.01f, span), _maxStall * 1000f,
                    hand, fly, recv, sent, ago, peers));
            }
            catch (Exception ex)
            {
                Plugin.Log.LogWarning("[健康] 本帧统计失败：" + ex.Message);
            }

            _maxStall = 0f;
        }
    }
}
