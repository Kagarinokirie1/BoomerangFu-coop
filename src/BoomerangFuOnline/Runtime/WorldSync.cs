using System.Collections.Generic;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    internal static class WorldSync
    {
        private static readonly Dictionary<string, DestructableObstacle> Boxes = new Dictionary<string, DestructableObstacle>();
        private static readonly Dictionary<uint, MovingDoor> Doors = new Dictionary<uint, MovingDoor>();
        private static readonly List<string> Removed = new List<string>();
        internal static bool ApplyingBreak { get; private set; }
        private static float _timer;
        private static bool _ready;

        internal static void Reset()
        {
            Boxes.Clear();
            Doors.Clear();
            _ready = false;
            _timer = 0;
        }

        internal static void Tick(OnlineSession session)
        {
            if (!session.WorldReady) return;
            var gm = Singleton<GameManager>.Instance;
            if (gm == null || (gm.gameState != GameManager.GameState.TransitionIn &&
                gm.gameState != GameManager.GameState.Playing && gm.gameState != GameManager.GameState.Paused)) return;
            if (!_ready)
            {
                foreach (var box in Object.FindObjectsOfType<DestructableObstacle>())
                    Boxes[WorldKey.Path(box.transform)] = box;
                foreach (var door in Object.FindObjectsOfType<MovingDoor>())
                    Doors[WorldCodec.Key(WorldKey.Path(door.transform))] = door;
                _ready = true;
                Plugin.Log.LogInfo($"[环境同步] 回合={session.LoadedRound} 箱子={Boxes.Count} 门={Doors.Count}");
            }
            if (session.Role == NetRole.Host)
            {
                if (!NetworkClock.Due(ref _timer, Time.unscaledDeltaTime, 0.05f)) return;
                session.SendDoors(Doors);
                Removed.Clear();
                foreach (var pair in Boxes)
                {
                    if (pair.Value != null && pair.Value.gameObject.activeSelf) continue;
                    Removed.Add(pair.Key);
                    session.SendObstacleBreak(Vector2.zero, Vector2.up, pair.Key);
                }
                foreach (var key in Removed) Boxes.Remove(key);
                return;
            }

            while (session.TryDequeueObstacleBreak(out var evt))
            {
                if (!Boxes.TryGetValue(evt.Path, out var box))
                {
                    Plugin.Log.LogWarning("[环境同步] 缺少对象 " + evt.Path);
                    continue;
                }
                Boxes.Remove(evt.Path);
                if (box == null || !box.gameObject.activeSelf) continue;
                try
                {
                    ApplyingBreak = true;
                    box.hitsLeft = 1;
                    box.Interact(evt.Force);
                }
                finally { ApplyingBreak = false; }
                Plugin.Log.LogInfo("[环境同步] 客机破坏 " + evt.Path);
            }
            foreach (var pair in Doors)
            {
                var door = pair.Value;
                if (door == null || !door.doorCollider || !door.doorRenderer ||
                    !session.TryDoor(pair.Key, out var state)) continue;
                // 原版负责动画和寻路刷新，完成后校准最终姿态与碰撞。
                if (door.isClosed != state.Closed) door.ToggleTargetPosition();
                if (door.isMoving) continue;
                var p = door.transform.localPosition;
                p.z = state.Z;
                door.transform.localPosition = p;
                door.isClosed = state.Closed;
                door.doorRenderer.enabled = state.Visible;
                if (door.doorCollider.enabled == state.Solid) continue;
                door.doorCollider.enabled = state.Solid;
                var lm = Singleton<LevelManager>.Instance;
                if (lm != null && lm.level != null) lm.level.MarkObstaclesDirty();
            }
        }
    }
}
