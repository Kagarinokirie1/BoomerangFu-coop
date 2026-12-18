using System;
using System.Collections;
using System.Collections.Generic;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    public sealed partial class NetSyncBehaviour
    {
        /// <summary>列出本机每个角色身上的 SpriteRenderer，用来定位"举着镖"到底是谁。</summary>
        private void DumpVisual()
        {
            var gm = Singleton<GameManager>.Instance;
            if (gm == null || gm.players == null)
            {
                return;
            }

            for (int i = 0; i < gm.players.Count; i++)
            {
                var p = gm.players[i];
                if (p == null)
                {
                    continue;
                }

                var role = p.GetComponent<RemoteInputSource>() != null ? "代理" : "本体";
                var sb = new System.Text.StringBuilder();
                sb.Append($"[视觉诊断] {(Session.Role == NetRole.Host ? "Host" : "Client")} ");
                sb.Append($"{role} #{p.playerID} {p.name} ");

                // 无条件列出所有 Renderer（含未启用的），带 enabled 状态和层级路径，
                // 这样才能看出"举着的镖"到底是哪个对象、有没有被关掉。
                var renderers = p.GetComponentsInChildren<Renderer>(true);
                sb.Append($" Renderer×{renderers.Length}:");
                for (int k = 0; k < renderers.Length && k < 14; k++)
                {
                    var rr = renderers[k];
                    if (rr == null)
                    {
                        continue;
                    }
                    sb.Append($" [{rr.name}/{(rr.enabled ? "ON" : "off")}]");
                }

                // 回读 Animator 里真实的参数值：确认 HasDiscs 到底有没有写进动画状态机
                string animDiscs = "?";
                string animRetrieving = "?";
                try
                {
                    if (p.character != null && p.character.anim != null)
                    {
                        animDiscs = p.character.anim.GetInteger("HasDiscs").ToString();
                        animRetrieving = p.character.anim.GetBool("IsRetrieving").ToString();
                    }
                }
                catch { }

                sb.Append($" 飞行镖={p.thrownDiscs?.Count ?? 0} 手里={p.HasDiscs}");
                sb.Append($" 动画HasDiscs={animDiscs} IsRetrieving={animRetrieving}");

                // 朝向诊断：Player 本体和角色模型可能各有一套旋转，差 90 度就是从这里来的
                float bodyZ = p.transform.eulerAngles.z;
                string charZ = "?";
                string charLocalZ = "?";
                try
                {
                    if (p.character != null)
                    {
                        charZ = p.character.transform.eulerAngles.z.ToString("F1");
                        charLocalZ = p.character.transform.localEulerAngles.z.ToString("F1");
                    }
                }
                catch { }
                sb.Append($" 本体Z={bodyZ:F1} 模型Z={charZ} 模型LocalZ={charLocalZ}");

                // 把 Animator 的全部参数打一遍（只打前两次），朝向差异只能从这里看
                try
                {
                    if (p.character != null && p.character.anim != null && _animDumpCount < 2)
                    {
                        var anim = p.character.anim;
                        var prms = anim.parameters;
                        var asb = new System.Text.StringBuilder();
                        asb.Append($"[动画参数] {(Session.Role == NetRole.Host ? "Host" : "Client")} #{p.playerID} {p.name}:");
                        for (int q = 0; q < prms.Length; q++)
                        {
                            var pr = prms[q];
                            switch (pr.type)
                            {
                                case AnimatorControllerParameterType.Bool:
                                    asb.Append($" {pr.name}={anim.GetBool(pr.name)}");
                                    break;
                                case AnimatorControllerParameterType.Int:
                                    asb.Append($" {pr.name}={anim.GetInteger(pr.name)}");
                                    break;
                                case AnimatorControllerParameterType.Float:
                                    asb.Append($" {pr.name}={anim.GetFloat(pr.name):F2}");
                                    break;
                            }
                        }
                        Plugin.Log.LogInfo(asb.ToString());
                        _animDumpCount++;
                    }
                }
                catch { }
                Plugin.Log.LogInfo(sb.ToString());
            }
        }

        /// <summary>主机侧：这个玩家当前是不是在动（用来驱动代理的 MoveSpeed）。</summary>
        private static bool IsMoving(Player p)
        {
            if (p == null)
            {
                return false;
            }
            try
            {
                if (p.character != null && p.character.anim != null)
                {
                    return p.character.anim.GetFloat("MoveSpeed") > 0.1f;
                }
            }
            catch { }
            return false;
        }

        private static Player FindPlayer(GameManager gm, int playerId)
        {
            if (gm.players == null)
            {
                return null;
            }
            for (int i = 0; i < gm.players.Count; i++)
            {
                if (gm.players[i] != null && gm.players[i].playerID == playerId)
                {
                    return gm.players[i];
                }
            }
            return null;
        }
    }
}
