using System.Collections.Generic;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    [HarmonyPatch(typeof(GameManager), "GetCharacterPrefab")]
    internal static class CharacterPrefabFallbackPatch
    {
        private static readonly Dictionary<CharacterType, Character> Templates =
            new Dictionary<CharacterType, Character>();

        /// <summary>
        /// 上一次为兜底造的"中间体"。游戏会在 Player.SetupCharacter 里立刻 Instantiate 它，
        /// 用完必须销毁 —— 否则它就带着 (0,0) 坐标、active 状态站在地图正中间，
        /// 看起来就是一个半透明的"幽灵"（2.4.71 实测就是它）。
        /// </summary>
        private static Character _pending;
        private static Transform _staging;

        /// <summary>由 Player.SetupCharacter 的 Postfix 调用：中间体已用完，销毁。</summary>
        public static void ConsumePending()
        {
            if (_pending == null)
            {
                return;
            }
            var go = _pending.gameObject;
            _pending = null;
            try
            {
                go.SetActive(false);
                UnityEngine.Object.Destroy(go);
            }
            catch { }
        }

        private static void DropPending()
        {
            ConsumePending();
        }

        private static void Postfix(CharacterType type, ref Character __result)
        {
            try
            {
                if (__result != null)
                {
                    // 第一把：原生有效，顺手存一份良品模板
                    Remember(type, __result);
                    // 仅演练时让首局也覆盖后续关卡预制件缺失的路径。
                    if (!Runtime.ScenarioCheck.TestTemplate || !Templates.ContainsKey(type)) return;
                }

                DropPending();

                var fromTemplate = SpawnFromTemplate(type);
                if (fromTemplate != null)
                {
                    _pending = fromTemplate;
                    __result = fromTemplate;
                    Plugin.Log.LogInfo($"[角色兜底] GetCharacterPrefab({type}) 原生为空 → 用自建常驻模板（中间体用完即销毁）");
                    return;
                }

                var pick = Search(type);
                if (pick != null)
                {
                    var inst = Sanitized(pick);
                    _pending = inst;
                    __result = inst;
                    Plugin.Log.LogInfo(
                        $"[角色兜底] GetCharacterPrefab({type}) 原生为空 → 内存命中并已归一化（源={pick.name}）");
                    return;
                }

                Plugin.Log.LogWarning($"[角色兜底] GetCharacterPrefab({type}) 原生为空，模板与内存都没有");
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[角色兜底] GetCharacterPrefab 兜底失败：" + ex.Message);
            }
        }

        /// <summary>原生有效时复制一份模板存起来（每种角色一次）。</summary>
        private static void Remember(CharacterType type, Character source)
        {
            Character exist;
            if (Templates.TryGetValue(type, out exist) && exist != null)
            {
                return;
            }
            try
            {
                var clone = UnityEngine.Object.Instantiate(source);
                clone.name = source.name + "_BfoTemplate";
                clone.transform.position = new Vector3(9999f, 9999f, 0f);
                UnityEngine.Object.DontDestroyOnLoad(clone.gameObject);
                clone.gameObject.SetActive(false);
                Templates[type] = clone;
                Plugin.Log.LogInfo($"[角色兜底] 已建常驻模板 {type}（源={source.name}）");
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning($"[角色兜底] 建模板失败 {type}：" + ex.Message);
            }
        }

        /// <summary>扫掉所有残留的兜底副本（2.4.76）。开局前清一次，防止跨局累积。</summary>
        public static void CleanupOrphans()
        {
            try
            {
                var all = Resources.FindObjectsOfTypeAll<Character>();
                if (all == null)
                {
                    return;
                }
                int n = 0;
                for (int i = 0; i < all.Length; i++)
                {
                    var c = all[i];
                    if (c == null || c.name == null)
                    {
                        continue;
                    }
                    if (!c.name.Contains("_BfoTmp") && !c.name.Contains("_BfoUse"))
                    {
                        continue;
                    }
                    // 玩家身上挂着的角色（actor != null）一律不动；
                    // 被克隆过的玩家模型名字带 (Clone)，也不动。
                    bool hasActor;
                    try
                    {
                        hasActor = c.actor != null;
                    }
                    catch
                    {
                        hasActor = true;
                    }
                    if (hasActor || c.name.Contains("(Clone)"))
                    {
                        continue;
                    }
                    var go = c.gameObject;
                    if (go == null || !go.scene.IsValid())
                    {
                        continue;
                    }
                    UnityEngine.Object.Destroy(go);
                    n++;
                }
                if (n > 0)
                {
                    Plugin.Log.LogInfo($"[角色兜底] 开局前清掉 {n} 个残留副本");
                }
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[角色兜底] 清理残留失败：" + ex.Message);
            }
        }

        private static Character SpawnFromTemplate(CharacterType type)
        {
            Character tpl;
            if (!Templates.TryGetValue(type, out tpl) || tpl == null)
            {
                return null;
            }
            return Sanitized(tpl);
        }

        /// <summary>
        /// 复制一份并洗成 prefab 状态：位置归零、旋转单位、缩放 1、激活。
        /// 世界坐标必须归零 —— 否则 Instantiate(x, appearance) 会把模型甩到玩家几千格之外。
        /// </summary>
        private static Character Sanitized(Character source)
        {
            // 中转体必须 activeSelf=true 供原版克隆，但自身不能参与渲染或更新。
            if (_staging == null)
            {
                var holder = new GameObject("联机角色临时模板");
                holder.SetActive(false);
                UnityEngine.Object.DontDestroyOnLoad(holder);
                _staging = holder.transform;
            }
            var inst = UnityEngine.Object.Instantiate(source, _staging, false);
            inst.name = source.name + "_BfoTmp";
            inst.transform.position = Vector3.zero;
            inst.transform.rotation = Quaternion.identity;
            inst.transform.localScale = Vector3.one;
            inst.gameObject.SetActive(true);
            // 玩家和诱饵建模结束就释放。其他调用方没有清理回调，延后销毁不可见的中转体。
            try
            {
                UnityEngine.Object.Destroy(inst.gameObject, 1f);
            }
            catch { }
            return inst;
        }

        /// <summary>内存搜索：优先"不在场景里的资产"，其次 activeSelf 的，最后随便。</summary>
        private static Character Search(CharacterType type)
        {
            var all = Resources.FindObjectsOfTypeAll<Character>();
            if (all == null)
            {
                return null;
            }

            Character asset = null;
            Character activeSelf = null;
            Character any = null;

            for (int i = 0; i < all.Length; i++)
            {
                var c = all[i];
                if (c == null || c.characterType != type)
                {
                    continue;
                }
                if (c.name != null && (c.name.Contains("_BfoTmp") || c.name.Contains("_BfoTemplate")))
                {
                    continue;   // 我们自己的模板/中间体，不要再拿来当源（玩家的克隆体不放行会被漏掉，靠 (Clone) 区分）
                }

                bool inScene;
                try
                {
                    inScene = c.gameObject.scene.IsValid();
                }
                catch
                {
                    inScene = true;
                }

                bool selfActive;
                try
                {
                    selfActive = c.gameObject.activeSelf;
                }
                catch
                {
                    selfActive = false;
                }

                if (!inScene && asset == null)
                {
                    asset = c;
                    continue;
                }
                if (selfActive && activeSelf == null)
                {
                    activeSelf = c;
                }
                if (any == null)
                {
                    any = c;
                }
            }

            if (asset != null)
            {
                return asset;
            }
            return activeSelf != null ? activeSelf : any;
        }
    }

    [HarmonyPatch(typeof(Decoy), "SetupCharacter")]
    internal static class DecoyTemplateCleanupPatch
    {
        private static void Finalizer() => CharacterPrefabFallbackPatch.ConsumePending();
    }
}
