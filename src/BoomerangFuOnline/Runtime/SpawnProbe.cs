using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 只在专项演练的相机渲染前采样。首个可见帧之前属于原版分批入场。
    internal static class SpawnProbe
    {
        private static int _round, _generation, _seen, _hidden, _frames, _flips, _last;
        private static float _playing;
        private static bool _reported;

        internal static void BeforeRender(OnlineSession s)
        {
            if (s == null || !s.Connected || !s.WorldReady) return;
            var gm = Singleton<GameManager>.Instance;
            if (!gm || gm.players.Count != 3 || (gm.gameState != GameManager.GameState.TransitionIn &&
                gm.gameState != GameManager.GameState.Playing)) return;
            if (_round != s.LoadedRound || _generation != s.Generation)
            {
                _round = s.LoadedRound;
                _generation = s.Generation;
                _playing = 0;
                _reported = false;
                _seen = _hidden = _frames = _flips = _last = 0;
            }
            if (_reported) return;
            if (gm.gameState == GameManager.GameState.Playing) _playing += Time.unscaledDeltaTime;
            bool host = s.Role == NetRole.Host;
            int visible = 0;
            foreach (var p in gm.players)
            {
                if (!p || !p.character || !p.gameObject.activeInHierarchy || p.actorState != Actor.ActorState.Alive) continue;
                int slot = host ? p.playerID : SlotMap.Unmirror(p.playerID);
                if (slot < 0 || slot > 2) continue;
                if (p.character.IsVisible) visible |= 1 << slot;
                else if ((_seen & (1 << slot)) != 0) _hidden |= 1 << slot;
            }
            if ((_last & _seen & ~visible) != 0) _flips++;
            _seen |= visible;
            _last = visible;
            if (_seen == 7) _frames++;
            if (_playing < 1.5f) return;
            _reported = true;
            Plugin.Log.LogInfo($"[出场核对] 回合={_round} 观察槽={(host ? 0 : SlotMap.MySlotInHostView)} 入场={_seen} 隐藏={_hidden} 闪断={_flips} 帧={_frames}");
        }
    }
}