using System.Collections.Generic;
using System.Text;
using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    internal static partial class DiscSync
    {
        /// <summary>
        /// 克隆 prefab、拆掉逻辑、只留渲染和动画。
        /// </summary>
        private static Shadow CreateShadow(int ownerId)
        {
            try
            {
                return CreateShadowInner(ownerId);
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogError($"[镖同步] 造影子镖失败 owner={ownerId}：" + ex);
                return null;
            }
        }

        private static Shadow CreateShadowInner(int ownerId)
        {
            var gm = Singleton<GameManager>.Instance;
            if (gm == null)
            {
                return null;
            }

            var owner = FindPlayer(SlotMap.Mirror(ownerId));
            // Player.discPrefab 是 GameObject，GameManager.discPrefab 是 Disc 组件，统一成 GameObject
            GameObject prefabGo = null;
            if (owner != null && owner.discPrefab != null)
            {
                prefabGo = owner.discPrefab;
            }
            else if (gm.discPrefab != null)
            {
                prefabGo = gm.discPrefab.gameObject;
            }
            if (prefabGo == null)
            {
                Plugin.Log.LogWarning("[镖同步] 找不到 discPrefab");
                return null;
            }

            // 克隆出来是 inactive 的（源 prefab 本身不激活），拆完再开，OnEnable 就不会跑逻辑
            var go = Object.Instantiate(prefabGo);
            go.name = "RemoteDiscShadow_" + ownerId;

            Renderer main = null;
            Animator anim = null;
            var disc = go.GetComponent<Disc>();
            GameObject goldenPfx = null;
            GameObject goldenSpawnPfx = null;
            if (disc != null)
            {
                main = disc.discRenderer;
                anim = disc.discAnimator;
                // prefab 是按金镖配的：Disc_Golden 材质、金色发光图层默认都开着。
                // 不关的话，所有影子镖都会顶着一圈金光。
                goldenPfx = disc.goldenDiscPFX;
                goldenSpawnPfx = disc.goldenDiscSpawnPFX;
            }

            // 逻辑层全拆
            StripLogic(go);

            bool KeepGoldenFx(GameObject candidate)
            {
                if (candidate == null)
                {
                    return false;
                }
                if (goldenPfx != null &&
                    (candidate == goldenPfx || candidate.transform.IsChildOf(goldenPfx.transform)))
                {
                    return true;
                }
                if (goldenSpawnPfx != null &&
                    (candidate == goldenSpawnPfx || candidate.transform.IsChildOf(goldenSpawnPfx.transform)))
                {
                    return true;
                }
                return false;
            }

            // 特效层全拆：那条贯穿全场的白条就是 Telekinesis:Pushwave 的粒子/线
            foreach (var ps in go.GetComponentsInChildren<ParticleSystem>(true))
            {
                if (ps != null && ps.gameObject != go && !KeepGoldenFx(ps.gameObject))
                {
                    Object.Destroy(ps.gameObject);
                }
            }
            foreach (var lr in go.GetComponentsInChildren<LineRenderer>(true))
            {
                if (lr != null && lr.gameObject != go && !KeepGoldenFx(lr.gameObject))
                {
                    Object.Destroy(lr.gameObject);
                }
            }
            foreach (var tr in go.GetComponentsInChildren<TrailRenderer>(true))
            {
                if (tr != null && tr.gameObject != go && !KeepGoldenFx(tr.gameObject))
                {
                    Object.Destroy(tr.gameObject);
                }
            }

            if (main == null)
            {
                var srs = go.GetComponentsInChildren<SpriteRenderer>(true);
                for (int i = 0; i < srs.Length; i++)
                {
                    if (srs[i] != null)
                    {
                        main = srs[i];
                        break;
                    }
                }
            }
            if (anim == null)
            {
                anim = go.GetComponentInChildren<Animator>(true);
            }

            if (goldenPfx != null)
            {
                goldenPfx.SetActive(false);
            }
            if (goldenSpawnPfx != null)
            {
                goldenSpawnPfx.SetActive(false);
            }

            go.SetActive(true);

            // 补拖尾（见 Shadow.Trail 的注释）。颜色先给白，染色时再跟着主渲染同步。
            ParticleSystem trail = null;
            try
            {
                var pm = Singleton<ParticleManager>.Instance;
                if (pm != null)
                {
                    trail = pm.PlayPFX(PFXType.DiscTrail, go.transform.position, TrailTint(Color.white), go.transform);
                }
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[镖同步] 造拖尾失败（不影响镖本体）：" + ex.Message);
            }

            if (_ownerDumped.Add(ownerId))
            {
                DumpAppearance(go, ownerId, main, anim);
            }

            Plugin.Log.LogInfo($"[镖同步] 为玩家 {ownerId} 造影子镖（主渲染={(main != null ? main.name : "无")}）");
            return new Shadow
            {
                Go = go,
                Main = main,
                Animator = anim,
                Applied = new Color(-1f, -1f, -1f, -1f),
                GoldenPfx = goldenPfx,
                GoldenSpawnPfx = goldenSpawnPfx,
                Trail = trail,
                OwnerId = ownerId,
            };
        }

        /// <summary>
        /// 拆掉会跑逻辑/会碰撞的东西。
        ///
        /// 注意 InterpolatedTransformUpdater 这一类"运行时才挂上去"的脚本：
        /// Instantiate 触发 Awake 时它可能还没出现在层级里，第一轮会漏掉，
        /// 所以影子镖用到第二帧时还要再扫一遍（Shadow.Swept）。
        /// 漏掉它的后果是它每帧去碰已经被销毁的 InterpolatedTransform，刷一堆异常。
        /// </summary>
        private static void StripLogic(GameObject go)
        {
            foreach (var mb in go.GetComponentsInChildren<MonoBehaviour>(true))
            {
                if (mb != null)
                {
                    Object.Destroy(mb);
                }
            }
            foreach (var col in go.GetComponentsInChildren<Collider2D>(true))
            {
                if (col != null)
                {
                    Object.Destroy(col);
                }
            }
            foreach (var rb in go.GetComponentsInChildren<Rigidbody2D>(true))
            {
                if (rb != null)
                {
                    Object.Destroy(rb);
                }
            }
        }

        /// <summary>
        /// 2.17.6：从 GameManager.discPrefab（Disc 组件）的公开粒子字段克隆一份，挂到影子镖下面。
        /// 只用于层级里拿不到的粒子（目前是 drillingPFX）。找不到就返回 null，不影响其它表现。
        /// </summary>
        private static ParticleSystem ClonePrefabPfx(GameObject host, string which, out string why)
        {
            try
            {
                why = "";
                var gm = Singleton<GameManager>.Instance;
                if (gm == null)
                {
                    why = "GameManager 空";
                    return null;
                }
                if (gm.discPrefab == null)
                {
                    why = "discPrefab 空";
                    return null;
                }
                if (host == null)
                {
                    why = "host 空";
                    return null;
                }
                ParticleSystem tpl = null;
                if (which == "drill")
                {
                    tpl = gm.discPrefab.drillingPFX;
                }
                if (tpl == null)
                {
                    why = "prefab.drillingPFX 空";
                    return null;
                }
                var go = Object.Instantiate(tpl.gameObject, host.transform);
                go.name = "BfoClone_" + which;
                go.transform.localPosition = Vector3.zero;
                go.transform.localRotation = Quaternion.identity;
                var ps = go.GetComponent<ParticleSystem>();
                if (ps == null)
                {
                    Object.Destroy(go);
                    return null;
                }
                go.SetActive(false);
                return ps;
            }
            catch (System.Exception ex) { why = ex.Message; return null; }
        }
    }
}
