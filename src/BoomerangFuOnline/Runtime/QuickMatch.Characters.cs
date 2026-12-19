using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    internal static partial class QuickMatch
    {
        internal static Character FindChar(UIMenuLobby lobby, CharacterType t)
        {
            // ① 网格命中（原生路径，第一把走的就是这条，行为完全不变）
            if (lobby.characterGridCells != null)
            {
                for (int i = 0; i < lobby.characterGridCells.Length; i++)
                {
                    var c = lobby.characterGridCells[i];
                    if (c != null && c.currentCharacter != null && c.currentCharacter.characterType == t)
                    {
                        CharCache[t] = c.currentCharacter;
                        return c.currentCharacter;
                    }
                }
            }

            // ② 角色资产数组（2.4.69 新增）
            //
            // 网格是"柜台上摆着的样品柜"，第一把开局会把用过的两格清空；
            // gm.characters 是"仓库"，不受影响。网格 cell 里的角色本来就是 characters[i]，
            // 所以从这里拿到的就是同一个资产，CreatePlayer/SetupCharacter 只读它的
            // characterType 和 equippedHat（真正的实例是 Instantiate 出来的）。
            var gm = Singleton<GameManager>.Instance;
            var fromAssets = FindCharInAssets(gm, t);
            if (fromAssets != null)
            {
                CharCache[t] = fromAssets;
                Plugin.Log.LogInfo(
                    $"[角色兜底] {t} 网格未命中 → 角色资产数组命中（{fromAssets.characterType}），沿用这个");
                return fromAssets;
            }

            // ③ 网格的异色变体（altCharacter）——character 被 Empty() 清了，变体字段可能还活着
            if (lobby.characterGridCells != null)
            {
                for (int i = 0; i < lobby.characterGridCells.Length; i++)
                {
                    var c = lobby.characterGridCells[i];
                    if (c == null)
                    {
                        continue;
                    }
                    var alt = c.altCharacter;
                    if (alt != null && alt.characterType == t)
                    {
                        CharCache[t] = alt;
                        Plugin.Log.LogInfo($"[角色兜底] {t} 网格未命中 → 用网格[{i}]的异色变体实例");
                        return alt;
                    }
                }
            }

            // ④ 全内存搜索（2.4.70）
            //
            // 只要这次运行里还存在这个角色的**任何一个**存活实例（prefab 资产、大厅展示模型、
            // 场景里没用过的副本），就能拿它当模板用 —— SetupCharacter 只读
            // characterType 和 equippedHat，真正的模型是 Instantiate 出来的。
            // 第一把网格就命中，永远走不到这里，行为不变。
            var allChars = Resources.FindObjectsOfTypeAll<Character>();
            if (allChars != null)
            {
                Character spare = null;
                for (int i = 0; i < allChars.Length; i++)
                {
                    var c = allChars[i];
                    if (c == null || c.characterType != t)
                    {
                        continue;
                    }
                    // 跳过我们自己造的临时中间体：那个用完就销毁，不能被写进大厅槽位
                    if (c.name != null && c.name.Contains("_BfoUse"))
                    {
                        continue;
                    }
                    if (c.name != null && c.name.Contains("_BfoTemplate"))
                    {
                        if (spare == null)
                        {
                            spare = c;   // 常驻模板可以用，但让真资产优先
                        }
                        continue;
                    }
                    CharCache[t] = c;
                    Plugin.Log.LogInfo($"[角色兜底] {t} 网格/资产数组都未命中 → 全内存搜索命中（{c.name}）");
                    return c;
                }
                if (spare != null)
                {
                    CharCache[t] = spare;
                    Plugin.Log.LogInfo($"[角色兜底] {t} 网格/资产数组都未命中 → 用常驻模板（{spare.name}）");
                    return spare;
                }
            }

            // ⑤ 缓存
            Character cached;
            if (CharCache.TryGetValue(t, out cached) && cached != null)
            {
                Plugin.Log.LogInfo($"[角色兜底] {t} 网格与资产数组都没命中 → 用缓存实例");
                return cached;
            }

            return null;
        }

        /// <summary>在 GameManager.characters（全部角色资产）里按类型找。</summary>
        private static Character FindCharInAssets(GameManager gm, CharacterType t)
        {
            if (gm == null || gm.characters == null)
            {
                return null;
            }
            for (int i = 0; i < gm.characters.Length; i++)
            {
                var c = gm.characters[i];
                if (c == null)
                {
                    continue;
                }
                if (c.characterType == t)
                {
                    return c;
                }
            }
            return null;
        }

        /// <summary>
        /// 两个槽撞车时的替代角色：优先"对面本来要的那个"，其次资产数组里任意一个不同角色。
        /// </summary>
        private static Character FindCharTypeAside(CharacterType myChar, CharacterType peerChar, CharacterType avoid)
        {
            var gm = Singleton<GameManager>.Instance;

            // 先试对面本来要的那个（撞车往往只是 FindChar 落空，不是角色不存在）
            var want = FindCharInAssets(gm, peerChar);
            if (want != null && want.characterType != avoid)
            {
                return want;
            }

            // 再退一步：资产数组里第一个跟本机不同的（顺序固定，结果可预测）
            if (gm != null && gm.characters != null)
            {
                for (int i = 0; i < gm.characters.Length; i++)
                {
                    var c = gm.characters[i];
                    if (c == null || c.characterType == avoid)
                    {
                        continue;
                    }
                    return c;
                }
            }
            return null;
        }

        /// <summary>
        /// 2.25.12：给第 2 个以后的远端槽挑一个「还没被占用」的角色。
        /// 遍历 GameManager.characters（角色资产仓库），顺序固定，结果可预测。
        /// </summary>
        private static Character PickSpareChar(
            UIMenuLobby lobby, System.Collections.Generic.List<CharacterType> used)
        {
            var gm = Singleton<GameManager>.Instance;
            if (gm != null && gm.characters != null)
            {
                for (int i = 0; i < gm.characters.Length; i++)
                {
                    var c = gm.characters[i];
                    if (c != null && !used.Contains(c.characterType))
                    {
                        return c;
                    }
                }
            }
            return FindAnyChar(lobby);
        }

        private static Character FindAnyChar(UIMenuLobby lobby)
        {
            if (lobby.characterGridCells == null)
            {
                return null;
            }
            for (int i = 0; i < lobby.characterGridCells.Length; i++)
            {
                var c = lobby.characterGridCells[i];
                if (c != null && c.currentCharacter != null)
                {
                    return c.currentCharacter;
                }
            }
            return null;
        }
    }
}
