using System;
using BoomerangFuOnline.Net;
using BoomerangFuOnline.Runtime;
using UnityEngine;

namespace BoomerangFuOnline.UI
{
    public sealed partial class OnlinePanel
    {
        private bool _steamTab, _wasActive, _allowUdp;
        private bool? _lastSteamAvailable;
        private Vector2 _scroll, _friendsScroll;
        private string _search = "";
        internal bool ListingFriends => _visible && _steamTab && Session?.Role != NetRole.Client;

        private void ReadInvite()
        {
            var link = Plugin.Instance?.Friends;
            if (link == null) return;
            if (!link.Available)
            {
                _steamTab = _allowUdp = false;
                return;
            }
            if (!link.ShowInvite) return;
            link.ShowInvite = false;
            if (Session.Role != NetRole.None) return;
            _visible = _steamTab = true;
            _scroll = Vector2.zero;
        }

        private void DrawConnection()
        {
            var link = Plugin.Instance.Friends;
            bool idle = Session.Role == NetRole.None;
            if (!idle)
            {
                _allowUdp = false;
                _steamTab = Session.Steam != null && link.Available;
            }
            if (!link.Available) _steamTab = false;
            bool enabled = GUI.enabled;
            var tint = GUI.color;
            GUILayout.BeginHorizontal();
            try
            {
                GUI.enabled = enabled && idle;
                if (GUILayout.Toggle(!_steamTab && Session.Steam == null, "UDP 地址", GUI.skin.button) && GUI.enabled)
                    _steamTab = _allowUdp = false;
                GUI.enabled = enabled && idle && link.Available;
                if (!link.Available) GUI.color = new Color(0.62f, 0.62f, 0.62f, tint.a);
                if (GUILayout.Toggle(_steamTab, "Steam 好友", GUI.skin.button) && GUI.enabled) _steamTab = true;
                if (_lastSteamAvailable != link.Available)
                {
                    _lastSteamAvailable = link.Available;
                    Plugin.Log.LogInfo(link.Available ? "[面板] Steam 好友已就绪" : "[面板] Steam 好友置灰，禁止选择");
                }
            }
            finally
            {
                GUI.color = tint;
                GUI.enabled = enabled;
                GUILayout.EndHorizontal();
            }

            if (Session.Steam != null && Session.ListenPort > 0)
                GUILayout.Label($"混合房 · UDP 端口 {Session.ListenPort}　{Session.PeerSlotLabels(true)}");
            if (!link.Available)
            {
                GUILayout.Label(link.Unavailable);
                if (Session.Steam != null)
                {
                    GUILayout.Label("等待 Steam 恢复。需要换房时请先断开。");
                    return;
                }
            }

            if (!_steamTab)
            {
                if (idle && link.Pending.Host != 0) GUILayout.Label("有待确认的邀请，请切换到 Steam 好友。");
                DrawUdp();
                return;
            }
            if (idle)
            {
                GUILayout.BeginHorizontal();
                _allowUdp = GUILayout.Toggle(_allowUdp, "同时允许 UDP 客机加入");
                if (_allowUdp)
                {
                    GUILayout.Label("端口", GUILayout.Width(40));
                    _port = GUILayout.TextField(_port, 5, GUILayout.Width(80));
                }
                GUILayout.EndHorizontal();
                if (_allowUdp) GUILayout.Label("UDP 来客无需好友验证。只向信任的玩家提供可达地址和端口。");
            }
            if (!string.IsNullOrEmpty(link.Route)) GUILayout.Label(link.Route);
            if (!string.IsNullOrEmpty(link.Notice)) GUILayout.Label(link.Notice);
            if (Session.Role == NetRole.Client)
            {
                if (Session.IsReconnecting) GUILayout.Label("正在恢复 Steam 好友连接…");
                return;
            }
            if (idle && link.Pending.Host != 0)
            {
                GUILayout.BeginHorizontal();
                GUILayout.Label(link.Inviter + " 邀请你加入好友房");
                if (GUILayout.Button("接受邀请", GUILayout.Width(90))) link.Join(link.Pending);
                if (GUILayout.Button("忽略", GUILayout.Width(60))) link.Dismiss();
                GUILayout.EndHorizontal();
            }
            GUILayout.BeginHorizontal();
            if (idle && GUILayout.Button(_allowUdp ? "创建混合房" : "创建好友房", GUILayout.Height(26)))
            {
                int port = _allowUdp ? ParsePort() : 0;
                if (port >= 0) link.Host(_allowUdp ? (int?)port : null);
                if (Session.Steam != null) _allowUdp = false;
            }
            if (GUILayout.Button("刷新好友", GUILayout.Height(26))) link.Refresh();
            GUILayout.Label("搜索", GUILayout.Width(36));
            _search = GUILayout.TextField(_search, 32, GUILayout.Width(145));
            GUILayout.EndHorizontal();

            _friendsScroll = GUILayout.BeginScrollView(_friendsScroll, GUILayout.Height(124));
            bool any = false;
            for (int i = 0; i < link.Friends.Count; i++)
            {
                var friend = link.Friends[i];
                if (idle && friend.Room.Host == 0) continue;
                if (friend.Name.IndexOf(_search, StringComparison.OrdinalIgnoreCase) < 0) continue;
                any = true;
                GUILayout.BeginHorizontal();
                GUILayout.Label(friend.Name);
                if (GUILayout.Button(idle ? "加入房间" : "发送邀请", GUILayout.Width(100)))
                {
                    if (idle) link.Join(friend.Room);
                    else link.Invite(friend.Id);
                }
                GUILayout.EndHorizontal();
            }
            if (!any) GUILayout.Label(idle ? "未找到同版本好友房，可请好友通过 Steam 邀请你。" : "没有匹配的在线好友。");
            GUILayout.EndScrollView();
        }
    }
}