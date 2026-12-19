using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 读取实际交给胜利页的纹理和玩家卡片，不依赖网络包的发送日志。
    internal static class VictoryScenario
    {
        private static int _round, _first;
        private static bool _changed;
        private static bool _reported;
        private static float _since;

        // 批处理不自动渲染游戏相机。显式渲染到临时目标，让原版 OnRenderImage 自行录帧。
        internal static void Render(GameManager gm)
        {
            if (!Patches.SilentTestPatch.Enabled || !gm.gifRecorder ||
                !Singleton<SettingsManager>.Instance.GameOptions.recordReplays ||
                SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null) return;
            var camera = Singleton<Camera3D>.Instance.gameCamera;
            var old = camera.targetTexture;
            var previous = RenderTexture.active;
            var target = RenderTexture.GetTemporary(480, 270, 24);
            try
            {
                camera.targetTexture = target;
                camera.Render();
            }
            finally
            {
                camera.targetTexture = old;
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(target);
            }
        }

        internal static bool Check(OnlineSession s, UIMenuMatchEnd menu)
        {
            var screen = menu.replayScreen;
            var frame = screen.texture as RenderTexture;
            if (_round != s.LoadedRound)
            {
                _round = s.LoadedRound;
                _since = Time.realtimeSinceStartup;
                _first = frame ? frame.GetInstanceID() : 0;
                _reported = false;
                _changed = false;
            }
            if (_reported) return true;
            if (frame && _first != 0 && frame.GetInstanceID() != _first) _changed = true;
            if (Time.realtimeSinceStartup - _since < 2.4f) return false;
            int count = 0;
            foreach (var card in menu.uiPlayers)
            {
                if (!card || !card.gameObject.activeSelf) continue;
                int slot = s.Role == NetRole.Host ? card.playerID : SlotMap.Unmirror(card.playerID);
                string labels = string.Join(",", card.awardsReceived.ConvertAll(a => a.Name));
                Plugin.Log.LogInfo($"[胜利标签] 回合={_round} 槽={slot} 标签={labels}");
                count++;
            }
            bool image = frame && frame.IsCreated() && screen.enabled && screen.color.a > 0f && HasImage(frame);
            Plugin.Log.LogInfo($"[胜利画面] 回合={_round} 人数={count} 有画面={image} 换帧={_changed} 录制={Singleton<SettingsManager>.Instance.GameOptions.recordReplays}");
            _reported = true;
            return true;
        }

        private static bool HasImage(RenderTexture frame)
        {
            var previous = RenderTexture.active;
            var small = RenderTexture.GetTemporary(32, 18, 0);
            var pixels = new Texture2D(32, 18, TextureFormat.RGB24, false);
            try
            {
                Graphics.Blit(frame, small);
                RenderTexture.active = small;
                pixels.ReadPixels(new Rect(0, 0, 32, 18), 0, 0, false);
                var first = pixels.GetPixel(0, 0);
                for (int y = 0; y < 18; y++)
                    for (int x = 0; x < 32; x++)
                        if (pixels.GetPixel(x, y) != first) return true;
                return false;
            }
            finally
            {
                RenderTexture.active = previous;
                RenderTexture.ReleaseTemporary(small);
                Object.Destroy(pixels);
            }
        }
    }
}
