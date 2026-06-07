using System;
using System.Collections.Generic;
using BepInEx.Logging;
using MegastoreCoop.Net.Core;
using Steamworks;

namespace MegastoreCoop.Net.Session
{
    /// <summary>
    /// ISession implemented on SteamMatchmaking lobbies. This file owns the lobby-level
    /// Steam callbacks and translates them into the framework-neutral ISession events.
    /// It never touches packets — that's SteamP2PTransport's job.
    /// </summary>
    public sealed class SteamLobby : ISession
    {
        private readonly ManualLogSource _log;
        private readonly List<Peer> _peers = new List<Peer>();                     // remotes only
        private readonly Dictionary<ulong, Peer> _byId = new Dictionary<ulong, Peer>();

        private CSteamID _lobbyId = CSteamID.Nil;

        // Callbacks/CallResults as fields so the GC never collects them.
        private Callback<GameLobbyJoinRequested_t> _joinRequested;   // friend accepted our invite
        private Callback<LobbyChatUpdate_t> _membersChanged;          // someone joined/left the lobby
        private CallResult<LobbyCreated_t> _lobbyCreated;
        private CallResult<LobbyEnter_t> _lobbyEntered;               // bound to OUR JoinLobby call only

        public SteamLobby(ManualLogSource log) { _log = log; }

        public SessionState State { get; private set; } = SessionState.Offline;
        public PeerId LocalId => new PeerId(SteamUser.GetSteamID());
        public string LocalName => SteamFriends.GetPersonaName();
        public PeerId HostId { get; private set; } = PeerId.None;
        public bool IsHost { get; private set; }
        public IReadOnlyList<Peer> Peers => _peers;

        public event Action Started;
        public event Action Stopped;
        public event Action<Peer> PeerJoined;
        public event Action<Peer> PeerLeft;

        /// <summary>Create the Steam callbacks. Call once at startup.</summary>
        public void Init()
        {
            _joinRequested  = Callback<GameLobbyJoinRequested_t>.Create(OnJoinRequested);
            _membersChanged = Callback<LobbyChatUpdate_t>.Create(OnMembersChanged);
            _lobbyCreated   = CallResult<LobbyCreated_t>.Create(OnLobbyCreated);
            _lobbyEntered   = CallResult<LobbyEnter_t>.Create(OnLobbyEntered);
        }

        public bool IsMember(PeerId id)
        {
            if (State != SessionState.Connected) return false;
            return id == LocalId || _byId.ContainsKey(id.Value);
        }

        // ------------------------------------------------------------------ host

        public void Host(int maxMembers = 4)
        {
            if (_lobbyCreated == null) { _log.LogWarning("Networking not initialised — was Steam running at launch?"); return; }
            if (State != SessionState.Offline) { _log.LogInfo("Already in a coop session."); return; }
            _log.LogInfo("Creating a friends-only lobby...");
            State = SessionState.Hosting;
            _lobbyCreated.Set(SteamMatchmaking.CreateLobby(ELobbyType.k_ELobbyTypeFriendsOnly, maxMembers));
        }

        private void OnLobbyCreated(LobbyCreated_t e, bool ioFailure)
        {
            if (ioFailure || e.m_eResult != EResult.k_EResultOK)
            {
                _log.LogError($"Lobby creation failed: {(ioFailure ? "IO failure" : e.m_eResult.ToString())}");
                State = SessionState.Offline;
                return;
            }

            _lobbyId = new CSteamID(e.m_ulSteamIDLobby);
            HostId   = LocalId;
            IsHost   = true;
            State    = SessionState.Connected;

            _log.LogInfo("Lobby created — opening the Steam invite dialog. Pick your co-op partner!");
            Started?.Invoke();        // NetManager stamps mod-version lobby data in this event
            InviteOverlay();
        }

        public void InviteOverlay()
        {
            if (_lobbyId.IsValid()) SteamFriends.ActivateGameOverlayInviteDialog(_lobbyId);
        }

        // ------------------------------------------------------------------ join (client)

        // Fires on the FRIEND's machine when they accept an invite / click "Join Game".
        private void OnJoinRequested(GameLobbyJoinRequested_t e)
        {
            if (State != SessionState.Offline) { _log.LogWarning("Join requested while already in a session — ignoring."); return; }
            _log.LogInfo("Steam join request received — joining the lobby...");
            State = SessionState.Joining;
            _lobbyEntered.Set(SteamMatchmaking.JoinLobby(e.m_steamIDLobby));
        }

