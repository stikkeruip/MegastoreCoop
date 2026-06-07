using System.Collections.Generic;
using MegastoreCoop.Net.Core;
using UnityEngine;

namespace MegastoreCoop.Net.Players
{
    /// <summary>
    /// One player as the NETWORK sees them — local or remote.
    /// For remotes, Avatar will hold the visible stand-in body once the AvatarModule
    /// spawns it (Step 5); the interpolation buffer arrives with Step 7. Keeping the
    /// class here from day one means later steps extend it without touching interfaces.
    /// </summary>
    public sealed class NetPlayer
    {
        public PeerId Id;
        public string Name;
        public bool IsLocal;

        /// <summary>The remote player's visible body. Always null for the local player.</summary>
        public GameObject Avatar;

        public override string ToString() => $"{Name} ({Id}){(IsLocal ? " [local]" : "")}";
    }

    /// <summary>
    /// peers ↔ players. Avatars need it now; later every per-player concern reuses it
    /// (who carries which box, whose money intent, who scanned an item).
    /// NetManager keeps it in sync with the session: join → GetOrCreate, leave → Remove.
    /// </summary>
    public sealed class PlayerRegistry
    {
        private readonly Dictionary<ulong, NetPlayer> _players = new Dictionary<ulong, NetPlayer>();

        public NetPlayer Local { get; private set; }

        public IEnumerable<NetPlayer> All => _players.Values;

        public IEnumerable<NetPlayer> Remotes
        {
            get { foreach (var p in _players.Values) if (!p.IsLocal) yield return p; }
        }

        public int Count => _players.Count;

        /// <summary>Called by NetManager when a session starts — registers ourselves.</summary>
        public NetPlayer SetLocal(PeerId id, string name)
        {
            var p = GetOrCreate(id, name);
            p.IsLocal = true;
            Local = p;
            return p;
        }

        public bool TryGet(PeerId id, out NetPlayer player) => _players.TryGetValue(id.Value, out player);

        /// <summary>Idempotent: returns the existing record or creates a bare one.</summary>
        public NetPlayer GetOrCreate(PeerId id, string name)
        {
            if (!_players.TryGetValue(id.Value, out var p))
            {
                p = new NetPlayer { Id = id, Name = name ?? id.ToString() };
                _players[id.Value] = p;
            }
            else if (!string.IsNullOrEmpty(name))
            {
                p.Name = name;   // refresh persona name if we learned it late
            }
            return p;
        }

        /// <summary>Removes the record and destroys its avatar body, if one was spawned.</summary>
        public void Remove(PeerId id)
        {
            if (_players.TryGetValue(id.Value, out var p))
            {
                if (p.Avatar != null) Object.Destroy(p.Avatar);
                _players.Remove(id.Value);
                if (p.IsLocal) Local = null;
            }
        }

        /// <summary>Session over: destroy every avatar and forget everyone.</summary>
        public void Clear()
        {
            foreach (var p in _players.Values)
                if (p.Avatar != null) Object.Destroy(p.Avatar);
            _players.Clear();
            Local = null;
        }
    }
}
