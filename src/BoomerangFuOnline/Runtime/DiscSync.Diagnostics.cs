using System.Collections.Generic;
using System.Text;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    internal static partial class DiscSync
    {
        /// <summary>把克隆身上还剩什么打一次，出问题时靠这份清单定位。</summary>
        private static void DumpAppearance(GameObject go, int ownerId, Renderer main, Animator anim)
        {
            var sb = new StringBuilder($"[镖同步诊断] owner {ownerId} 克隆外观:");
            var srs = go.GetComponentsInChildren<SpriteRenderer>(true);
            for (int i = 0; i < srs.Length; i++)
            {
                var sr = srs[i];
                if (sr == null)
                {
                    continue;
                }
                sb.Append('<');
                sb.Append(sr.name);
                sb.Append(sr.enabled ? ' ' : '*');
                sb.Append(':');
                sb.Append(sr.sprite != null ? sr.sprite.name : "无图");
                sb.Append('/');
                sb.Append(sr.sharedMaterial != null ? sr.sharedMaterial.name : "无材质");
                sb.Append('/');
                sb.Append(sr.sortingLayerName);
                sb.Append('#');
                sb.Append(sr.sortingOrder);
                sb.Append(sr.flipX || sr.flipY ? "/flip" : "");
                sb.Append("> ");
            }
            sb.Append($"| 缩放={go.transform.localScale}");
            if (main != null)
            {
                sb.Append($"| 主渲染={main.GetType().Name}:{main.name}");
                sb.Append($"[mat={(main.sharedMaterial != null ? main.sharedMaterial.name : "无")}");
                sb.Append($"/shader={(main.sharedMaterial != null && main.sharedMaterial.shader != null ? main.sharedMaterial.shader.name : "无")}");
                sb.Append($"/layer={(main is SpriteRenderer msr ? msr.sortingLayerName : main.sortingLayerName)}#{main.sortingOrder}");
                sb.Append($"/enabled={main.enabled}]");
            }
            else
            {
                sb.Append("| 主渲染=无");
            }
            sb.Append($"| Animator={(anim != null ? anim.runtimeAnimatorController != null ? anim.runtimeAnimatorController.name : "无控制器" : "无")}");
            Plugin.Log.LogInfo(sb.ToString());
        }

        private static Player FindPlayer(int playerId)
        {
            var gm = Singleton<GameManager>.Instance;
            if (gm == null || gm.players == null)
            {
                return null;
            }
            for (int i = 0; i < gm.players.Count; i++)
            {
                var p = gm.players[i];
                if (p != null && p.playerID == playerId)
                {
                    return p;
                }
            }
            return null;
        }

        // ───────────────────────── 自检（不依赖比赛） ─────────────────────────

        private static GameObject _selfTestGo;
        private static int _selfTestWait;

        /// <summary>
        /// 不依赖比赛状态，直接克隆一次 prefab 并检查拆得干不干净。
        /// 用完删掉 —— 这是给"镖外观"这条线留的自检口，下次再改也能一眼看出结果。
        /// </summary>
        public static void SelfTest()
        {
            if (_selfTestGo != null)
            {
                return;
            }
            var sh = CreateShadowInner(0);
            if (sh == null || sh.Go == null)
            {
                Plugin.Log.LogError("[镖同步自检] 克隆失败，见上面的异常");
                return;
            }
            sh.Go.SetActive(false);   // 自检时不摆到画面上
            DumpAppearance(sh.Go, 0, sh.Main, sh.Animator);
            _selfTestGo = sh.Go;
            _selfTestWait = 0;
            Plugin.Log.LogInfo("[镖同步自检] 克隆完成，等两帧后再数一次（Destroy 是延迟到帧末生效的）");
        }

        internal static void SelfTestTick()
        {
            if (_selfTestGo == null)
            {
                return;
            }
            _selfTestWait++;
            if (_selfTestWait == 2)
            {
                // 复刻正式流程里的第二轮清扫
                StripLogic(_selfTestGo);
                return;
            }
            if (_selfTestWait < 3)
            {
                return;
            }
            var go = _selfTestGo;
            _selfTestGo = null;
            if (go == null)
            {
                return;
            }
            Plugin.Log.LogInfo(
                "[镖同步自检] 拆完后的残留：MonoBehaviour=" +
                go.GetComponentsInChildren<MonoBehaviour>(true).Length +
                " Collider2D=" + go.GetComponentsInChildren<Collider2D>(true).Length +
                " Rigidbody2D=" + go.GetComponentsInChildren<Rigidbody2D>(true).Length +
                " ParticleSystem=" + go.GetComponentsInChildren<ParticleSystem>(true).Length +
                " TrailRenderer=" + go.GetComponentsInChildren<TrailRenderer>(true).Length +
                " LineRenderer=" + go.GetComponentsInChildren<LineRenderer>(true).Length +
                " SpriteRenderer=" + go.GetComponentsInChildren<SpriteRenderer>(true).Length +
                " Animator=" + go.GetComponentsInChildren<Animator>(true).Length);
            foreach (var mb in go.GetComponentsInChildren<MonoBehaviour>(true))
            {
                Plugin.Log.LogInfo("[镖同步自检] 残留脚本：" + mb.GetType().Name + " @ " + mb.gameObject.name);
            }
            Object.Destroy(go);
        }

        private static void DestroyAll()
        {
            if (_shadows.Count == 0)
            {
                return;
            }
            foreach (var kv in _shadows)
            {
                if (kv.Value != null)
                {
                    ReleaseTrail(kv.Value);
                    if (kv.Value.Go != null)
                    {
                        Object.Destroy(kv.Value.Go);
                    }
                }
            }
            _shadows.Clear();
            _lastSeq = -1;
            // 换局要重新对齐：新一局的编号又从 0/-1 开始
        }
    }
}
