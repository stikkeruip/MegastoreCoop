using System;

namespace MegastoreCoop.Net.Core
{
    /// <summary>
    /// The identity of one player on the network. It wraps the 64-bit SteamID so that the
    /// core and all feature modules deal only in PeerId — Steamworks types stay confined
    /// to the two Steam edge files (Transport/, Session/). If we ever add a LAN transport,
    /// it can mint its own ids and nothing above the transport layer changes.
    /// </summary>
    public readonly struct PeerId : IEquatable<PeerId>
    {
        /// <summary>Raw 64-bit id (== CSteamID.m_SteamID for the Steam backend).</summary>
        public readonly ulong Value;

        public PeerId(ulong value) { Value = value; }
        public PeerId(Steamworks.CSteamID id) { Value = id.m_SteamID; }

        /// <summary>Convenience for the Steam edge files only.</summary>
        public Steamworks.CSteamID Steam => new Steamworks.CSteamID(Value);

        public bool IsValid => Value != 0;
        public static readonly PeerId None = new PeerId(0UL);

        public bool Equals(PeerId other) => Value == other.Value;
        public override bool Equals(object obj) => obj is PeerId p && p.Value == Value;
        public override int GetHashCode() => Value.GetHashCode();
        public override string ToString() => Value.ToString();
        public static bool operator ==(PeerId a, PeerId b) => a.Value == b.Value;
        public static bool operator !=(PeerId a, PeerId b) => a.Value != b.Value;
    }
}
