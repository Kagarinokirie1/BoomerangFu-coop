using System.Text;
using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 【只读诊断】槽位 / 角色来源追踪（2.4.68 新增）。
    ///
    /// 目的只有一个：把"重开一把之后角色不一致"的四个数据源同时打出来，不改任何状态。
    ///   1) 大厅 6 个槽：playerID / readyState / playerType / character / 是否显示
    ///   2) Prepare 的入参 + FindChar 命中的是哪条路（网格 / prefab / 回退 FindAnyChar）
    ///   3) MatchConfig 下发的 ids/types 原文（主机）与收到的原文（客机）
    ///   4) 每个 Player 建立后的 playerID + 角色（两边都打）
    ///
    /// 规矩：这里不许写任何字段、不许调任何会改状态的方法。全是读操作 + 日志。
    /// </summary>
    internal static class SlotDiag
    {
        private static OnlineSession Sess
        {
            get { return Plugin.Instance != null ? Plugin.Instance.Session : null; }
        }

        public static string CharName(Character c)
        {
            return c == null ? "无角色" : c.characterType.ToString();
        }

        public static string SessionLine()
        {
            var s = Sess;
            if (s == null)
            {
                return "session=null";
            }
            return $"role={s.Role} conn={s.Connected} localSlot={s.LocalPlayerId} remoteSlot={s.RemotePlayerId} " +
                   $"myChar={Runtime.QuickMatch.MyChar} hasRemoteLobby={s.HasRemoteLobby} remoteLobbyChar={s.RemoteLobbyChar}";
        }

        public static UIMenuLobby Lobby()
        {
            var ui = Singleton<UIManager>.Instance;
            return ui != null ? ui.GetMenu(UIMenuBase.MenuType.Lobby) as UIMenuLobby : null;
        }

        /// <summary>大厅全槽快照。单行，方便 grep。</summary>
        public static void DumpLobby(string tag)
        {
            DumpLobby(tag, null);
        }

        public static void DumpLobby(string tag, UIMenuLobby lobby)
        {
            try
            {
                if (lobby == null)
                {
                    lobby = Lobby();
                }
                var sb = new StringBuilder();
                sb.Append($"[槽位诊断] 大厅({tag}) {SessionLine()}");

                var gm = Singleton<GameManager>.Instance;
                sb.Append($" | gameState={(gm != null ? gm.gameState.ToString() : "无GM")}");

                if (lobby == null || lobby.uiPlayers == null)
                {
                    sb.Append(" | 大厅对象或槽位为空");
                    Plugin.Log.LogInfo(sb.ToString());
                    return;
                }

                sb.Append($" | {lobby.uiPlayers.Length}槽:");
                for (int i = 0; i < lobby.uiPlayers.Length; i++)
                {
                    var u = lobby.uiPlayers[i];
                    if (u == null)
                    {
                        sb.Append($" [{i}]null");
                        continue;
                    }
                    sb.Append($" [{i}]pid={u.playerID}/{u.readyState}/{u.playerType}/{CharName(u.character)}/" +
                              $"{(u.gameObject != null && u.gameObject.activeSelf ? "显示" : "隐藏")}");
                }
                Plugin.Log.LogInfo(sb.ToString());
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[槽位诊断] 大厅 dump 失败：" + ex.Message);
            }
        }

        /// <summary>场上玩家快照：playerID + playerType + 角色。</summary>
        public static void DumpPlayers(string tag)
        {
            try
            {
                var gm = Singleton<GameManager>.Instance;
                var sb = new StringBuilder();
                sb.Append($"[槽位诊断] 场上玩家({tag}) {SessionLine()}");

                if (gm == null || gm.players == null)
                {
                    sb.Append(" | 没有 GameManager");
                    Plugin.Log.LogInfo(sb.ToString());
                    return;
                }

                sb.Append($" | players={gm.players.Count}:");
                for (int i = 0; i < gm.players.Count; i++)
                {
                    var p = gm.players[i];
                    if (p == null)
                    {
                        sb.Append($" [{i}]null");
                        continue;
                    }
                    sb.Append($" [{i}]pid={p.playerID}/{p.playerType}/{CharName(p.character)}");
                }
                Plugin.Log.LogInfo(sb.ToString());
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[槽位诊断] 玩家 dump 失败：" + ex.Message);
            }
        }

        /// <summary>
        /// 只读地追一遍 FindChar 会走哪条路：网格命中 / prefab 兜底 / 两者都没有（会退化成 FindAnyChar）。
        /// 与 QuickMatch.FindChar 的逻辑保持同序，但不返回角色、不影响调用方。
        /// </summary>
        public static string FindCharTrace(UIMenuLobby lobby, CharacterType t)
        {
            try
            {
                int gridIndex = -1;
                if (lobby != null && lobby.characterGridCells != null)
                {
                    for (int i = 0; i < lobby.characterGridCells.Length; i++)
                    {
                        var c = lobby.characterGridCells[i];
                        if (c != null && c.currentCharacter != null && c.currentCharacter.characterType == t)
                        {
                            gridIndex = i;
                            break;
                        }
                    }
                }

                var gm = Singleton<GameManager>.Instance;
                // 注意：这里**不能**调 GetCharacterPrefab（2.4.76）。
                // 它会触发兜底去 Instantiate 一个中转副本，而诊断是高频调用，
                // 副本会一路累积，最后变成场上多出来的几个"孤儿角色"。
                Character prefab = null;

                // 角色资产数组（2.4.69 起 FindChar 的第二层就是它）
                int assetIndex = -1;
                int assetCount = gm != null && gm.characters != null ? gm.characters.Length : -1;
                if (assetCount > 0)
                {
                    for (int i = 0; i < assetCount; i++)
                    {
                        var c = gm.characters[i];
                        if (c != null && c.characterType == t)
                        {
                            assetIndex = i;
                            break;
                        }
                    }
                }

                if (gridIndex >= 0)
                {
                    return $"{t}=网格[{gridIndex}]命中";
                }
                if (assetIndex >= 0)
                {
                    return $"{t}=网格未命中→资产数组[{assetIndex}]命中(共{assetCount})";
                }
                return $"{t}=网格/资产数组(共{assetCount})都未命中,prefab={(prefab != null ? "有" : "空")}";
            }
            catch (System.Exception ex)
            {
                return $"{t}=追踪异常({ex.Message})";
            }
        }

        /// <summary>
        /// GameManager.characters 逐个元素（2.4.70）。要能区分三种状态：
        ///   c#null          → 数组里真空了
        ///   unityNull       → 引用还在但对象已被销毁（Unity 的"假 null"，这是最可疑的一种）
        ///   角色名          → 可用
        /// </summary>
        public static string CharactersArray()
        {
            try
            {
                var gm = Singleton<GameManager>.Instance;
                if (gm == null)
                {
                    return "GameManager=null";
                }
                if (gm.characters == null)
                {
                    return "characters=null";
                }

                var sb = new StringBuilder();
                sb.Append($"characters[{gm.characters.Length}]:");
                for (int i = 0; i < gm.characters.Length; i++)
                {
                    var c = gm.characters[i];
                    string v;
                    if (ReferenceEquals(c, null))
                    {
                        v = "c#null";
                    }
                    else if (c == null)
                    {
                        v = "unityNull";
                    }
                    else
                    {
                        try
                        {
                            v = c.characterType.ToString();
                        }
                        catch (System.Exception ex)
                        {
                            v = "读失败:" + ex.GetType().Name;
                        }
                    }
                    sb.Append($" [{i}]{v}");
                }
                return sb.ToString();
            }
            catch (System.Exception ex)
            {
                return "characters 读取异常：" + ex.Message;
            }
        }

        /// <summary>网格每格的 character / altCharacter（异色变体可能是最后的活口）。</summary>
        public static string GridDetail(UIMenuLobby lobby)
        {
            try
            {
                if (lobby == null || lobby.characterGridCells == null)
                {
                    return "网格为空";
                }
                var sb = new StringBuilder("网格明细:");
                for (int i = 0; i < lobby.characterGridCells.Length; i++)
                {
                    var c = lobby.characterGridCells[i];
                    if (c == null)
                    {
                        sb.Append($" [{i}]cell=null");
                        continue;
                    }
                    string ch;
                    string alt;
                    try
                    {
                        ch = c.currentCharacter == null
                            ? (ReferenceEquals(c.currentCharacter, null) ? "c#null" : "unityNull")
                            : c.currentCharacter.characterType.ToString();
                    }
                    catch (System.Exception ex)
                    {
                        ch = "读失败:" + ex.GetType().Name;
                    }
                    try
                    {
                        alt = c.altCharacter == null
                            ? (ReferenceEquals(c.altCharacter, null) ? "c#null" : "unityNull")
                            : c.altCharacter.characterType.ToString();
                    }
                    catch (System.Exception ex)
                    {
                        alt = "读失败:" + ex.GetType().Name;
                    }
                    sb.Append($" [{i}]cur={ch}/alt={alt}");
                }
                return sb.ToString();
            }
            catch (System.Exception ex)
            {
                return "网格明细读取异常：" + ex.Message;
            }
        }

        /// <summary>网格里到底有哪些角色（判断"角色在不在网格里"）。</summary>
        public static string GridCells(UIMenuLobby lobby)
        {
            try
            {
                if (lobby == null || lobby.characterGridCells == null)
                {
                    return "网格为空";
                }
                var sb = new StringBuilder();
                for (int i = 0; i < lobby.characterGridCells.Length; i++)
                {
                    var c = lobby.characterGridCells[i];
                    sb.Append(i > 0 ? " " : "");
                    sb.Append($"[{i}]{(c != null && c.currentCharacter != null ? c.currentCharacter.characterType.ToString() : "空")}");
                }
                return sb.ToString();
            }
            catch (System.Exception ex)
            {
                return "网格读取异常：" + ex.Message;
            }
        }
    }

    /// <summary>StartMatch 入口：两边都打一次"开赛前"的大厅 + 玩家快照。</summary>
    [HarmonyPatch(typeof(GameManager), "StartMatch")]
    internal static class SlotDiagStartMatchPatch
    {
        private static void Prefix(bool rematch)
        {
            CharacterPrefabFallbackPatch.CleanupOrphans();
            // 2.4.90：新一局开始，清掉代理的跨局记忆
            var pluginSync = Plugin.Instance;
            if (pluginSync != null && pluginSync.Sync != null)
            {
                pluginSync.Sync.ResetPerMatchState();
            }
            SlotDiag.DumpLobby($"StartMatch前 rematch={rematch}");
            SlotDiag.DumpPlayers($"StartMatch前 rematch={rematch}");
            var lobby = SlotDiag.Lobby();
            Plugin.Log.LogInfo($"[槽位诊断] 角色网格 {SlotDiag.GridCells(lobby)}");
        }
    }

    /// <summary>CreatePlayer：谁被建出来、用的是哪个槽的哪个角色。</summary>
    [HarmonyPatch(typeof(GameManager), "CreatePlayer")]
    internal static class SlotDiagCreatePlayerPatch
    {
        private static void Postfix(GameManager __instance, UILobbyPlayer lobbyPlayer)
        {
            try
            {
                if (lobbyPlayer == null)
                {
                    Plugin.Log.LogWarning("[槽位诊断] CreatePlayer 传进来 null 槽位");
                    return;
                }
                string built = "无";
                if (__instance != null && __instance.players != null && __instance.players.Count > 0)
                {
                    var p = __instance.players[__instance.players.Count - 1];
                    if (p != null)
                    {
                        built = $"pid={p.playerID}/{p.playerType}/{SlotDiag.CharName(p.character)}";
                    }
                }
                Plugin.Log.LogInfo(
                    $"[槽位诊断] CreatePlayer ← 槽 pid={lobbyPlayer.playerID}/{lobbyPlayer.playerType}/" +
                    $"{SlotDiag.CharName(lobbyPlayer.character)}/{(lobbyPlayer.gameObject != null && lobbyPlayer.gameObject.activeSelf ? "显示" : "隐藏")}" +
                    $" | 建出={built} | {SlotDiag.SessionLine()}");
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[槽位诊断] CreatePlayer 诊断失败：" + ex.Message);
            }
        }
    }

    /// <summary>SetupCharacter：最终落到这个 Player 身上的角色是什么（Prefix 改完之后的真实值）。</summary>
    [HarmonyPatch(typeof(Player), "SetupCharacter")]
    internal static class SlotDiagSetupCharacterPatch
    {
        private static void Postfix(Player __instance, Character setCharacter)
        {
            // 2.4.72：兜底造出来的中间体在这里用完即销毁，否则它会站在地图正中间当"幽灵"
            CharacterPrefabFallbackPatch.ConsumePending();

            try
            {
                if (__instance == null)
                {
                    return;
                }
                var gm = Singleton<GameManager>.Instance;

                // 2.4.71：模型可见性（"角色建出来但看不见"就靠这一行定位）
                string vis = "无模型";
                var ch = __instance.character;
                if (ch != null)
                {
                    try
                    {
                        var tr = ch.transform;
                        int renderers = 0;
                        try
                        {
                            renderers = ch.GetComponentsInChildren<Renderer>(true).Length;
                        }
                        catch { }
                        int enabledRenderers = 0;
                        try
                        {
                            var rs = ch.GetComponentsInChildren<Renderer>(true);
                            for (int i = 0; i < rs.Length; i++)
                            {
                                if (rs[i] != null && rs[i].enabled)
                                {
                                    enabledRenderers++;
                                }
                            }
                        }
                        catch { }
                        vis = $"pos=({tr.position.x:F2},{tr.position.y:F2}) " +
                              $"localPos=({tr.localPosition.x:F2},{tr.localPosition.y:F2}) " +
                              $"scale=({tr.localScale.x:F2},{tr.localScale.y:F2}) " +
                              $"layer={ch.gameObject.layer} activeSelf={ch.gameObject.activeSelf} " +
                              $"inHierarchy={ch.gameObject.activeInHierarchy} 渲染器={renderers}/开{enabledRenderers}";
                    }
                    catch (System.Exception ex)
                    {
                        vis = "可见性读取失败:" + ex.Message;
                    }
                }

                Plugin.Log.LogInfo(
                    $"[槽位诊断] SetupCharacter pid={__instance.playerID} 入参={SlotDiag.CharName(setCharacter)} " +
                    $"最终={SlotDiag.CharName(__instance.character)} type={__instance.playerType} " +
                    $"gameState={(gm != null ? gm.gameState.ToString() : "无GM")} | {vis} | {SlotDiag.SessionLine()}");
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogWarning("[槽位诊断] SetupCharacter 诊断失败：" + ex.Message);
            }
        }
    }
}
