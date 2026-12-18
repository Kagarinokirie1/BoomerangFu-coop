using System;
using System.Collections.Generic;
using BoomerangFuOnline.Net;
using Steamworks;
using UnityEngine;

namespace BoomerangFuOnline.Runtime
{
    internal sealed partial class SteamFriendsLink : ISteamPackets, IDisposable
    {
        private readonly OnlineSession _session;
        private Callback<GameRichPresenceJoinRequested_t> _join;
        private Callback<P2PSessionRequest_t> _request;
        private Callback<P2PSessionConnectFail_t> _failure;
        private string _published, _previous;
        private float _nextCheck, _nextRefresh, _started;
        private ulong _self;
        private bool _launchChecked, _localTest;
        internal string Unavailable { get; private set; } = "等待 Steam";
        internal bool Available => Unavailable == null;
        internal string Notice { get; private set; }
        internal string Route { get; private set; }
        internal SteamRoom Pending { get; private set; }
        internal string Inviter { get; private set; }
        internal bool ShowInvite;
        internal sealed class Friend
        {
            internal ulong Id;
            internal string Name;
            internal SteamRoom Room;
        }
        internal readonly List<Friend> Friends = new List<Friend>();

        internal SteamFriendsLink(OnlineSession session) { _session = session; }

        internal void Tick(bool listing)
        {
            float now = Time.realtimeSinceStartup;
            if (now < _nextCheck) return;
            _nextCheck = now + 1f;
            try
            {
                string reason = SteamNetProbe.Unavailable();
                if (reason != null)
                {
                    Disable(reason);
                    return;
                }
                bool wasAvailable = Available;
                ulong self = SteamUser.GetSteamID().m_SteamID;
                if (_self != 0 && _self != self)
                {
                    if (_session.Steam != null) _session.Stop();
                    Dismiss();
                    Friends.Clear();
                }
                _self = self;
                if (_join == null) _join = Callback<GameRichPresenceJoinRequested_t>.Create(OnJoin);
                if (_request == null) _request = Callback<P2PSessionRequest_t>.Create(OnRequest);
                if (_failure == null) _failure = Callback<P2PSessionConnectFail_t>.Create(OnFail);
                Unavailable = null;
                if (!wasAvailable) Plugin.Log.LogInfo("[Steam] 游戏启动目录、账号许可及回调已确认，好友入口可用");
                if (!_launchChecked)
                {
                    _launchChecked = true;
                    ReadLaunchInvite();
                }
                var peer = _session.Steam;
                if (peer != null)
                {
                    if (peer.Host == null) _session.CheckSteamGuests();
                    else if (!IsFriend(peer.Room.Host) || (!_session.Connected && now - _started > 30f) ||
                             (_session.Connected && _session.LastRecvAgo > OnlineSession.PeerSilenceSeconds))
                    {
                        _session.DropConnection();
                        Notice = "好友连接已结束，请确认双方在线、仍为好友且房间有效。";
                        return;
                    }
                    UpdateRoute(peer);
                }
                if (listing && now >= _nextRefresh) Refresh();
            }
            catch (Exception ex) { Failed(ex); }
        }

        private void Disable(string reason)
        {
            if (Unavailable != reason) Plugin.Log.LogInfo("[Steam] 好友入口已禁用，" + reason);
            Unavailable = reason;
            Dismiss();
            Friends.Clear();
            _nextRefresh = 0;
        }

        private void Failed(Exception ex)
        {
            Disable("Steam 接口暂不可用，请检查客户端和游戏文件。");
            _nextCheck = Time.realtimeSinceStartup + 10f;
            Plugin.Log.LogWarning("[Steam] 接口调用失败 " + ex.GetType().Name);
        }

        private static string Clean(string name)
        {
            if (string.IsNullOrWhiteSpace(name)) return "Steam 玩家";
            var result = new System.Text.StringBuilder();
            foreach (char ch in name)
            {
                if (result.Length >= 30) break;
                if (!char.IsControl(ch) && ch != '<' && ch != '>') result.Append(ch);
            }
            if (result.Length > 0 && char.IsHighSurrogate(result[result.Length - 1])) result.Length--;
            return result.Length == 0 ? "Steam 玩家" : result.ToString();
        }

        public bool IsFriend(ulong user)
        {
            return !_localTest && user != 0 && user != _self && SteamFriends.GetFriendRelationship(new CSteamID(user)) ==
                EFriendRelationship.k_EFriendRelationshipFriend;
        }

        internal void Refresh()
        {
            _nextRefresh = Time.realtimeSinceStartup + 4f;
            Friends.Clear();
            if (Unavailable != null) return;
            try
            {
                const EFriendFlags flags = EFriendFlags.k_EFriendFlagImmediate;
                int count = SteamFriends.GetFriendCount(flags);
                for (int i = 0; i < count; i++)
                {
                    var id = SteamFriends.GetFriendByIndex(i, flags);
                    if (SteamFriends.GetFriendPersonaState(id) == EPersonaState.k_EPersonaStateOffline) continue;
                    SteamRoom.TryParse(SteamFriends.GetFriendRichPresence(id, "connect"), id.m_SteamID, out var room);
                    Friends.Add(new Friend { Id = id.m_SteamID, Name = Clean(SteamFriends.GetFriendPersonaName(id)), Room = room });
                }
                Friends.Sort((a, b) =>
                {
                    int order = (b.Room.Host != 0).CompareTo(a.Room.Host != 0);
                    return order != 0 ? order : string.Compare(a.Name, b.Name, StringComparison.CurrentCulture);
                });
            }
            catch (Exception ex) { Failed(ex); }
        }

