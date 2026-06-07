using System;

namespace MegastoreCoop.Net.Core
{
    /// <summary>How a packet should be delivered.</summary>
    public enum SendMode
    {
        /// <summary>
        /// Fire-and-forget: lost packets are NOT resent. Use for streams where the next
        /// packet supersedes a lost one (e.g. the 15 Hz position updates).
        /// </summary>
        Unreliable,

        /// <summary>
        /// Guaranteed and ordered (Steam resends and fragments large packets for us).
        /// Use for things that must arrive exactly once: handshake, spawn/despawn, money.
        /// </summary>
        Reliable
    }

    /// <summary>
    /// The byte-delivery seam. Moves opaque byte arrays between peers and knows NOTHING
    /// about lobbies, message types, players, or the game.
    ///
    /// Why this exists: SteamP2PTransport implements it with the legacy ISteamNetworking
    /// API today; a SteamNetworkingSockets (or LAN/UDP) implementation can replace it later
    /// by changing ONE constructor argument in Plugin.cs — no feature code ever changes.
    /// </summary>
    public interface ITransport
    {
        /// <summary>Is the backend usable right now (e.g. Steam is running)?</summary>
        bool IsAvailable { get; }

        /// <summary>Queue <paramref name="length"/> bytes of <paramref name="data"/> to one peer.</summary>
        void Send(PeerId target, byte[] data, int length, SendMode mode);

        /// <summary>
        /// Pull ONE waiting packet. Call in a loop each frame until it returns false.
        /// <paramref name="data"/> is a fresh copy the caller may keep.
        /// </summary>
        bool TryReceive(out PeerId sender, out byte[] data, out int length);

        /// <summary>Tell the transport we expect traffic with this peer (allow/accept it).</summary>
        void OpenSession(PeerId peer);

        /// <summary>Tear down the connection to this peer and stop accepting them.</summary>
        void CloseSession(PeerId peer);

        /// <summary>Per-frame housekeeping. Legacy P2P: nothing. Sockets later: callback pumping.</summary>
        void Poll();

        /// <summary>Fired when a connection to a peer fails (timeout, NAT failure, peer gone).</summary>
        event Action<PeerId> ConnectionFailed;
    }
}
