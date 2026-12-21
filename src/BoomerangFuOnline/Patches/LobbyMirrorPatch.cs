using System;
using System.Collections.Generic;
using BoomerangFuOnline.Net;
using HarmonyLib;
using UnityEngine;

namespace BoomerangFuOnline.Patches
{
    /// <summary>
    /// 大厅镜像：让客机的选人界面显示主机的同一份名单。
    ///
    /// 主机是唯一权威 —— 谁在场上、选了什么角色、有没有就绪，全由主机说了算，
    /// 客机只做显示。这样两边看到的是同一个大厅，而不是各加各的 Bot、各选各的角色。
    ///
    /// 槽位是镜像的：主机槽 0 是主机真人，客机槽 0 是客机真人。
    /// 所以客机槽 i(i>=1) 对应主机槽 i-1。
    /// </summary>
    internal static class LobbyMirror
    {
        private static float _sendTimer;
        private static bool _loggedState;

        /// <summary>
        /// 记录每个槽已经镜像到哪个角色。
        /// 不能用 UILobbyPlayer.character 判断：SetBot 只换模型，不更新那个字段，
        /// 判断永远不成立 → 每帧重建一次 → 角色在屏幕上反复横跳。
        /// </summary>
        private static readonly Dictionary<int, CharacterType> _applied =
            new Dictionary<int, CharacterType>();

        private static readonly Dictionary<int, CharacterType> _appliedHost =
            new Dictionary<int, CharacterType>();

        private static float _selfTimer;

        public static void Tick(OnlineSession session, float dt)
        {
            if (session == null || !session.Connected)
            {
                return;
            }
            var gm = Singleton<GameManager>.Instance;
            if (gm == null || gm.gameState != GameManager.GameState.Menu)
            {
                return;
            }

            if (session.Role == NetRole.Host)
            {
                HostTick(session, dt);
            }
            else if (session.Role == NetRole.Client)
            {
                ClientTick(session);
            }
        }

        private static void HostTick(OnlineSession session, float dt)
        {
            _sendTimer -= dt;
            if (_sendTimer > 0f)
            {
                return;
            }
            _sendTimer = 0.2f;
            Runtime.QuickMatch.CheckSelection(session);

            var lobby = GetLobby();
            if (lobby == null || lobby.uiPlayers == null)
            {
                return;
            }

            // ★ 2.25.16：名单改成**按客机上报构建**，不再抄自己大厅里那排 Bot。
            //
            // 以前是把 lobby.uiPlayers 原样发下去 —— 槽 1、2 在主机的界面里是"代表远端"的
            // Bot 占位，于是客机面板看到的是 Bot、而且主机 P3 那格显示"空"（因为只建了 3 个槽）。
            // 现在：槽 0 = 主机自己；槽 i = 第 i 个客机上报的角色 + 它的机器名；没连上就留空。
            int n = Mathf.Min(SlotMap.MaxSlots, session.LobbySlots.Length);
            var slots = new OnlineSession.LobbySlot[n];
            for (int i = 0; i < n; i++)
            {
                slots[i] = default(OnlineSession.LobbySlot);
                slots[i].PlayerId = (byte)i;
            }
            for (int i = 0; i < n; i++)
            {
                if (session.CanEditSeat(i))
                {
                    slots[i].PlayerType = slots[i].Ready = 1;
                    slots[i].CharType = (int)Runtime.QuickMatch.Characters[i];
                    slots[i].Name = session.HostCpu(i) ? OnlineSession.CpuName(session.Difficulty(i)) : session.LocalName;
                    continue;
                }
                int c;
                if (!session.TryGetPeerLobbyChar(i, out c))
                {
                    continue;   // 这个槽还没有客机
                }
                string nm;
                session.TryGetPeerName(i, out nm);
                slots[i].PlayerType = 1;
                slots[i].CharType = session.ChooseCharacter(c);
                slots[i].Ready = 1;
                slots[i].Name = nm ?? string.Empty;
            }
            // 主机自己也存一份，面板两边读同一字段
            for (int i = 0; i < n; i++) slots[i].Hat = session.LobbyHat(i, slots[i].CharType);
            session.SetLocalLobbyState(slots, n);
            session.SendLobbyState(slots, n);
            // MirrorRemoteSlot 已停用：
            // 用 SetBot 去模拟"远程玩家"会被游戏自己的 CPU 槽管理逻辑反复清掉，
            // 界面上就是那个槽在「CPU / 空」之间来回跳。PlayerType 没有 Remote 这一类，
            // 塞不进去。远端角色改由 MatchConfig 在进局时统一。
        }

