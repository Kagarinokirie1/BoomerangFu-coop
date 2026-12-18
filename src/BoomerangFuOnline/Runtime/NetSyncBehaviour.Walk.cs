using UnityEngine;
using BoomerangFuOnline.Net;

namespace BoomerangFuOnline.Runtime
{
    public sealed partial class NetSyncBehaviour
    {
        // 主机给出的最近坐标作为基准。限制在普通行走的短距离内，不重跑会改变状态的游戏方法。
        private bool PredictWalk(Player self, ref Vector3 target)
        {
            var s = Session;
            if (s.RttMs < 35 || !s.WorldReady || s.LastSnapshotAt <= 0 ||
                Time.realtimeSinceStartup - s.LastSnapshotAt > 0.15f ||
                self.actorState != Actor.ActorState.Alive || self.IsDashing || self.isLunging ||
                self.IsAiming || self.IsFrozen || self.IsAttacking || self.IsStunned || self.IsInManhole ||
                self.retrieveCharge > 0 || Time.realtimeSinceStartup < _dashLeadUntil ||
                Singleton<GameManager>.Instance.gameState != GameManager.GameState.Playing) return false;
            if (!TryGetLatestState(SlotMap.MySlotInHostView, out var state) ||
                state.ActorState != (byte)Actor.ActorState.Alive || (state.Ext & 16) != 0) return false;
            var velocity = new Vector2(state.VX, state.VY);
            if (velocity.sqrMagnitude > 144f) return false;
            var origin = new Vector2(state.X, state.Y);
            var move = s.Walk.Integrate(state.InputAck, Time.realtimeSinceStartup);
            var lead = Vector2.ClampMagnitude(move * Mathf.Clamp(velocity.magnitude, 3f, 9f), 0.45f);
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
