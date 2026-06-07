using System.Collections.Generic;
using BepInEx.Logging;
using MegastoreCoop.Net.Players;

namespace MegastoreCoop.Net.Core
{
    public enum NetRole { Offline, Host, Client }

    /// <summary>
    /// The controlled view of the network that the core hands to each module.
    /// Modules talk to the network ONLY through this — never to ITransport, ISession,
    /// or any static directly. That keeps every module swappable and testable.
    /// </summary>
    public interface INetContext
    {
        NetRole Role { get; }
        bool IsHost { get; }
        bool IsClient { get; }
        bool IsOnline { get; }
        PeerId LocalId { get; }

        /// <summary>Remote peers currently in the session.</summary>
        IReadOnlyList<Peer> Peers { get; }

        MessageRouter Router { get; }
        PlayerRegistry Players { get; }
        ManualLogSource Log { get; }

        void SendToHost(NetWriter w, SendMode mode = SendMode.Reliable);
        void SendTo(PeerId peer, NetWriter w, SendMode mode = SendMode.Reliable);

        /// <summary>Send to every remote peer (used by the host to fan out state).</summary>
        void Broadcast(NetWriter w, SendMode mode = SendMode.Reliable);

        /// <summary>Politely exit the current session (e.g. the host rejected us, or we got kicked).</summary>
        void LeaveSession();
    }

    /// <summary>
    /// One self-contained synced concern. Avatars are the first; economy, day cycle,
    /// boxes, checkout, customers each become one of these later — a new file that
    /// registers itself, never an edit to the core.
    ///
    /// THE AUTHORITY RULE every module follows (encoded once, here, in words):
    /// the HOST simulates the world; a client is authoritative only over its OWN avatar;
    /// clients send intents; the host validates, mutates, and broadcasts results.
    /// </summary>
    public interface INetworkModule
    {
        string Name { get; }

        /// <summary>Called once at startup. Register message ids (ctx.Router.Register) here.</summary>
        void Init(INetContext ctx);

        /// <summary>We went online — host created a lobby, or we entered one as client.</summary>
        void OnSessionStart();

        /// <summary>Another peer connected to the session.</summary>
        void OnPeerJoined(Peer peer);

        /// <summary>
        /// HOST ONLY: push this module's current state to a freshly joined peer
        /// (the late-join hook — e.g. existing players now, current balance later).
        /// </summary>
        void SendInitialState(Peer peer);

        /// <summary>A peer disconnected.</summary>
        void OnPeerLeft(Peer peer);

        /// <summary>Per frame, main thread, only while online.</summary>
        void Tick(float dt);

        /// <summary>We went offline — undo everything OnSessionStart/joins built up.</summary>
        void OnSessionStop();
    }

    /// <summary>
    /// Convenience base: override only what your module needs. (We use an abstract base
    /// instead of C# default interface methods — friendlier and safe on Unity's Mono.)
    /// </summary>
    public abstract class NetworkModuleBase : INetworkModule
    {
        protected INetContext Ctx;

        public abstract string Name { get; }

        public virtual void Init(INetContext ctx) { Ctx = ctx; }
        public virtual void OnSessionStart() { }
        public virtual void OnPeerJoined(Peer peer) { }
        public virtual void SendInitialState(Peer peer) { }
        public virtual void OnPeerLeft(Peer peer) { }
        public virtual void Tick(float dt) { }
        public virtual void OnSessionStop() { }
    }
}
