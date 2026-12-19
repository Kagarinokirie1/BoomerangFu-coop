using System.Collections.Generic;
using System.Reflection;
using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 阵容同步：主机在开赛前把「每个玩家用什么角色」下发，客机照单还原。
    ///
    /// 不这么做的后果（实测）：两边各自在选人界面随机挑角色，
    /// 主机是 Sushi + Bacon、客机是 Sushi + Eggplant，玩家看到对面的形象根本不对，
    /// 而且 CreatePlayer 走的分支也不一样。
    /// </summary>
    [HarmonyPatch(typeof(GameManager), "StartMatch")]
    internal static class MatchConfigSendPatch
    {
        private static void Prefix(bool rematch)
        {
            if (rematch)
            {
                return;
            }
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected
                || plugin.Session.Role != NetRole.Host)
            {
                return;
            }

            var ui = Singleton<UIManager>.Instance;
            if (ui == null)
            {
                return;
            }
            var lobby = ui.GetMenu(UIMenuBase.MenuType.Lobby) as UIMenuLobby;
            if (lobby == null || lobby.uiPlayers == null)
            {
                return;
            }

            if (plugin.Session.HasTeamTable && Singleton<SettingsManager>.Instance.teamMatch)
                Runtime.QuickMatch.ApplyTeamsToLobby(plugin.Session);
            var ids = new List<byte>();
            var types = new List<int>();
            for (int i = 0; i < lobby.uiPlayers.Length; i++)
            {
                var u = lobby.uiPlayers[i];
                if (u == null || u.readyState != UILobbyPlayer.ReadyState.Ready)
                {
                    continue;
                }
                if (!plugin.Session.IsLocal(u.playerID) && plugin.Session.TryGetPeerLobbyChar(u.playerID, out var selected))
                    u.character = Runtime.QuickMatch.FindChar(lobby, (CharacterType)plugin.Session.ChooseCharacter(selected));
                u.character = Runtime.QuickMatch.AllowedCharacter(lobby, u.character);
                if (u.character == null)
                {
                    Plugin.Log.LogWarning($"[阵容] 槽 {u.playerID} 已就绪但没有角色，跳过");
                    continue;
                }
                ids.Add((byte)u.playerID);
                types.Add((int)u.character.characterType);
            }

            int readyTotal = 0;
            for (int i = 0; i < lobby.uiPlayers.Length; i++)
            {
                if (lobby.uiPlayers[i] != null && lobby.uiPlayers[i].readyState == UILobbyPlayer.ReadyState.Ready)
                {
                    readyTotal++;
                }
            }
            Plugin.Log.LogInfo($"[阵容] 大厅就绪槽 {readyTotal} 个，收集到角色 {ids.Count} 个");

            if (ids.Count == 0)
            {
                return;
            }

            // 【只读诊断】下发原文（2.4.68）：ids 是主机视角的槽号，types 是 CharacterType 的数值。
            Plugin.Log.LogInfo(
                $"[槽位诊断] MatchConfig 下发 ids=[{string.Join(",", ids.ConvertAll(b => b.ToString()).ToArray())}] " +
                $"types=[{string.Join(",", types.ConvertAll(t => t.ToString()).ToArray())}] " +
                $"名=[{string.Join(",", types.ConvertAll(t => ((CharacterType)t).ToString()).ToArray())}]");
            SlotDiag.DumpLobby("MatchConfig下发前");

            plugin.Session.SendMatchConfig(ids.ToArray(), types.ToArray());

            // 对局设置也必须下发。
            //
            // 实测两边差得离谱：主机 命数=1、道具池 15 种；客机 命数=5、道具池只有 ExtraDisc。
            // 后果就是"一边拼命刷道具一边不刷""同一个人命数不一样"——
            // 那个莫名其妙的金色飞镖也是这么来的（客机池子只有 ExtraDisc，满足刷取条件）。
            var sm = Singleton<SettingsManager>.Instance;
            if (sm != null && sm.MatchSettings != null)
            {
                plugin.Session.SendMatchSettings(
                    sm.MatchSettings.playersHaveLives,
                    (int)sm.MatchSettings.availablePowerups,
                    sm.matchScoreGoal,
                    (int)sm.MatchSettings.matchLength,
                    (byte)(sm.matchType != SettingsManager.MatchType.GoldenDisc ? 0 :
                        sm.GetVictoryCondition == VictoryCondition.Survival ? 1 : 2),
                    MatchSettingsEarlyPatch.GetTeamRules(sm), MatchSettingsEarlyPatch.GetHideRules(sm),
                    MatchSettingsEarlyPatch.GetModifiers(sm.MatchSettings));
                Plugin.Log.LogInfo(
                    $"[设置同步] 下发：命数={sm.MatchSettings.playersHaveLives} " +
                    $"道具池={(int)sm.MatchSettings.availablePowerups} " +
                    $"胜利局数={sm.matchScoreGoal} 长度={sm.MatchSettings.matchLength}");
            }
        }
    }

    /// <summary>【只读诊断】把主机下发的阵容表打成一行。</summary>
    internal static class MatchCharDump
    {
        public static string Table(OnlineSession session)
        {
            try
            {
                if (session == null || session.MatchChars == null || session.MatchChars.Count == 0)
                {
                    return "空";
                }
                var sb = new System.Text.StringBuilder();
                foreach (var kv in session.MatchChars)
                {
                    if (sb.Length > 0)
                    {
                        sb.Append(' ');
                    }
                    sb.Append($"{kv.Key}={(CharacterType)kv.Value}({kv.Value})");
                }
                return sb.ToString();
            }
            catch (System.Exception ex)
            {
                return "读取异常：" + ex.Message;
            }
        }
    }

    /// <summary>客机侧：按主机下发的阵容还原角色。</summary>
    [HarmonyPatch(typeof(Player), "SetupCharacter")]
    internal static class MatchConfigApplyPatch
    {
        private static void Prefix(Player __instance, ref Character setCharacter)
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected
                || plugin.Session.Role != NetRole.Client)
            {
                return;
            }
            // 菜单里的角色预览也会调到这里，别在那时候乱改
            var gm = Singleton<GameManager>.Instance;
            if (gm == null)
            {
                return;
            }
            bool inPlayers = gm.players != null && gm.players.Contains(__instance);
            if (!inPlayers)
            {
                Plugin.Log.LogInfo(
                    $"[阵容应用] 跳过 pid={__instance.playerID}：gameState={gm.gameState} 不是参战玩家（菜单预览）");
                return;
            }

            var type = plugin.Session.GetMatchChar(SlotMap.Unmirror(__instance.playerID));
            Plugin.Log.LogInfo(
                $"[槽位诊断] 客机应用阵容 pid={__instance.playerID} 查表命中={(type != null ? "是" : "否")} " +
                $"值={(type != null ? ((CharacterType)type.Value).ToString() : "无")} " +
                $"表=[{MatchCharDump.Table(plugin.Session)}] | {SlotDiag.SessionLine()}");
            if (type == null)
            {
                return;
            }
            if (!OnlineSession.Allows(plugin.Session.LocalCharacters, type.Value))
            {
                Plugin.Log.LogWarning("[共同角色] 忽略本机未解锁的阵容项，保留已核对的大厅角色");
                return;
            }
            var prefab = gm.GetCharacterPrefab((CharacterType)type.Value);
            if (prefab != null)
            {
                setCharacter = prefab;
                Plugin.Log.LogInfo(
                    $"[角色同步] 客机 #{__instance.playerID} 采用 {(CharacterType)type.Value}");
            }
        }
    }

    /// <summary>
    /// 地图序列同步：客机不再自己 BuildMatchPlaylist 随机一套，
    /// 直接采用主机下发的关卡序列，避免两边关卡顺序完全对不上。
    /// </summary>
    [HarmonyPatch(typeof(LevelManager), "BuildMatchPlaylist")]
    internal static class PlaylistSyncPatch
    {
        private static readonly FieldInfo PlaylistField =
            typeof(LevelManager).GetField("matchPlaylist", BindingFlags.NonPublic | BindingFlags.Instance);

        private static void Postfix(LevelManager __instance)
        {
            var plugin = Plugin.Instance;
            if (plugin == null || plugin.Session == null || !plugin.Session.Connected)
            {
                return;
            }

            // 先踢掉教学关：LevelTutorial 是单人教学关，只有 2 个出生点且都贴着关卡边缘
            // （日志里点[0] 旁边是 LevelBoundary、点[1] 旁边是 Collision_Edge_01），
            // 2 人局进去一出生就往下掉，主机那边直接判死。
            // 主机和客机都要踢，否则列表又对不上。
            if (PlaylistField.GetValue(__instance) is List<LevelAsset> all && all.Count > 1)
            {
                int before = all.Count;
                all.RemoveAll(a => a != null &&
                                   (a.complexity == LevelAsset.Complexity.Tutorial ||
                                    (a.path != null && a.path.Contains("Tutorial"))));
                if (all.Count != before)
                {
                    Plugin.Log.LogInfo($"[地图] 跳过教学关，关卡池 {before} → {all.Count}");
                }
                if (all.Count == 0)
                {
                    Plugin.Log.LogWarning("[地图] 踢完教学关后列表空了，这次不踢");
                    return;
                }
            }

            if (plugin.Session.Role != NetRole.Client)
            {
                return;
            }
            var names = plugin.Session.PendingLevelList;
            if (names == null || names.Length == 0)
            {
                Plugin.Log.LogWarning("[地图] 还没收到主机的关卡序列，本局先用本地列表");
                return;
            }

            var list = new List<LevelAsset>();
            for (int i = 0; i < names.Length; i++)
            {
                if (string.IsNullOrEmpty(names[i]))
                {
                    continue;
                }
                var asset = __instance.levelAssets.Find(a => a != null && a.path == names[i]);
                if (asset != null)
                {
                    list.Add(asset);
                }
            }

            if (list.Count == 0)
            {
                Plugin.Log.LogWarning("[地图] 主机关卡序列里一张本地都找不到");
                return;
            }

            PlaylistField.SetValue(__instance, list);
            __instance.matchIndex = 0;
            Plugin.Log.LogInfo($"[地图] 客机采用主机关卡序列 {list.Count} 张");
        }
    }
}
