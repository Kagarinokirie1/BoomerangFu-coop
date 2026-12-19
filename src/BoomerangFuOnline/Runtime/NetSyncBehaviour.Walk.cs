using UnityEngine;
using BoomerangFuOnline.Net;

namespace BoomerangFuOnline.Runtime
{
    public sealed partial class NetSyncBehaviour
    {
        // 只调整自己走路的显示位置。普通步行也能超过 12 格/秒，不能在加速途中
        // 突然从最新位置切到较旧的回放帧。速度只用来估计尚未确认的输入距离。
        private bool PredictWalk(Player self, PlayerState replay, ref Vector3 target)
        {
            var s = Session;
            if (!s.WorldReady || s.LastSnapshotAt <= 0 ||
                Time.realtimeSinceStartup - s.LastSnapshotAt > 0.15f ||
                self.actorState != Actor.ActorState.Alive || self.IsDashing || self.isLunging ||
                self.IsAiming || self.IsFrozen || self.IsAttacking || self.IsStunned || self.IsInManhole ||
                self.retrieveCharge > 0 || Time.realtimeSinceStartup < _locals[self.playerID].DashUntil ||
                Singleton<GameManager>.Instance.gameState != GameManager.GameState.Playing) return false;
            if (!TryGetLatestState(replay.Id, out var state) ||
                state.ActorState != (byte)Actor.ActorState.Alive ||
                state.TeleportSeq != replay.TeleportSeq || state.WarpSeq != replay.WarpSeq ||
                state.Tunnel != 0 || replay.Tunnel != 0 ||
                ((state.Ext | replay.Ext) & (1 | 8 | 16)) != 0) return false;
            var origin = new Vector2(state.X, state.Y);
            target.x = origin.x;
            target.y = origin.y;
            // 击退、出场和远端已经开始蓄力或召回时，跟随最新确认位置，不向前推算。
            var velocity = new Vector2(state.VX, state.VY);
            if (velocity.sqrMagnitude > 400f || !self.canWalk || self.isSpawningIn ||
                (state.Flags & (4 | 16)) != 0) return true;
            var move = s.WalkFor(self.playerID).Integrate(state.InputAck, Time.realtimeSinceStartup, InputInterval);
            if (((PowerupType)state.Powerup).HasPowerup(PowerupType.ReverseInputs)) move = -move;
            var lead = Vector2.ClampMagnitude(move * Mathf.Clamp(velocity.magnitude, 4f, 9f), 0.45f);
            if (lead.sqrMagnitude > 0.0001f)
            {
                int layer = LayerMask.NameToLayer("Obstacle");
                if (layer < 0 || Physics2D.CircleCast(origin, 0.4f, lead.normalized, lead.magnitude, 1 << layer))
                    lead = Vector2.zero;
            }
            target.x = origin.x + lead.x;
            target.y = origin.y + lead.y;
            return true;
        }
    }
}
