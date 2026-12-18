using System.Collections.Generic;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 入口与出口跟随玩家采样时刻，回放时只驱动表现，不运行原版随机选井或碰撞。
    internal static class TunnelSync
    {
        private sealed class State
        {
            internal byte Phase, Warp;
            internal uint Lid;
            internal bool Seen;
            internal Vector3 Original;
        }

        private static readonly Dictionary<Player, State> States = new Dictionary<Player, State>();
        private static State For(Player p)
        {
            if (!States.TryGetValue(p, out var state)) States[p] = state = new State();
            return state;
        }

        internal static void Reset()
        {
            foreach (var pair in States)
                if (pair.Value.Seen && pair.Value.Phase != 0) Restore(pair.Key, pair.Value);
            States.Clear();
        }

        internal static void Warp(Player p)
        {
            var state = For(p);
            state.Warp++;
            state.Lid = 0;
        }

        internal static void Change(Player p, Manhole lid, byte phase)
        {
            var state = For(p);
            state.Phase = phase;
            state.Lid = WorldCodec.Key(WorldKey.Path(lid.transform));
            Plugin.Log.LogInfo($"[井盖] 主机槽={p.playerID} 阶段={phase} 井={state.Lid:X8} 序号={state.Warp}");
        }

        internal static void Capture(Player p, ref PlayerState frame)
        {
            if (!States.TryGetValue(p, out var state)) return;
            if (!p.IsInManhole) state.Phase = 0;
            frame.Tunnel = state.Phase;
            frame.LidKey = state.Lid;
            frame.WarpSeq = state.Warp;
            if (state.Phase != 0 && p.character != null)
                frame.TunnelScale = (byte)Mathf.RoundToInt(Mathf.Clamp01(p.character.transform.localScale.x) * 255f);
        }

        private static void Restore(Player p, State state)
        {
            state.Phase = 0;
            if (p == null || p.character == null) return;
            if (p.character.anim != null) p.character.anim.SetBool("IsEnteringManhole", false);
            p.character.transform.localScale = state.Original;
        }

        internal static bool Apply(Player p, PlayerState sample)
        {
            if (p == null || p.character == null || p.character.anim == null) return false;
            var state = For(p);
            bool warp = state.Seen && state.Warp != sample.WarpSeq;
            state.Warp = sample.WarpSeq;
            state.Seen = true;
            if (p.actorState != Actor.ActorState.Alive || sample.ActorState != (byte)Actor.ActorState.Alive)
            {
                if (state.Phase != 0) Restore(p, state);
                return false;
            }
            byte phase = sample.Tunnel;
            // 出井只持续约 100 毫秒。丢掉整段时仍用保留的井号和位移序号补一次出口。
            if (phase == 0 && warp && sample.LidKey != 0) phase = 2;
            if (phase == 0)
            {
                if (state.Phase != 0) Restore(p, state);
                return warp;
            }
            bool start = state.Phase != phase || state.Lid != sample.LidKey || warp;
            if (state.Phase == 0) state.Original = p.character.transform.localScale;
            state.Phase = phase;
            state.Lid = sample.LidKey;
            p.character.anim.SetBool("IsEnteringManhole", phase == 1);
            float scale = sample.Tunnel == 0 ? 1f : sample.TunnelScale / 255f;
            p.character.transform.localScale = new Vector3(scale, scale, 1f);
            if (start)
            {
                var level = Singleton<LevelManager>.Instance?.level;
                if (level?.allManholes != null)
                    foreach (var lid in level.allManholes)
                    {
                        if (lid == null || WorldCodec.Key(WorldKey.Path(lid.transform)) != state.Lid) continue;
                        Vector2 dir = Quaternion.Euler(0, 0, sample.RotationZ) * Vector3.up;
                        if (phase == 1) lid.OnActorEnter(p);
                        else
                        {
                            lid.OnActorExit(p, dir);
                            Singleton<ParticleManager>.Instance.PlayPFX(PFXType.ExitManhole,
                                (Vector2)lid.transform.position, p.character.Color);
                        }
                        Singleton<AudioManager>.Instance.PlayOneShotAt(phase == 1 ?
                            "event:/environment/manhole_enter" : "event:/environment/manhole_exit", lid.transform.position);
                        Plugin.Log.LogInfo($"[井盖] 主机槽={sample.Id} 阶段={phase} 井={state.Lid:X8} 序号={state.Warp}");
                        return true;
                    }
                Plugin.Log.LogWarning($"[井盖] 缺少对象 {state.Lid:X8}");
            }
            return true;
        }
    }
}
