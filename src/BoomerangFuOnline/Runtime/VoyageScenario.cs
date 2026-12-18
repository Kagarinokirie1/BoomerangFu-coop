using System.Collections.Generic;
using System.IO;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 只给专项进程送手柄输入。死亡、结算和加载均由游戏处理。
    internal static class VoyageScenario
    {
        private static readonly string[] Maps = ScenarioCheck.Skirmish
            ? new[] { "LevelCrate", "LevelSquare", "LevelMiniIsland", "LevelCrate" }
            : new[] { "LevelMiniIsland", "LevelClouds", "LevelBigRaft",
            "LevelCloudSweep", "LevelIsland", "LevelClouds", "LevelMiniIsland", "LevelCloudSweep" };
        private static readonly string Folder = Path.Combine(BepInEx.Paths.BepInExRootPath,
            "场景演练", System.DateTime.Now.ToString("yyyyMMdd-HHmmss-fff"));
        private static int _round, _continued, _lastSec = -1, _menuSeen, _tries;
        private static float _menuAt, _nextPlan;
        private static Vector2 _direction;
        private static float _escapeAt;
        internal static bool Continuing { get; private set; }
        private static readonly Dictionary<int, string> Last = new Dictionary<int, string>();

        internal static void Choose(LevelManager lm, List<LevelAsset> list)
        {
            for (int i = 0; i < Maps.Length; i++)
            {
                var asset = lm.levelAssets.Find(a => a != null && a.path.EndsWith("/" + Maps[i] + ".unity"));
                if (asset == null) { Plugin.Log.LogError("[实战演练] 未找到 " + Maps[i]); return; }
                if (list.Count <= i) list.Add(asset);
                else list[i] = asset;
            }
        }

        internal static void Capture(string name)
        {
            Directory.CreateDirectory(Folder);
            string path = Path.Combine(Folder, name + ".png");
            if (Application.isBatchMode) CaptureCamera(path);
            else ScreenCapture.CaptureScreenshot(path);
        }

        // 批处理没有可供截取的窗口。只取游戏相机画面，结算界面的分数另查日志。
        private static void CaptureCamera(string path)
        {
            var camera = Singleton<Camera3D>.Instance?.gameCamera;
            if (!camera || SystemInfo.graphicsDeviceType == UnityEngine.Rendering.GraphicsDeviceType.Null)
            {
                Plugin.Log.LogWarning("[静默截图] 缺少游戏相机或图形设备，跳过 " + Path.GetFileName(path));
                return;
            }
            var oldTarget = camera.targetTexture;
            var oldActive = RenderTexture.active;
            var target = RenderTexture.GetTemporary(640, 360, 24);
            Texture2D frame = null;
            try
            {
                camera.targetTexture = target;
                camera.Render();
                RenderTexture.active = target;
                frame = new Texture2D(target.width, target.height, TextureFormat.RGB24, false);
                frame.ReadPixels(new Rect(0, 0, target.width, target.height), 0, 0, false);
                var first = frame.GetPixel(0, 0);
                for (int y = 8; y < target.height; y += 16)
                    for (int x = 8; x < target.width; x += 16)
                        if (frame.GetPixel(x, y) != first)
                        {
                            File.WriteAllBytes(path, frame.EncodeToPNG());
                            return;
                        }
                Plugin.Log.LogWarning("[静默截图] 画面为纯色，跳过 " + Path.GetFileName(path));
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[静默截图] 无法读取游戏相机 " + ex.Message);
            }
            finally
            {
                camera.targetTexture = oldTarget;
                RenderTexture.active = oldActive;
                if (frame) Object.Destroy(frame);
                RenderTexture.ReleaseTemporary(target);
            }
        }

        internal static void Menu(OnlineSession s, GameManager gm)
        {
            if (_round < 1 || gm == null || gm.gameState == GameManager.GameState.Playing) return;
            var menu = Singleton<UIManager>.Instance?.GetCurrentMenu() as UIMenuRoundEnd;
            if (menu == null || menu.continueButton == null || !menu.continueButton.gameObject.activeInHierarchy) return;
            if (_menuSeen != _round)
            {
                _menuSeen = _round;
                _menuAt = Time.realtimeSinceStartup;
                string scores = "";
                for (int id = 0; id < 3; id++)
                    scores += " " + gm.matchScores[s.Role == NetRole.Host ? id : SlotMap.Mirror(id)].Total;
                Plugin.Log.LogInfo($"[实战结算] 回合={_round} 比分={scores}");
                if (_round == 1 || _round == Maps.Length) Capture($"结算-{_round}");
            }
            if (s.Role != NetRole.Host || _continued == _round || _round >= Maps.Length ||
                !menu.continueButton.interactable || Time.realtimeSinceStartup - _menuAt < 1.2f) return;
            _continued = _round;
            Continuing = true;
            try { menu.UIResponse_Continue(); }
            finally { Continuing = false; }
        }

        // 从当前站位向周边寻找一段能离开地面的路线，绕开实心障碍。
        private static Vector2 FindEdge(Player p, int attempt)
        {
            var lm = Singleton<LevelManager>.Instance;
            var from = (Vector2)p.transform.position;
            for (float dist = 1.75f; dist < 23f; dist += 0.75f)
                for (int i = 0; i < 16; i++)
                {
                    float angle = (i + attempt * 5) * Mathf.PI / 8f;
                    var dir = new Vector2(Mathf.Cos(angle), Mathf.Sin(angle));
                    var to = from + dist * dir;
                    if (lm.IsInBounds(to) && p.IsPositionOverHazard(to) &&
                        !Physics2D.Linecast(from, to, LayerMask.GetMask("Obstacle"))) return dir;
                }
            return from.normalized;
        }

        internal static void Inject(PlayerInput input, float t)
        {
            if (_round == 0 || _round > Maps.Length) return;
            if (ScenarioCheck.Rescue)
            {
                // 槽 1 依本机画面反向冲刺，验证主机在原版宽限期内同意自救后另一个客机也能恢复。
                if (SlotMap.MySlotInHostView != 1 || t < 2f) return;
                if (_direction == Vector2.zero) _direction = FindEdge(input.player, 0);
                if (_escapeAt == 0 && input.player.actorState == Actor.ActorState.Falling)
                {
                    _escapeAt = t;
                    input.inputDash = true;
                    Plugin.Log.LogInfo($"[自救演练] 秒={t:F2} 请求反向冲刺");
                }
                if (_escapeAt == 0) input.inputMove = _direction;
                else if (t - _escapeAt < 0.2f) input.inputMove = -_direction;
                return;
            }
            if (input.player.actorState != Actor.ActorState.Alive) return;
            int order = (SlotMap.MySlotInHostView + 3 - _round % 3) % 3;
            if (order == 2 || t < 2 + order * 3.5f) return;
            if (t >= _nextPlan)
            {
                _direction = FindEdge(input.player, _tries++);
                _nextPlan = t + 1.6f;
                if (_tries > 1) input.inputDash = true;
            }
            input.inputMove = _direction;
        }

        internal static void Tick(OnlineSession s, GameManager gm, float t)
        {
            if (!s.WorldReady) return;
            if (_round != s.LoadedRound)
            {
                _round = s.LoadedRound;
                _tries = 0;
                _nextPlan = 0;
                _lastSec = -1;
                Last.Clear();
            }
            var lm = Singleton<LevelManager>.Instance;
            foreach (var p in gm.players)
            {
                if (p == null || p.character == null) continue;
                int id = s.Role == NetRole.Host ? p.playerID : SlotMap.Unmirror(p.playerID);
                bool falling = p.character.anim.GetBool("IsFalling");
                string state = $"状态={p.actorState} 动画={falling} 可见={p.character.IsVisible}";
                if (Last.TryGetValue(id, out string last) && last == state) continue;
                Last[id] = state;
                string type = lm.IsPositionOffCliff(p.transform.position) ? "悬崖" : "水面";
                Plugin.Log.LogInfo($"[实战状态] 回合={_round} 秒={t:F2} 槽={id} {state} 地形={type} 位置={(Vector2)p.transform.position}");
                if (p.actorState == Actor.ActorState.Falling && falling && _round <= 2)
                    Capture($"掉落-{_round}-{id}");
            }
            int sec = (int)t;
            if (sec == _lastSec) return;
            _lastSec = sec;
            if (ScenarioCheck.Rescue && sec == 7)
            {
                var player = gm.players.Find(p => p.playerID == (s.Role == NetRole.Host ? 1 : SlotMap.Mirror(1)));
                Plugin.Log.LogInfo($"[自救结果] 状态={player.actorState} 危险={player.IsPositionOverHazard(player.transform.position)} 可见={player.character.IsVisible} 动画={player.character.anim.GetBool("IsFalling")} 位置={(Vector2)player.transform.position}");
                Capture("脱险");
            }
            if (sec == 1 && _round <= 2) Capture($"开场-{_round}");
            Plugin.Log.LogInfo($"[实战线路] 回合={_round} 秒={sec} 本槽={SlotMap.MySlotInHostView} 往返={s.RttMs:F0} 抖动={s.JitterMs:F0} 探针丢失={s.LossPercent:F1} 待确认={s.PendingConfirmations} 快照={s.SnapshotSeq}");
        }
    }
}
