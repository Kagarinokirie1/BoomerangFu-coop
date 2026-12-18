using System;
using System.Collections.Generic;
using BoomerangFuOnline.Net;
using Steamworks;

namespace BoomerangFuOnline.Runtime
{
    internal sealed partial class SteamFriendsLink
    {
        private void OnRequest(P2PSessionRequest_t data)
        {
            if (_localTest || Unavailable != null) return;
            try { _session.Steam?.Request(data.m_steamIDRemote.m_SteamID); }
            catch (Exception ex) { Failed(ex); }
        }

        private void OnFail(P2PSessionConnectFail_t data)
        {
            var peer = _session.Steam;
            if (peer == null) return;
            foreach (ulong user in peer.Users)
            {
                if (user != data.m_steamIDRemote.m_SteamID) continue;
                Plugin.Log.LogWarning("[Steam] 好友连接失败，等待重试，错误码 " + data.m_eP2PSessionError);
                Close(peer.Room.Channel, user);
                return;
            }
        }

        public bool Accept(ulong user) => SteamNetworking.AcceptP2PSessionWithUser(new CSteamID(user));

        public bool Send(int channel, ulong user, byte[] data, bool reliable)
        {
            if (_localTest || Unavailable != null) return false;
            try
            {
                return SteamNetworking.SendP2PPacket(new CSteamID(user), data, (uint)data.Length,
                    reliable ? EP2PSend.k_EP2PSendReliable : EP2PSend.k_EP2PSendUnreliable, channel);
            }
            catch (Exception ex) { Failed(ex); return false; }
        }

        public bool Read(int channel, byte[] buffer, out int length, out ulong user)
        {
            length = 0;
            user = 0;
            if (_localTest || Unavailable != null) return false;
            try
            {
                if (!SteamNetworking.IsP2PPacketAvailable(out uint size, channel)) return false;
                if (!SteamNetworking.ReadP2PPacket(buffer, (uint)buffer.Length, out uint count, out var sender, channel))
                    return false;
                user = sender.m_SteamID;
                if (size <= buffer.Length && count == size) length = (int)size;
                return true;
            }
            catch (Exception ex) { Failed(ex); return false; }
        }

        public void Close(int channel, ulong user)
        {
            try { SteamNetworking.CloseP2PChannelWithUser(new CSteamID(user), channel); }
            catch (Exception ex) { Failed(ex); }
        }

        private void UpdateRoute(SteamPeer peer)
        {
            int direct = 0, relay = 0;
            var rows = new List<string>();
            foreach (ulong user in peer.Users)
            {
                var id = new CSteamID(user);
                string state = "建立连接中";
                if (SteamNetworking.GetP2PSessionState(id, out var status) && status.m_bConnectionActive != 0)
                {
                    if (status.m_bUsingRelay != 0) { relay++; state = "Steam 中继"; }
                    else { direct++; state = "P2P 直连"; }
                }
                rows.Add(Clean(SteamFriends.GetFriendPersonaName(id)) + " · " + state);
            }
            var next = string.Join("　", rows);
            if (Route != next)
                Plugin.Log.LogInfo($"[Steam] 直连={direct} 中继={relay} 建立中={rows.Count - direct - relay}");
            Route = next;
        }
    }
}