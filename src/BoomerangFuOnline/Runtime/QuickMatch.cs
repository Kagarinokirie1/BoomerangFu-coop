using BoomerangFuOnline.Net;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    /// <summary>
    /// 快速开局：跳过选人界面，直接进比赛设置。
    ///
    /// 为什么要这么干：从外部调 UILobbyPlayer 的方法（SetBot / SetReadyState）会被
    /// 游戏自己的状态机反复重置 —— 槽位在 CPU / 空 之间跳、角色被换掉。
    /// 但开赛其实只读两个字段：
    ///     uiPlayers[j].readyState == Ready   → 决定谁上场
    ///     uiPlayers[j].character             → CreatePlayer 用它建角色
    /// 所以直接写字段，不碰方法，就没有状态机跟我打架。
    ///
    /// 比赛设置界面（模式/地图/规则/难度）保留，玩家照常在那边点开打。
    /// </summary>
    internal static partial class QuickMatch
    {
        /// <summary>本机选的角色。面板改这里，客机靠它上报给主机。</summary>
        public static CharacterType MyChar = CharacterType.Carrot;

        /// <summary>把两个槽写成「已就绪 + 指定角色」，然后进比赛设置界面。</summary>
        internal static void RefreshSettingsRoster()
        {
            var ui = Singleton<UIManager>.Instance;
            if (ui == null || !(ui.GetCurrentMenu() is UIMenuMatchSettings)) return;
            var lobby = ui.GetMenu(UIMenuBase.MenuType.Lobby) as UIMenuLobby;
            Prepare(lobby, MyChar, CharacterType.Sushi, true);
        }

        public static bool Prepare(UIMenuLobby lobby, CharacterType myChar, CharacterType peerChar, bool refresh = false)
        {
            if (lobby == null || lobby.uiPlayers == null || lobby.uiPlayers.Length < 2)
            {
                Plugin.Log.LogWarning("[快速开局] 大厅或槽位不可用");
                return false;
            }

            // ── 【只读诊断】入参 + FindChar 会走哪条路（2.4.68）──
            // 只打日志，不参与下面的决策。
            Plugin.Log.LogInfo(
                $"[槽位诊断] Prepare 入参 myChar={myChar} peerChar={peerChar} | " +
                $"FindChar追踪 {Patches.SlotDiag.FindCharTrace(lobby, myChar)} / " +
                $"{Patches.SlotDiag.FindCharTrace(lobby, peerChar)} | {Patches.SlotDiag.SessionLine()}");
            Patches.SlotDiag.DumpLobby("Prepare入口", lobby);
            Plugin.Log.LogInfo($"[槽位诊断] {Patches.SlotDiag.CharactersArray()}");
            Plugin.Log.LogInfo($"[槽位诊断] {Patches.SlotDiag.GridDetail(lobby)}");

            var session = Plugin.Instance.Session;
            CheckSelection(session);
            if (session.CommonCharacters() == 0) return false;
            var mine = FindChar(lobby, (CharacterType)session.ChooseCharacter((int)myChar));
            var peer = FindChar(lobby, (CharacterType)session.ChooseCharacter((int)peerChar));


            if (mine == null || peer == null)
            {
                Plugin.Log.LogWarning("[快速开局] 找不到角色资源");
                return false;
            }

            Plugin.Log.LogInfo(
                $"[槽位诊断] Prepare 解析结果 mine={Patches.SlotDiag.CharName(mine)} " +
                $"peer={Patches.SlotDiag.CharName(peer)} 同一个对象={ReferenceEquals(mine, peer)} " +
                $"(请求 my={myChar} peer={peerChar})");



            // ★ 2.25.12：按**房间人数**建槽，不再写死「1 真人 + 1 Bot」。
            //
            // 根因（七期文档 4.3a）：这里只写 uiPlayers[0..1]，
            // 于是 GameManager.StartMatch 只 CreatePlayer 两个人 —— 场上根本没有第 3 个玩家，
            // 快照里当然也没有他，客机再怎么改渲染都只能渲染空气。
            // 人数来源：主机在 Hello 里 SetPlayerCount，客机在 Welcome 里 SetPlayerCount。
            // ★ 2.25.42：主机在新一局开始前把槽位压紧 —— 上一局掉线的客机不再占槽，
            // 人数按"在场客机 + 主机"重算；客机在 Welcome 里拿到同一个数字（不需要新协议）。
            var pluginQ = Plugin.Instance;
            if (!refresh && pluginQ != null && pluginQ.Session != null && pluginQ.Session.Role == NetRole.Host)
            {
                pluginQ.Session.CompactPeerSlots();
            }

            int want = SlotMap.PlayerCount;
            if (want < 2)
            {
                want = 2;
            }
            if (want > lobby.uiPlayers.Length)
            {
                Plugin.Log.LogWarning(
                    $"[快速开局] 房间人数 {want} 超过大厅槽位 {lobby.uiPlayers.Length} 个，先按槽位上限建");
                want = lobby.uiPlayers.Length;
            }

            // 槽 0：本机真人
            var a = lobby.uiPlayers[0];
            if (!refresh) a.gameObject.SetActive(true);
            if (refresh && a.character != null) mine = AllowedCharacter(lobby, a.character) ?? mine;
            a.playerType = PlayerType.Human;
            a.character = mine;
            a.readyState = UILobbyPlayer.ReadyState.Ready;

            // 槽 1..want-1：远端。标 Bot 是为了让 CreatePlayer 走 PlayerAI 分支，
            // 进局后会被 RemoteInputSource 接管，实际由网络输入驱动。
            // 角色：槽 1 沿用原来那个（对端上报的角色）；更后面的槽先在这个房间里挑一个不重复的，
            // 真正的角色由主机 MatchConfig 下发的阵容表统一覆盖两端。
            var usedChars = new System.Collections.Generic.List<CharacterType> { mine.characterType };
            for (int i = 1; i < want; i++)
            {
                var slot = lobby.uiPlayers[i];
                if (slot == null)
                {
                    Plugin.Log.LogWarning($"[快速开局] 槽 {i} 是空对象，跳过");
                    continue;
                }
                Character c = null;
                var plugin = Plugin.Instance;
                int reported;
                if (plugin != null && plugin.Session != null
                    && plugin.Session.Role == NetRole.Host
                    && plugin.Session.TryGetPeerLobbyChar(i, out reported))
                {
                    c = FindChar(lobby, (CharacterType)session.ChooseCharacter(reported));
                    if (c != null)
                    {
                        Plugin.Log.LogInfo($"[快速开局] 槽{i} 采用该客机上报的角色 {c.characterType}");
                    }
                }
                if (c == null)
                {
                    c = refresh && slot.readyState == UILobbyPlayer.ReadyState.Ready && slot.character != null
                        ? slot.character : i == 1 ? peer : PickSpareChar(lobby, usedChars);
                }
                if (c == null)
                {
                    c = peer;
                }
                c = AllowedCharacter(lobby, c) ?? peer;
                usedChars.Add(c.characterType);
                if (!refresh) slot.gameObject.SetActive(true);
                slot.playerType = PlayerType.Bot;
                slot.character = c;
                slot.readyState = UILobbyPlayer.ReadyState.Ready;
                Plugin.Log.LogInfo($"[快速开局] 槽{i} = Bot + {c.characterType}（代表远端）");
            }

            // 槽 want..：必须清干净。
            // 否则上一局留下的 Ready 槽会被 StartMatch 再 CreatePlayer 一个人 —— 场上多出幽灵。
            for (int i = want; i < lobby.uiPlayers.Length; i++)
            {
                var slot = lobby.uiPlayers[i];
                if (slot == null)
                {
                    continue;
                }
                if (slot.readyState == UILobbyPlayer.ReadyState.Ready)
                {
                    Plugin.Log.LogInfo($"[快速开局] 清掉残留槽 {i}（上一局留下的 Ready）");
                }
                slot.readyState = UILobbyPlayer.ReadyState.Available;
                slot.playerType = PlayerType.Human;
                slot.character = null;
            }

            Plugin.Log.LogInfo(
                $"[快速开局] 建槽 {want} 个（1 真人 + {want - 1} 远端），SlotMap.PlayerCount={SlotMap.PlayerCount}，" +
                $"槽0={mine.characterType}，进比赛设置");
            Patches.SlotDiag.DumpLobby("Prepare写完槽位", lobby);

            // 不要用 lobby.StartCoroutine(lobby.UIResponse_Continue())。
            // 主菜单状态下 lobby 的 GameObject 是 inactive，inactive 对象上的协程不会执行 ——
            // 字段设好了、界面却纹丝不动，日志只看到"进比赛设置"但画面没变。
            // 这里手工做 UIResponse_Continue 该做的事：统计人数 + 推比赛设置菜单。
            var ui = Singleton<UIManager>.Instance;
            if (ui == null)
            {
                return false;
            }

            var sm = Singleton<SettingsManager>.Instance;
            if (sm != null)
            {
                // 2.25.12：跟槽位一致（原来是写死 1/1）。
                // 这个值会影响 matchScoreGoal、道具刷新间隔、出生点数量等一堆原版逻辑，
                // 必须等于真实人数，否则三端时规则还是按 2 人在算。
                sm.numPlayers = 1;
                sm.numBots = want - 1;
                Plugin.Log.LogInfo($"[快速开局] SettingsManager.numPlayers={sm.numPlayers} numBots={sm.numBots}");
            }

            if (refresh)
            {
                ApplyTeamsToLobby(pluginQ.Session);
                Plugin.Log.LogInfo($"[设置补入] 原页更新人数={want}");
                return true;
            }
            if (ui.eventSystem != null)
            {
                ui.eventSystem.sendNavigationEvents = true;
            }

            var settings = ui.GetMenu(UIMenuBase.MenuType.MatchSettings);
            if (settings == null)
            {
                Plugin.Log.LogWarning("[快速开局] 找不到比赛设置菜单");
                return false;
            }

            if (lobby != null && !ui.IsMenu(lobby))
            {
                ui.PushMenu(lobby);
                Plugin.Log.LogInfo("[快速开局] 大厅已入栈（比赛设置的背景与角色展示由它提供）");
            }

            ui.PushMenu(settings, disableCurrentMenu: false);

            // 叠上去之后，大厅那两个"加入"圆圈会一直露在比赛设置界面上。
            //
            // 原因是 UIMenuLobby.Suspend() 藏槽位时只藏 readyState == Available 的：
            //     for (i) if (uiPlayers[i].readyState == Available) uiPlayers[i].gameObject.SetActive(false);
            // 而我们的两个槽是 Ready（QuickMatch 直接写字段设的），正好跳过了这一步。
            //
            // 注意只藏槽位本身，不要关 uiPlayersCanvas —— 背景和大厅的角色展示在这一层，
            // 整关掉就退回相机清屏色（又变成蓝底）。
            if (lobby.uiPlayers != null)
            {
                for (int i = 0; i < lobby.uiPlayers.Length; i++)
                {
                    var p = lobby.uiPlayers[i];
                    if (p != null && p.gameObject.activeSelf)
                    {
                        p.gameObject.SetActive(false);
                    }
                }
            }

            // ★ 2.25.47：进比赛设置前先把队伍落到大厅槽位上（组队模式下靠它，
            // 其它模式表是空的，写 0 等于没动）。
            var pluginT = Plugin.Instance;
            if (pluginT != null && pluginT.Session != null)
            {
                ApplyTeamsToLobby(pluginT.Session);
            }
            Plugin.Log.LogInfo("[快速开局] 已切到比赛设置界面（叠在大厅之上，背景跟随大厅）");
            Patches.SlotDiag.DumpLobby("已推比赛设置", lobby);
            return true;
        }

        /// <summary>
        /// 2.25.47：把主机下发的队表写进**本端**大厅槽位的 UILobbyPlayer.team。
        ///
        /// GameManager.CreatePlayer 里就是 `player.team = lobbyPlayer.team`（GameManager.cs:1641），
        /// 所以只要开打前两端大厅槽位的 team 一致，两边建出来的 Player.team 就一致 ——
        /// 原版那个「挑选队伍」页（UIMatchSettingTeamsModule，要本地按键逐个确认）就不必走了。
        /// </summary>
        public static void ApplyTeamsToLobby(OnlineSession session)
        {
            if (session == null)
            {
                return;
            }
            var ui = Singleton<UIManager>.Instance;
            var lobby = ui != null ? ui.GetMenu(UIMenuBase.MenuType.Lobby) as UIMenuLobby : null;
            if (lobby == null || lobby.uiPlayers == null)
            {
                return;
            }
            for (int i = 0; i < lobby.uiPlayers.Length; i++)
            {
                var p = lobby.uiPlayers[i];
                if (p == null)
                {
                    continue;
                }
                // 本端槽位 ↔ 主机视角槽位：主机就是它自己，客机走 Unmirror。
                int hostSlot = session.Role == NetRole.Host ? i : SlotMap.Unmirror(i);
                byte want = (hostSlot >= 0 && hostSlot < SlotMap.MaxSlots)
                    ? session.Teams[hostSlot] : (byte)0;
                if (p.team == want)
                {
                    continue;
                }
                try
                {
                    // 大厅真人预览可能尚未加载。原版 SetTeam 会读取 character.colorTeamOne/Two。
                    if (!p.character && want != 0) p.team = want;
                    else p.SetTeam(want);
                    Plugin.Log.LogInfo(
                        "[组队] 本端槽 " + i + "（主机视角 " + hostSlot + "）→ " + OnlineSession.TeamName(want));
                }
                catch (System.Exception ex)
                {
                    Plugin.Log.LogWarning("[组队] 写槽位队伍失败（槽 " + i + "）：" + ex);
                }
            }
        }

        /// <summary>
        /// 2.22.0：面板上的四个比赛模式。数值就是网络包里的 byte，别乱改顺序。
        ///
        /// 对应游戏自己的四个入口（UIMenuMatchSettings.cs:217-243）：
        ///   UIResponse_DeathMatch      → matchType=DeathMatch, teamMatch=false
        ///   UIResponse_TeamUp          → matchType=DeathMatch, teamMatch=true
        ///   UIResponse_HideAndSeek     → matchType=HideAndSeek
        ///   UIResponse_GoldenBoomerang → matchType=GoldenDisc
        /// 四个方法都是「写 SettingsManager 的字段 → GoToNextSetting()」，
        /// 所以只要两边调同一个，落地的模式和比赛设置页就完全一致。
        /// </summary>
        public const byte ModeDeathMatch = 0;
        public const byte ModeTeamUp = 1;
        public const byte ModeHideAndSeek = 2;
        public const byte ModeGoldenDisc = 3;

        public static string ModeName(int mode)
        {
            switch (mode)
            {
                case ModeDeathMatch: return "自由击杀";
                case ModeTeamUp: return "组队";
                case ModeHideAndSeek: return "捉迷藏";
                case ModeGoldenDisc: return "金色回旋镖";
                default: return "未知(" + mode + ")";
            }
        }

        /// <summary>
        /// 在你**已经推上去的**比赛设置界面上落地一个模式。
        ///
        /// ⚠️ 前提：settings 必须已经 Init 过（Prepare 会 PushMenu → Init → GoToMatchSettingModule），
        /// 否则 UIResponse_XXX 里的 GoToNextSetting() 会拿 null 的 currentMatchSettingModule
        /// 去调 GetMatchSettingModuleIndex(null) → NRE。
        /// </summary>
        public static bool ApplyMode(UIMenuMatchSettings settings, int mode)
        {
            if (settings == null)
            {
                Plugin.Log.LogWarning("[模式选择] 比赛设置菜单为空，应用不了模式");
                return false;
            }
            try
            {
                switch (mode)
                {
                    case ModeDeathMatch: settings.UIResponse_DeathMatch(); break;
                    case ModeTeamUp: settings.UIResponse_TeamUp(); break;
                    case ModeHideAndSeek: settings.UIResponse_HideAndSeek(); break;
                    case ModeGoldenDisc: settings.UIResponse_GoldenBoomerang(); break;
                    default:
                        Plugin.Log.LogWarning($"[模式选择] 未知模式 {mode}");
                        return false;
                }
                var sm = Singleton<SettingsManager>.Instance;
                Plugin.Log.LogInfo(
                    $"[模式选择] 已切到 {ModeName(mode)}（matchType={sm.matchType} teamMatch={sm.teamMatch}）");
                return true;
            }
            catch (System.Exception ex)
            {
                Plugin.Log.LogError($"[模式选择] 应用模式失败：{ex.Message}");
                return false;
            }
        }
        /// <summary>
        /// 角色实例缓存。网格格子会被 UICharacterGridCell.Empty() 清空（第一把用过的两格必然被清），
        /// 所以"上一次成功拿到的实例"是最后一道保险。
        /// </summary>
        private static readonly System.Collections.Generic.Dictionary<CharacterType, Character> CharCache =
            new System.Collections.Generic.Dictionary<CharacterType, Character>();
    }
}
