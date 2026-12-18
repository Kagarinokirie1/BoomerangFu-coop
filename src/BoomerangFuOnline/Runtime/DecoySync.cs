using System;
using System.Collections.Generic;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    internal static class DecoySync
    {
        public static bool Disabled { get; private set; }
        public static bool SyncEnabled => !Disabled;
        internal static bool SpawningPuppet, Releasing;
        public const float InterpDelay = 0.10f;
        private static readonly Dictionary<int, List<Sample>> _kf = new Dictionary<int, List<Sample>>();
        private sealed class Sample { public float T; public Vector3 P; public float Rot; }
        private static readonly List<OnlineSession.DecoyNet> Batch = new List<OnlineSession.DecoyNet>(6);
        private static readonly Dictionary<Decoy, uint> Lives = new Dictionary<Decoy, uint>();
        private static readonly Decoy[] Copies = new Decoy[SlotMap.MaxSlots];
        private static readonly uint[] Ids = new uint[SlotMap.MaxSlots];
        private static uint _serial, _lastFrame;
        private static int _round, _generation;
        private static float _sendAt, _warning;
        private static bool _hadDecoys;

        public static void Load()
        {
            Disabled = System.IO.File.Exists(System.IO.Path.Combine(BepInEx.Paths.ConfigPath, "bfo_decoy_off.flag"));
            Plugin.Log.LogInfo($"[分身同步] 全员同步={!Disabled}");
        }

        internal static void Created(Decoy d)
        {
            if (d == null) return;
            Lives[d] = ++_serial;
            // 原版只复制技能位，临时护盾也应在出生时继承一次。破盾后不再跟随本体。
            SetShield(d, d.IsShielded || (d.owner != null && d.owner.IsShielded));
        }

        private static void SetShield(Decoy d, bool enabled)
        {
            if (d.IsShielded != enabled || d.shield.activeSelf != enabled) d.IsShielded = enabled;
            if (!enabled) return;
            // 此预制体靠节点启用播放展开动画，池中复用时一并恢复渲染器。
            if (d.shieldAnimator && !d.shieldAnimator.enabled) d.shieldAnimator.enabled = true;
            var renderer = d.shield.GetComponent<Renderer>();
            if (renderer && !renderer.enabled) renderer.enabled = true;
        }

        internal static void Clear(GameManager gm)
        {
            for (int i = 0; i < Copies.Length; i++) Release(gm, i);
            Lives.Clear();
            _kf.Clear();
            _sendAt = 0;
            _hadDecoys = false;
            _lastFrame = 0;
        }

        public static void Tick(OnlineSession s)
        {
            if (Disabled || s == null) return;
            try
            {
                var gm = Singleton<GameManager>.Instance;
                if (_generation != s.Generation || _round != s.PendingLevelPathStamp)
                {
                    Clear(gm);
                    _generation = s.Generation;
                    _round = s.PendingLevelPathStamp;
                }
                if (gm == null || !s.Connected || !s.WorldReady || gm.gameState != GameManager.GameState.Playing) return;
                if (s.Role == NetRole.Host) HostTick(s, gm);
                else if (s.Role == NetRole.Client && s.PeerDecoySeq != 0 && _lastFrame != s.PeerDecoySeq)
                {
                    _lastFrame = s.PeerDecoySeq;
                    ClientTick(s, gm);
                }
            }
            catch (Exception ex)
            {
                if (Time.realtimeSinceStartup < _warning) return;
                _warning = Time.realtimeSinceStartup + 2f;
                Plugin.Log.LogError("[分身同步] 回放失败 " + ex);
            }
        }

        private static void HostTick(OnlineSession s, GameManager gm)
        {
            float now = Time.realtimeSinceStartup;
            bool active = gm.activeDecoys.Count > 0;
            if (now < _sendAt && active == _hadDecoys) return;
            _hadDecoys = active;
            _sendAt = now + (active ? 1f / 30f : 0.25f);
            Batch.Clear();
            foreach (var d in gm.activeDecoys)
            {
                if (d == null || d.owner == null || d.actorState == Actor.ActorState.Dead) continue;
                if (!Lives.ContainsKey(d)) Created(d);
                var pos = d.transform.position;
                byte slot = (byte)d.owner.playerID;
                Batch.Add(new OnlineSession.DecoyNet
                {
                    OwnerSlot = slot, Life = Lives[d], X = pos.x, Y = pos.y, Rot = d.transform.eulerAngles.z,
                    Hands = (byte)d.HasDiscs,
                    Flags = (byte)((d.IsDashing ? 1 : 0) | (d.IsShielded ? 2 : 0) | (d.IsHidden ? 4 : 0) |
                        (d.character != null && d.character.CurrentHat?.hatType == HatType.Crown ? 8 : 0))
                });
                DecoyMotionProbe.HostSample(slot, pos.y, true, gm.activeDecoys.Count);
            }
            s.SendDecoyStates(Batch);
        }

        private static void ClientTick(OnlineSession s, GameManager gm)
        {
            int seen = 0;
            foreach (var frame in s.PeerDecoys)
            {
                int slot = frame.OwnerSlot;
                if ((seen & (1 << slot)) != 0) continue;
                seen |= 1 << slot;
                int local = SlotMap.Mirror(slot);
                var owner = gm.players.Find(p => p != null && p.playerID == local);
                var d = Copies[slot];
                if (d == null || !d.gameObject.activeSelf || d.owner != owner || Ids[slot] != frame.Life)
                {
                    Release(gm, slot);
                    if (owner == null || owner.character == null) continue;
                    int before = gm.activeDecoys.Count;
                    SpawningPuppet = true;
                    try { gm.CreateDecoy(owner); }
                    finally { SpawningPuppet = false; }
                    if (gm.activeDecoys.Count <= before) continue;
                    d = Copies[slot] = gm.activeDecoys[before];
                    Ids[slot] = frame.Life;
                    var driver = d.GetComponent<DecoyVisualDriver>() ?? d.gameObject.AddComponent<DecoyVisualDriver>();
                    driver.Attach(d);
                    Singleton<Camera3D>.Instance?.RemoveCameraTarget(d.transform);
                    KfClear(d.GetInstanceID());
                    Plugin.Log.LogInfo($"[分身同步] 创建 主机槽={slot} 本地槽={local} 代号={frame.Life}");
                }
                var visual = d.GetComponent<DecoyVisualDriver>();
                visual.Flags = frame.Flags;
                if (d.HasDiscs != frame.Hands) d.HasDiscs = frame.Hands;
                SetShield(d, (frame.Flags & 2) != 0);
                CrownSync.Set(d.character, (frame.Flags & 8) != 0);
                int id = d.GetInstanceID();
                PushKeyframe(id, frame.X, frame.Y, frame.Rot, Time.realtimeSinceStartup);
                DecoyMotionProbe.ClientSample(d, frame.Y, d.transform.position.y, d.transform.position.y, true, KfCount(id));
            }
            for (int i = 0; i < Copies.Length; i++)
                if ((seen & (1 << i)) == 0) Release(gm, i);
        }

        private static void Release(GameManager gm, int slot)
        {
            var d = Copies[slot];
            Copies[slot] = null;
            Ids[slot] = 0;
            if (d == null) return;
            _kf.Remove(d.GetInstanceID());
            var driver = d.GetComponent<DecoyVisualDriver>();
            if (driver == null || driver.Target != d) return;
            driver.Detach();
            if (gm == null || !gm.activeDecoys.Contains(d) || !d.gameObject.activeSelf) return;
            Releasing = true;
            try
            {
                if (gm.gameState == GameManager.GameState.Playing) d.Die(Actor.DeathType.outofbounds);
                else
                {
                    gm.activeDecoys.Remove(d);
                    d.gameObject.Recycle();
                }
                Plugin.Log.LogInfo($"[分身同步] 移除 主机槽={slot}");
            }
            finally { Releasing = false; }
        }

        private static void KfClear(int iid)
        {
            List<Sample> list;
            if (_kf.TryGetValue(iid, out list))
            {
                list.Clear();
            }
        }

        private static int KfCount(int iid)
        {
            List<Sample> list;
            return _kf.TryGetValue(iid, out list) ? list.Count : 0;
        }

        /// <summary>
        /// 2.25.111：只在**主机值真的变了**时压一帧 —— 这等价于「按包到达压帧」，
        /// 和玩家代理（NetSyncBehaviour._snaps += 每收到一张快照）是同一套时间基准。
        /// 以前每客户端帧压一帧（相邻 5.5 ms）→ 一个包的位移被压进单帧 → 一格一格「跳」。
        /// </summary>
        private static void PushKeyframe(int iid, float x, float y, float rot, float now)
        {
            List<Sample> list;
            if (!_kf.TryGetValue(iid, out list))
            {
                list = new List<Sample>(64);
                _kf[iid] = list;
            }
            list.Add(new Sample { T = now, P = new Vector3(x, y, 0f), Rot = rot });
            while (list.Count > 2 && now - list[0].T > 1.5f)
            {
                list.RemoveAt(0);
            }
        }

        /// <summary>
        /// 给 DecoyVisualDriver 用：按 renderTime 在相邻两个关键帧之间插值，
        /// 并返回这一段的速度（用来喂走路动画的 MoveSpeed）。
        /// </summary>
        public static bool SampleDecoy(int iid, float renderT, out Vector3 pos, out float rot, out float speed)
        {
            pos = Vector3.zero;
            rot = 0f;
            speed = 0f;
            List<Sample> list;
            if (!_kf.TryGetValue(iid, out list) || list.Count == 0)
            {
                return false;
            }
            int idx = -1;
            for (int i = list.Count - 1; i >= 0; i--)
            {
                if (list[i].T <= renderT)
                {
                    idx = i;
                    break;
                }
            }
            if (idx < 0)
            {
                idx = 0;
            }
            Sample a = list[idx];
            if (idx >= list.Count - 1)
            {
                pos = a.P;
                rot = a.Rot;
                return true;
            }
            Sample b = list[idx + 1];
            float span = b.T - a.T;
            float k = span > 0.0001f ? Mathf.Clamp01((renderT - a.T) / span) : 1f;
            pos = Vector3.Lerp(a.P, b.P, k);
            rot = Mathf.LerpAngle(a.Rot, b.Rot, k);
            if (span > 0.0001f)
            {
                speed = Vector2.Distance(new Vector2(a.P.x, a.P.y), new Vector2(b.P.x, b.P.y)) / span;
            }
            return true;
        }
    }
}
