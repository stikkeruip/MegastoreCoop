using System;
using System.Collections.Generic;

namespace MegastoreCoop.Net.Core
{
    /// <summary>One REMOTE player in our session (never the local player).</summary>
    public sealed class Peer
    {
        public PeerId Id;
        public string Name;     // Steam persona name — for logs and name labels
        public bool IsHost;     // is this peer the session authority?
        public override string ToString() => $"{Name} ({Id})";
    }

    /// <summary>
    /// Offline   = no session.
    /// Hosting   = CreateLobby in flight (we will be host).
    /// Joining   = JoinLobby in flight (we will be a client).
    /// Connected = we are in a lobby, as host or client.
    /// </summary>
    public enum SessionState { Offline, Hosting, Joining, Connected }

    /// <summary>
    /// The membership seam: who is in the game, who is the host, invites.
    /// SteamLobby implements this with SteamMatchmaking. It emits events and NEVER
    /// touches packets — byte delivery is ITransport's job. Splitting the two means a
    /// future LAN transport can reuse session logic, and Sockets can reuse the lobby.
    /// </summary>
    public interface ISession
    {
        SessionState State { get; }
        PeerId LocalId { get; }
        /// <summary>Our own display name (Steam persona) — for the player registry/labels.</summary>
        string LocalName { get; }
        PeerId HostId { get; }
        bool IsHost { get; }

        /// <summary>Remote members only (the local player is never in this list).</summary>
        IReadOnlyList<Peer> Peers { get; }

        /// <summary>Is this id in the lobby right now (including ourselves)?</summary>
        bool IsMember(PeerId id);

        event Action Started;            // we created or entered a lobby
        event Action Stopped;            // we left (or were dropped)
        event Action<Peer> PeerJoined;   // someone else arrived
        event Action<Peer> PeerLeft;     // someone else left

        void Host(int maxMembers = 4);   // CreateLobby(friends-only) → invite dialog
        void InviteOverlay();            // re-open the Steam invite dialog any time
        void Leave();

        /// <summary>Lobby metadata — the host stamps the mod version here (the pre-handshake gate).</summary>
        void SetLobbyData(string key, string value);
        string GetLobbyData(string key);
    }
}
