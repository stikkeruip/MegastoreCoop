using System;
using System.Collections.Generic;
using MegastoreCoop.Net.Core;

namespace MegastoreCoop.Tests
{
    /// <summary>
    /// A scripted ISession: tests call the Simulate* methods to act out exactly what
    /// SteamLobby would do (lobby created, a member joined, someone left...), so the
    /// code under test can't tell the difference.
    /// </summary>
    public sealed class LoopbackSession : ISession
    {
        private readonly List<Peer> _peers = new List<Peer>();
        private readonly Dictionary<string, string> _lobbyData = new Dictionary<string, string>();

        public LoopbackSession(PeerId localId, string localName)
        {
            LocalId = localId;
            LocalName = localName;
        }

        public SessionState State { get; private set; } = SessionState.Offline;
        public PeerId LocalId { get; }
        public string LocalName { get; }
        public PeerId HostId { get; private set; } = PeerId.None;
        public bool IsHost { get; private set; }
        public IReadOnlyList<Peer> Peers => _peers;

        public event Action Started;
        public event Action Stopped;
        public event Action<Peer> PeerJoined;
        public event Action<Peer> PeerLeft;

        public bool IsMember(PeerId id)
        {
            if (State != SessionState.Connected) return false;
            if (id == LocalId) return true;
            for (int i = 0; i < _peers.Count; i++) if (_peers[i].Id == id) return true;
            return false;
        }

        public void Host(int maxMembers = 4)
        {
            HostId = LocalId;
            IsHost = true;
            State = SessionState.Connected;
            Started?.Invoke();
        }

        public void InviteOverlay() { /* nothing to pop in a console */ }

        /// <summary>Pretend we accepted an invite and entered <paramref name="host"/>'s lobby.</summary>
        public void SimulateEnterAsClient(PeerId host, string hostName)
        {
            HostId = host;
            IsHost = false;
            State = SessionState.Connected;
            Started?.Invoke();
            SimulatePeerJoined(host, hostName);   // the host was already in the lobby
        }

        /// <summary>What SteamLobby does when LobbyChatUpdate says someone entered.</summary>
        public void SimulatePeerJoined(PeerId id, string name)
        {
            var peer = new Peer { Id = id, Name = name, IsHost = id == HostId };
            _peers.Add(peer);
            PeerJoined?.Invoke(peer);
        }

        /// <summary>What SteamLobby does when LobbyChatUpdate says someone left.</summary>
        public void SimulatePeerLeft(PeerId id)
        {
            for (int i = 0; i < _peers.Count; i++)
            {
                if (_peers[i].Id != id) continue;
                var peer = _peers[i];
                _peers.RemoveAt(i);
                PeerLeft?.Invoke(peer);
                return;
            }
        }

        public void Leave()
        {
            if (State == SessionState.Offline) return;
            for (int i = _peers.Count - 1; i >= 0; i--)
            {
                var peer = _peers[i];
                _peers.RemoveAt(i);
                PeerLeft?.Invoke(peer);
            }
            HostId = PeerId.None;
            IsHost = false;
            State = SessionState.Offline;
            Stopped?.Invoke();
        }

        public void SetLobbyData(string key, string value) => _lobbyData[key] = value;
        public string GetLobbyData(string key) => _lobbyData.TryGetValue(key, out var v) ? v : "";
    }
}
