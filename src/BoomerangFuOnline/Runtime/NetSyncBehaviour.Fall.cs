using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    public sealed partial class NetSyncBehaviour
    {
        private static readonly System.Reflection.MethodInfo SaveFall =
            AccessTools.Method(typeof(Player), "FallSaved");

        // 只在消费主机状态的这次调用内放行。原版 Player.StartFall 会先进入 Actor 再改表情。
        internal static bool ApplyingFall { get; private set; }

        private static void BeginFall(Player player)
        {
            ApplyingFall = true;
            try { player.StartFall(); }
            finally { ApplyingFall = false; }
        }

        // 本机和远端都用各自的回放帧，保持原版落水、坠崖分支及空中移动。
        private bool ApplyFall(Player player, PlayerState frame, Vector3 pos)
        {
            if (player.actorState == Actor.ActorState.Dead || !Session.WorldReady ||
                Singleton<GameManager>.Instance.gameState != GameManager.GameState.Playing) return false;
            var state = (Actor.ActorState)frame.ActorState;
            if (state == Actor.ActorState.Falling)
            {
                // 本体已经反向冲刺脱险时，旧下坠帧不能第二次启动动画。主机拒绝时仍由死亡消息收尾。
                if (player.playerID == Session.LocalPlayerId && player.IsDashing &&
                    player.actorState == Actor.ActorState.Alive) return true;
                if (player.playerID == Session.LocalPlayerId && Time.realtimeSinceStartup < _selfSnapIgnoreUntil ||
                    _proxySnapIgnoreUntil.TryGetValue(player.playerID, out var until) && Time.realtimeSinceStartup < until)
                    return true;
                pos.z = player.transform.position.z;
                // 本人从延迟行走切到实时下坠时通常落后两格。分两三帧追上，先到达判定点再
                // 启动下坠，避免旧位置还在岸上导致原版当帧自动救回。大偏差仍立刻纠正。
                float gap = Vector2.Distance(player.transform.position, pos);
                bool approaching = player.playerID == Session.LocalPlayerId &&
                    player.actorState == Actor.ActorState.Alive && gap > 1.1f && gap <= 4f;
                if (approaching) pos = Vector3.MoveTowards(player.transform.position, pos, 1.1f);
                player.transform.position = pos;
                var body = player.GetComponent<Rigidbody2D>();
                if (body != null) body.position = pos;
                if (!approaching && player.actorState == Actor.ActorState.Alive) BeginFall(player);
                return true;
            }
            if (player.actorState != Actor.ActorState.Falling) return false;
            if (state != Actor.ActorState.Alive) return true;

            // 冲刺或瞬移在原版宽限期内救回玩家。不能等到下一次复活才清除下坠。
            SaveFall.Invoke(player, null);
            if (player.actorState == Actor.ActorState.Falling)
            {
                ResetFallState(player, "主机确认脱险");
                player.actorState = Actor.ActorState.Alive;
                player.character.anim.SetBool("IsFalling", false);
            }
            return false;
        }
    }
}
