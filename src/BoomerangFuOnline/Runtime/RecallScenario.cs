using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    // 三端演练专用。先按正常按键投掷，再让三把镖在各自主人附近等距停下。
    internal static class RecallScenario
    {
        private static bool _thrown, _released, _sampled;
        private static int _placed, _began, _stopped;
        private static readonly float[] Received = new float[SlotMap.MaxSlots];
        private static readonly float[] Peak = new float[SlotMap.MaxSlots];

        internal static void Inject(PlayerInput input, float t)
        {
            input.inputThrowHeld = t >= 1.4f && t < 2f || t >= 3f && t < 3.15f || t >= 4.5f && t < 8.5f;
            if (t >= 2f && !_thrown) input.inputThrow = _thrown = true;
            else if (t >= 3.15f && !_released) input.inputThrow = _released = true;
        }

        internal static void Tick(OnlineSession session, GameManager gm, float t)
        {
            if (_sampled) return;
            bool host = session.Role == NetRole.Host;
            foreach (var p in gm.players)
            {
                int id = host ? p.playerID : SlotMap.Unmirror(p.playerID);
                int bit = 1 << id;
                if (host && t > 1.9f && t < 2.9f && (_placed & bit) == 0 && p.thrownDiscs.Count > 0)
                {
                    var disc = p.thrownDiscs[0];
                    if (disc == null) continue;
                    Vector3 pos = p.transform.position;
                    Vector2 offset = -((Vector2)pos).normalized * 9f;
                    disc.transform.position = pos + (Vector3)offset;
                    var body = disc.GetComponent<Rigidbody2D>();
                    if (body != null) body.position = disc.transform.position;
                    disc.GetComponent<InterpolatedTransform>()?.ForgetPreviousTransforms();
                    Physics2D.SyncTransforms();
                    disc.velocity = Vector2.zero;
                    disc.movement = Projectile.Movement.Free;
                    _placed |= bit;
                }
                // 客机本体没有本地实物镖，读取主机回传的蓄力，手中数量仍读取本地角色。
                float charge = p.retrieveCharge;
                if (!host && p.playerID == session.LocalPlayerId && session.LatestSnapshot != null)
                {
                    var snap = session.LatestSnapshot;
                    for (int i = 0; i < snap.PlayerCount; i++)
                        if (snap.Players[i].Id == id) charge = snap.Players[i].RetrieveTicks / 160f;
                }
                if (charge > 0f && (_began & bit) == 0)
                {
                    _began |= bit;
                    Plugin.Log.LogInfo($"[召回起步] 槽={id} 秒={t:F2} 蓄力={charge:F3}");
                }
                if (t < 4.35f && t > 3.6f && charge == 0f && p.HasDiscs == 0 && (_began & bit) != 0)
                    _stopped |= bit;
                if (t > 4.4f) Peak[id] = Mathf.Max(Peak[id], charge);
                if (t > 4.5f && p.HasDiscs > 0 && Received[id] == 0f) Received[id] = t - 4.5f;
                if (t >= 9f)
                    Plugin.Log.LogInfo($"[召回核对] 槽={id} 短按松开={(_stopped & bit) != 0} 长按峰值={Peak[id]:F3} 手中={p.HasDiscs} 蓄力={charge:F3} 耗时={Received[id]:F2} 摆位={_placed}");
            }
            if (t >= 9f) _sampled = true;
        }
    }
}