        /// <summary>
        /// 主机侧：把槽 1 填成客机回报的真实角色。
        ///
        /// 不填的话，主机大厅里那个槽永远是随机 Bot —— 两边看起来就是
        /// 「各自加一个 bot」，不是同一个大厅。
        /// </summary>
        private static void MirrorRemoteSlot(OnlineSession session)
        {
            if (!session.HasRemoteLobby)
            {
                return;
            }
            var lobby = GetLobby();
            if (lobby == null || lobby.uiPlayers == null || lobby.uiPlayers.Length < 2)
            {
                return;
            }

            const int slot = 1;
            var u = lobby.uiPlayers[slot];
            if (u == null)
            {
                return;
            }

            var want = (CharacterType)session.RemoteLobbyChar;
            if (_appliedHost.TryGetValue(slot, out var applied) && applied == want)
            {
                return;
            }

            var cell = FindCell(lobby, want);
            if (cell == null)
            {
                return;
            }

            u.SetBot(cell);
            u.gameObject.SetActive(true);
            u.SetReadyState(UILobbyPlayer.ReadyState.Ready, skipAnimation: true);
            _appliedHost[slot] = want;

            Plugin.Log.LogInfo($"[大厅镜像] 主机槽 {slot} 换成客机角色 {want}（远端真实角色）");
        }

        private static void ClientTick(OnlineSession session)
        {
            // 先把自己的角色报给主机，主机那边才不是随机 Bot
            _selfTimer -= Time.unscaledDeltaTime;
            if (_selfTimer <= 0f)
            {
                _selfTimer = 0.5f;
                Runtime.QuickMatch.CheckSelection(session);
                // 用面板里选的角色，不要读 lobby 槽位 —— 那个字段常常是 null 或旧值
                for (int id = 0; id < session.LocalCount; id++)
                    session.SendLobbySelf((int)Runtime.QuickMatch.Characters[id], false, id);
            }

            if (!session.HasLobbyState)
            {
                return;
            }
            if (!_loggedState)
            {
                _loggedState = true;
                Plugin.Log.LogInfo($"[大厅镜像] 收到主机大厅状态，槽 {session.LobbySlotCount} 个");
            }
            var lobby = GetLobby();
            if (lobby == null || lobby.uiPlayers == null)
            {
                return;
            }

            // 2 人局：客机只有槽 1 需要代表「主机真人」。
            // 主机槽 1 是主机侧用来代表客机的 Bot，客机绝不能把它也镜像回来，
            // 否则客机会多出一个玩家（实测 3 个 vs 主机 2 个，两边人数对不上）。
            // 槽位镜像已停用，原因同上：Bot 槽位归游戏自己管，外面写会被清掉。
            // 这里只保留下面的 SendLobbySelf（把自己的角色报给主机，进局时用得上）。
            for (int i = 1; i < lobby.uiPlayers.Length && i < 1; i++)
            {
                var src = session.LobbySlots[i - 1];
                if (src.PlayerType == 0)
                {
                    continue;
                }
                // 注意：不要用 Ready 过滤。
                // 主机真人没点准备时 Ready=0，用 Ready 过滤会让客机压根看不到对方，
                // 表现就是「大厅里只有我一个人」。玩家数对齐靠下面的 i < 2 保证。

                var u = lobby.uiPlayers[i];
                if (u == null)
                {
                    continue;
                }

                var want = (CharacterType)src.CharType;
                if (_applied.TryGetValue(i, out var applied) && applied == want)
                {
                    continue;
                }

                var cell = FindCell(lobby, want);
                if (cell == null)
                {
                    continue;
                }

                u.SetBot(cell);

                // SetBot 只把角色写上去了，槽位还停在 Disabled/隐藏。
                // 补这两步才能真的显示出来（加 playerType = Bot 反而会把槽位打回 Disabled）。
                u.gameObject.SetActive(true);
                u.SetReadyState(UILobbyPlayer.ReadyState.Ready, skipAnimation: true);
                _applied[i] = want;

                Plugin.Log.LogInfo(
                    $"[大厅镜像] 槽 {i} 显示主机槽 {i - 1} 的角色 {want}（{u.readyState}）");
            }
        }

        private static UICharacterGridCell FindCell(UIMenuLobby lobby, CharacterType t)
        {
            if (lobby.characterGridCells == null)
            {
                return null;
            }
            for (int i = 0; i < lobby.characterGridCells.Length; i++)
            {
                var c = lobby.characterGridCells[i];
                if (c != null && c.currentCharacter != null && c.currentCharacter.characterType == t)
                {
                    return c;
                }
            }
            return null;
        }

        private static UIMenuLobby GetLobby()
        {
            var ui = Singleton<UIManager>.Instance;
            if (ui == null)
            {
                return null;
            }
            return ui.GetMenu(UIMenuBase.MenuType.Lobby) as UIMenuLobby;
        }
    }
}
