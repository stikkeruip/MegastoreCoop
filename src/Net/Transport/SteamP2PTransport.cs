using System;
using System.Collections.Generic;
using BepInEx.Logging;
using MegastoreCoop.Net.Core;
using Steamworks;

namespace MegastoreCoop.Net.Transport
{
    /// <summary>
    /// ITransport implemented on Steam's legacy P2P API (ISteamNetworking).
    /// This file (plus SteamLobby) is the ONLY place packet-level Steamworks calls live.
    ///
    /// We piggy-back on the game's already-initialised Steam session — the game calls
    /// SteamAPI.Init() and pumps SteamAPI.RunCallbacks() itself, which is why our
    /// Callback&lt;T&gt; objects fire without us doing anything extra. NEVER call
    /// SteamAPI.Init() from the mod; re-initialising breaks the game's session.
    ///
    /// Upgrading later: write SteamSocketsTransport : ITransport on ISteamNetworkingSockets
    /// and swap the constructor argument in Plugin.cs. Nothing else changes.
    /// </summary>
    public sealed class SteamP2PTransport : ITransport
    {
        private const int Channel = 0;                      // one channel is plenty for now
        private readonly byte[] _recvBuffer = new byte[8192];
        private readonly HashSet<ulong> _allowed = new HashSet<ulong>();
        private readonly ManualLogSource _log;

        // Keep callback objects as fields — if the GC collects them, Steam events silently stop.
        private Callback<P2PSessionRequest_t> _sessionRequest;
        private Callback<P2PSessionConnectFail_t> _connectFail;

        /// <summary>
        /// Who are we willing to talk to? Plugin wires this to "is a member of our lobby",
        /// so strangers can't open P2P sessions with us. Null = accept only explicitly
        /// OpenSession()'d peers.
        /// </summary>
        public Func<PeerId, bool> AcceptPolicy;

        public event Action<PeerId> ConnectionFailed;

        public SteamP2PTransport(ManualLogSource log) { _log = log; }

        /// <summary>Create the Steam callbacks. Call once, after the game's Steam is up.</summary>
        public void Init()
        {
            _sessionRequest = Callback<P2PSessionRequest_t>.Create(OnSessionRequest);
            _connectFail    = Callback<P2PSessionConnectFail_t>.Create(OnConnectFail);
        }

        public bool IsAvailable
        {
            get { try { return SteamAPI.IsSteamRunning(); } catch { return false; } }
        }

        public void Send(PeerId target, byte[] data, int length, SendMode mode)
        {
            SteamNetworking.SendP2PPacket(
                target.Steam, data, (uint)length,
                mode == SendMode.Reliable ? EP2PSend.k_EP2PSendReliable
                                          : EP2PSend.k_EP2PSendUnreliable,
                Channel);
        }

        public bool TryReceive(out PeerId sender, out byte[] data, out int length)
        {
            sender = PeerId.None; data = null; length = 0;

            if (!SteamNetworking.IsP2PPacketAvailable(out uint size, Channel))
                return false;

            // Use a bigger one-off buffer for an oversized packet instead of stalling on it.
            byte[] buffer = size <= _recvBuffer.Length ? _recvBuffer : new byte[size];

            if (!SteamNetworking.ReadP2PPacket(buffer, (uint)buffer.Length,
                    out uint read, out CSteamID remote, Channel))
                return false;

            sender = new PeerId(remote);
            length = (int)read;
            data = new byte[read];
            Array.Copy(buffer, data, (int)read);
            return true;
        }

        public void OpenSession(PeerId peer)
        {
            // Legacy P2P has no explicit "connect" — the session opens on first send.
            // We just record that this peer is expected, so OnSessionRequest accepts them.
            _allowed.Add(peer.Value);
        }

        public void CloseSession(PeerId peer)
        {
            _allowed.Remove(peer.Value);
            SteamNetworking.CloseP2PSessionWithUser(peer.Steam);
        }

        public void Poll()
        {
            // Nothing to do for legacy P2P (the game pumps SteamAPI.RunCallbacks()).
            // SteamSocketsTransport will need this hook — that's why it exists.
        }

        // Someone wants to open a P2P channel with us (fires on the RECEIVING side).
        private void OnSessionRequest(P2PSessionRequest_t e)
        {
            var who = new PeerId(e.m_steamIDRemote);
            bool ok = _allowed.Contains(who.Value) || (AcceptPolicy != null && AcceptPolicy(who));
            if (ok)
            {
                SteamNetworking.AcceptP2PSessionWithUser(e.m_steamIDRemote);
                _log.LogInfo($"P2P session accepted: {who}");
            }
            else
            {
                _log.LogWarning($"P2P session REJECTED (not in our lobby): {who}");
            }
        }

        private void OnConnectFail(P2PSessionConnectFail_t e)
        {
            var who = new PeerId(e.m_steamIDRemote);
            _log.LogError($"P2P connection to {who} failed (error {(EP2PSessionError)e.m_eP2PSessionError}).");
            ConnectionFailed?.Invoke(who);
        }
    }
}
