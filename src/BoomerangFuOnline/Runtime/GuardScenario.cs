using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 专门测试主机在 Attack 返回当帧的补判。瞬时防御检查后移开目标，避免随后状态
    // 已解除的真实物理接触影响结论。护盾阶段持续保留接触，等原版物理和快照一起完成。
    internal static class GuardScenario
    {
        private static readonly string[] Cases = { "凿冰", "冲刺", "格挡", "护盾" };
        private static int _step;
        private static bool _finished, _blink;
        private static Vector2 _origin, _safe;
        internal static void Tick(OnlineSession s, GameManager gm, float t)
        {
            if (_finished || !s.WorldReady) return;
            bool host = s.Role == NetRole.Host;
            var a = gm.players.Find(p => p && (host ? p.playerID : SlotMap.Unmirror(p.playerID)) == 1);
            var b = gm.players.Find(p => p && (host ? p.playerID : SlotMap.Unmirror(p.playerID)) == 2);
            if (!a || !b) return;
            if (host && _step < Cases.Length && t >= 3f + 1.4f * _step)
            {
                if (_step == 0) { _origin = a.transform.position; _safe = b.transform.position; }
                ScenarioCheck.Place(a, _origin);
                ScenarioCheck.Place(b, _origin + Vector2.right * 1.6f);
                a.RotateSnapTo(Vector2.right);
                b.RotateSnapTo(Vector2.left);
                b.IsInvulnerable = false;
                if (_step == 0) a.IsFrozen = true;
                if (_step == 1) b.IsDashing = true;
                if (_step == 2) b.IsAttacking = true;
                if (_step == 3) b.StartShield();
                Physics2D.SyncTransforms();
                bool ok = a.Attack();
                Plugin.Log.LogInfo($"[防御核对] 条件={Cases[_step]} 返回={ok} 出刀={a.IsAttacking} 目标={b.actorState} 冲刺={b.IsDashing} 格挡={b.IsAttacking} 冻结={a.IsFrozen}");
                if (_step != 3)
                {
                    // 沿突进方向只退八格仍可能在下一物理步中刀，检查完当帧就收刀并回出生点。
                    a.IsAttacking = false;
                    ScenarioCheck.Place(b, _safe);
                    a.IsFrozen = b.IsDashing = b.IsAttacking = false;
                    Physics2D.SyncTransforms();
                }
                _step++;
            }
            if (t > 7.2f && !b.character.IsVisible) _blink = true;
            if (t < 9f) return;
            _finished = true;
            Plugin.Log.LogInfo($"[防御结果] 攻方={a.actorState} 守方={b.actorState} 余盾={b.IsShielded} 可见={a.character.IsVisible && b.character.IsVisible} 破盾闪烁={_blink} 观察槽={(host ? 0 : SlotMap.MySlotInHostView)}");
        }
    }
}