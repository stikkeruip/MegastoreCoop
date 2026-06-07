using System;
using System.Collections.Generic;
using BepInEx.Logging;
using MegastoreCoop.Net.Players;

namespace MegastoreCoop.Net.Core
{
    /// <summary>
    /// The orchestrator — the only stateful core object. It owns the transport, the
    /// session, the router, the module host and the player registry, and it implements
    /// INetContext (the restricted view handed to modules).
    ///
    /// What it does every frame (Pump): transport housekeeping → drain all waiting
    /// packets through the router → tick the modules. That's the whole core loop.
    /// </summary>
    public sealed class NetManager : INetContext
    {
        /// <summary>The running instance — for Harmony patches, which must be static.</summary>
        public static NetManager Active { get; private set; }

        private readonly ITransport _transport;
        private readonly ISession _session;
        private readonly ManualLogSource _log;
        private readonly HashSet<ushort> _unknownWarned = new HashSet<ushort>();

        public ModuleHost Modules { get; }
        public MessageRouter Router { get; }
        public PlayerRegistry Players { get; }

        public NetRole Role { get; private set; } = NetRole.Offline;
        public bool IsHost => Role == NetRole.Host;
        public bool IsClient => Role == NetRole.Client;
        public bool IsOnline => Role != NetRole.Offline;
        public PeerId LocalId => _session.LocalId;
        public IReadOnlyList<Peer> Peers => _session.Peers;
        public ManualLogSource Log => _log;

        public NetManager(ITransport transport, ISession session, ManualLogSource log)
        {
            _transport = transport;
            _session = session;
            _log = log;
            Router = new MessageRouter();
            Players = new PlayerRegistry();
            Modules = new ModuleHost(log);
            Active = this;
        }

        /// <summary>Wire session events and init all registered modules. Call once from Plugin.Awake.</summary>
        public void Initialize()
        {
            _session.Started += OnSessionStarted;
            _session.Stopped += OnSessionStopped;
            _session.PeerJoined += OnPeerJoined;
            _session.PeerLeft += OnPeerLeft;
            _transport.ConnectionFailed += peer => _log.LogWarning($"Transport reports connection failure with {peer}.");

            Modules.InitAll(this);
        }

        // ------------------------------------------------------------------ user actions

        public void StartHost()
        {
            if (!_transport.IsAvailable) { _log.LogWarning("Steam is not available — cannot host."); return; }
            _session.Host();
        }

        public void Leave() => _session.Leave();

        /// <summary>INetContext alias for Leave() — lets a module (e.g. a rejected handshake) exit.</summary>
        public void LeaveSession() => Leave();

        public void Shutdown()
        {
            Leave();
            if (Active == this) Active = null;
        }

        // ------------------------------------------------------------------ session events

        private void OnSessionStarted()
        {
            Role = _session.IsHost ? NetRole.Host : NetRole.Client;
            Players.SetLocal(_session.LocalId, _session.LocalName);

            if (IsHost)
            {
                // Stamp our version on the lobby so clients can pre-check before joining (gate lands in Step 2).
                _session.SetLobbyData("mc_version", Protocol.ModVersion);
            }
            else
            {
                // Clients expect traffic with the host from the start.
                _transport.OpenSession(_session.HostId);
            }

            _log.LogInfo($"Session started — we are the {Role}.");
            Modules.SessionStart();
        }

        private void OnSessionStopped()
        {
            Modules.SessionStop();
            Players.Clear();
            Role = NetRole.Offline;
            _unknownWarned.Clear();
        }

        private void OnPeerJoined(Peer peer)
        {
            Players.GetOrCreate(peer.Id, peer.Name);
            _transport.OpenSession(peer.Id);
            Modules.PeerJoined(peer);

            // The late-join hook: the host pushes current state (existing players now;
            // money/boxes/customers in future modules) to the newcomer.
            if (IsHost) Modules.SendInitialState(peer);
        }

        private void OnPeerLeft(Peer peer)
        {
            Modules.PeerLeft(peer);
            Players.Remove(peer.Id);
            _transport.CloseSession(peer.Id);
        }

        // ------------------------------------------------------------------ per-frame pump

        /// <summary>Call once per frame from Plugin.Update.</summary>
        public void Pump(float dt)
        {
            _transport.Poll();
            if (!IsOnline) return;

            // Drain everything that arrived since last frame (with a sanity cap so a
            // packet flood can never freeze a frame forever).
            int drained = 0;
            while (drained++ < 512 && _transport.TryReceive(out PeerId sender, out byte[] data, out int length))
            {
                try
                {
                    var reader = new NetReader(data, length);
                    var peer = ResolvePeer(sender);
                    if (!Router.Dispatch(reader, peer) && _unknownWarned.Add(reader.MsgId))
                        _log.LogWarning($"Unknown message id 0x{reader.MsgId:X4} from {peer} (warned once).");
                }
                catch (Exception e)
                {
                    // One malformed packet must never kill the pump.
                    _log.LogError($"Packet from {sender} failed to process: {e}");
                }
            }

            Modules.Tick(dt);
        }

        /// <summary>
        /// Map a sender id to the session's Peer record. If a packet races ahead of the
        /// lobby's member-joined event, fall back to a transient record instead of dropping it.
        /// </summary>
        private Peer ResolvePeer(PeerId id)
        {
            var peers = _session.Peers;
            for (int i = 0; i < peers.Count; i++)
                if (peers[i].Id == id) return peers[i];
            return new Peer { Id = id, Name = id.ToString(), IsHost = id == _session.HostId };
        }

        // ------------------------------------------------------------------ INetContext sends

        public void SendTo(PeerId peer, NetWriter w, SendMode mode = SendMode.Reliable)
        {
            var bytes = w.ToArray();
            _transport.Send(peer, bytes, bytes.Length, mode);
        }

        public void SendToHost(NetWriter w, SendMode mode = SendMode.Reliable)
        {
            if (!IsClient) { _log.LogWarning("SendToHost called but we are not a client — dropped."); return; }
            SendTo(_session.HostId, w, mode);
        }

        /// <summary>
        /// Send to every remote peer. By convention only the HOST fans state out this way
        /// (star topology) — clients talk upward with SendToHost.
        /// </summary>
        public void Broadcast(NetWriter w, SendMode mode = SendMode.Reliable)
        {
            var bytes = w.ToArray();
            var peers = _session.Peers;
            for (int i = 0; i < peers.Count; i++)
                _transport.Send(peers[i].Id, bytes, bytes.Length, mode);
        }
    }
}