        internal void Host(int? udpPort = null, bool localTest = false)
        {
            if (Unavailable != null || _session.Role != NetRole.None) return;
            try
            {
                var room = new SteamRoom(_self, (Guid.NewGuid().GetHashCode() & int.MaxValue) | 1);
                _previous = SteamFriends.GetFriendRichPresence(new CSteamID(_self), "connect");
                if (!_session.StartSteam(new SteamPeer(this, room, true), Clean(SteamFriends.GetPersonaName()), udpPort, localTest))
                {
                    Notice = "开房失败，请检查 UDP 端口是否被占用。";
                    return;
                }
                _localTest = localTest;
                if (_localTest) return;
                Dismiss();
                if (SteamFriends.SetRichPresence("connect", room.Connect))
                {
                    _published = room.Connect;
                    Notice = "Steam 好友可直接加入，也可以单独邀请。";
                }
                else Notice = "未能发布房间，请用下方的邀请按钮。";
            }
            catch (Exception ex) { Failed(ex); }
        }

        internal void Invite(ulong id)
        {
            if (_localTest || Unavailable != null || _session.Role != NetRole.Host || _session.Steam == null) return;
            try
            {
                Notice = IsFriend(id) && SteamFriends.InviteUserToGame(new CSteamID(id), _session.Steam.Room.Connect)
                    ? "已发送 Steam 邀请" : "邀请失败，请确认好友在线。";
            }
            catch (Exception ex) { Failed(ex); }
        }

        private void ReadLaunchInvite()
        {
            var args = Environment.GetCommandLineArgs();
            for (int i = 1; i + 1 < args.Length; i++)
                if (args[i] == "+bfo_join") { Offer(SteamRoom.Prefix + args[i + 1], 0); return; }
            if (SteamApps.GetLaunchCommandLine(out string command, 1024) > 0) Offer(command, 0);
        }

        private void OnJoin(GameRichPresenceJoinRequested_t data)
        {
            try { Offer(data.m_rgchConnect, data.m_steamIDFriend.m_SteamID); }
            catch (Exception ex) { Failed(ex); }
        }

        private void Offer(string text, ulong from)
        {
            if (!Available || !SteamRoom.TryParse(text, from, out var room) || !IsFriend(room.Host)) return;
            if (_session.Steam?.Room.Connect == room.Connect) return;
            Pending = room;
            Inviter = Clean(SteamFriends.GetFriendPersonaName(new CSteamID(room.Host)));
            ShowInvite = true;
        }

        internal void Dismiss() { Pending = default; Inviter = null; ShowInvite = false; }

        internal void AcceptInvite() => Join(Pending, true);
        internal void Join(SteamRoom room) => Join(room, false);

        private void Join(SteamRoom room, bool acceptingInvite)
        {
            if (Unavailable != null || _session.Role != NetRole.None || room.Host == 0) return;
            try
            {
                if (!IsFriend(room.Host)) { Notice = "请先确认双方是 Steam 好友。"; return; }
                var id = new CSteamID(room.Host);
                string current = SteamFriends.GetFriendRichPresence(id, "connect");
                bool changed = !string.IsNullOrEmpty(current) && current != room.Connect;
                if (changed)
                {
                    // 邀请回调和好友状态独立到达。只有主动接受邀请才可跟随同一好友的新频道。
                    if (!acceptingInvite)
                    {
                        Notice = "房间已经改变，请刷新好友列表。";
                        return;
                    }
                    if (!SteamRoom.TryParse(current, room.Host, out var published))
                    {
                        Notice = "无法确认邀请人的房间，请核对双方版本并重新邀请。";
                        return;
                    }
                    room = published;
                }
                if (!_session.StartSteam(new SteamPeer(this, room, false), Clean(SteamFriends.GetPersonaName()))) return;
                Dismiss();
                _started = Time.realtimeSinceStartup;
                Notice = null;
                if (changed) Plugin.Log.LogInfo("[Steam] 邀请频道已变化，已向同一好友当前发布的房间发起连接");
            }
            catch (Exception ex) { Failed(ex); }
        }

        public void EndRoom()
        {
            _localTest = false;
            string published = _published;
            _published = Route = Notice = null;
            if (published == null) return;
            try
            {
                if (SteamFriends.GetFriendRichPresence(new CSteamID(_self), "connect") == published)
                    SteamFriends.SetRichPresence("connect", _previous ?? "");
            }
            catch (Exception ex) { Failed(ex); }
        }

        public void Dispose()
        {
            _join?.Dispose();
            _request?.Dispose();
            _failure?.Dispose();
        }
    }
}