        private void OnLobbyEntered(LobbyEnter_t e, bool ioFailure)
        {
            if (ioFailure || e.m_EChatRoomEnterResponse != (uint)EChatRoomEnterResponse.k_EChatRoomEnterResponseSuccess)
            {
                _log.LogError($"Failed to enter lobby (response {e.m_EChatRoomEnterResponse}).");
                State = SessionState.Offline;
                return;
            }

            _lobbyId = new CSteamID(e.m_ulSteamIDLobby);
            HostId   = new PeerId(SteamMatchmaking.GetLobbyOwner(_lobbyId));
            IsHost   = HostId == LocalId;     // normally false on this path
            State    = SessionState.Connected;

            _log.LogInfo($"Entered lobby as CLIENT. Host = {SteamFriends.GetFriendPersonaName(HostId.Steam)}");
            Started?.Invoke();

            // Tell listeners about everyone who was already here (the host, other clients).
            int count = SteamMatchmaking.GetNumLobbyMembers(_lobbyId);
            for (int i = 0; i < count; i++)
            {
                var member = new PeerId(SteamMatchmaking.GetLobbyMemberByIndex(_lobbyId, i));
                if (member != LocalId) AddPeer(member);
            }
        }

        // ------------------------------------------------------------------ membership changes

        private void OnMembersChanged(LobbyChatUpdate_t e)
        {
            if (State != SessionState.Connected || e.m_ulSteamIDLobby != _lobbyId.m_SteamID) return;

            var who    = new PeerId(e.m_ulSteamIDUserChanged);
            var change = (EChatMemberStateChange)e.m_rgfChatMemberStateChange;
            if (who == LocalId) return;   // our own enter/leave is handled elsewhere

            if ((change & EChatMemberStateChange.k_EChatMemberStateChangeEntered) != 0)
            {
                AddPeer(who);
            }
            else
            {
                // Left, Disconnected, Kicked or Banned — all mean "gone" to us.
                RemovePeer(who);
                if (who == HostId) _log.LogWarning("The HOST left the lobby — the session is dead. Press F8 to leave cleanly.");
            }
        }

        private void AddPeer(PeerId id)
        {
            if (_byId.ContainsKey(id.Value)) return;
            var peer = new Peer
            {
                Id = id,
                Name = SteamFriends.GetFriendPersonaName(id.Steam),
                IsHost = id == HostId
            };
            _peers.Add(peer);
            _byId[id.Value] = peer;
            _log.LogInfo($"Lobby: {peer.Name} joined. Remote peers now: {_peers.Count}");
            PeerJoined?.Invoke(peer);
        }

        private void RemovePeer(PeerId id)
        {
            if (!_byId.TryGetValue(id.Value, out var peer)) return;
            _peers.Remove(peer);
            _byId.Remove(id.Value);
            _log.LogInfo($"Lobby: {peer.Name} left. Remote peers now: {_peers.Count}");
            PeerLeft?.Invoke(peer);
        }

        // ------------------------------------------------------------------ leave / teardown

        public void Leave()
        {
            if (State == SessionState.Offline) return;

            // Per-peer goodbyes first, so modules (and NetManager) clean up symmetrically
            // with how they set things up on PeerJoined.
            for (int i = _peers.Count - 1; i >= 0; i--)
            {
                var peer = _peers[i];
                _peers.RemoveAt(i);
                _byId.Remove(peer.Id.Value);
                PeerLeft?.Invoke(peer);
            }

            if (_lobbyId.IsValid()) SteamMatchmaking.LeaveLobby(_lobbyId);
            _lobbyId = CSteamID.Nil;
            HostId   = PeerId.None;
            IsHost   = false;
            State    = SessionState.Offline;

            _log.LogInfo("Left the coop session.");
            Stopped?.Invoke();
        }

        // ------------------------------------------------------------------ lobby metadata

        public void SetLobbyData(string key, string value)
        {
            if (_lobbyId.IsValid()) SteamMatchmaking.SetLobbyData(_lobbyId, key, value);
        }

        public string GetLobbyData(string key)
        {
            return _lobbyId.IsValid() ? SteamMatchmaking.GetLobbyData(_lobbyId, key) : "";
        }
    }
}
