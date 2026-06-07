using System;
using System.Collections.Generic;
using MegastoreCoop.Net.Core;
using UnityEngine;

namespace MegastoreCoop.Net.Players
{
    /// <summary>
    /// Reads the LOCAL player's position+yaw. Returns false when there is no player
    /// (main menu, loading). Injected: the game wires it to GameRefs; tests wire fakes.
    /// </summary>
    public delegate bool LocalPlayerSampler(out Vector3 position, out float yaw);

    /// <summary>
    /// THE MILESTONE MODULE — synchronized remote-player avatars.
    ///
    /// Wire protocol (one message, range 0x0010–0x001F):
    ///   TRANSFORM { who:PeerId, pos:Vector3, yaw:float } @ ~15 Hz, UNRELIABLE
    ///   (position is ephemeral: a lost packet is superseded by the next one 66 ms later,
    ///   so resending old ones — "reliable" — would only add latency.)
    ///
    /// Topology (star, host-authoritative relay):
    ///   client → host : its own transform            (each client owns its own avatar)
    ///   host   → all  : every player's transform     (host relays; sender drops its echo)
    ///
    /// Bodies: spawned lazily on the first sample from a peer, destroyed on peer-leave,
    /// session-stop, or when WE leave the store (no world to stand in). Rendering and
    /// smoothing live behind IAvatarBody — not this module's business.
    /// </summary>
    public sealed class AvatarModule : NetworkModuleBase
    {
        public const ushort MsgTransform = 0x0010;

        private const float SendHz = 15f;
        private const float SendInterval = 1f / SendHz;

        private readonly LocalPlayerSampler _sampleLocal;
        private readonly Func<NetPlayer, IAvatarBody> _createBody;
        private readonly Dictionary<ulong, IAvatarBody> _bodies = new Dictionary<ulong, IAvatarBody>();
        private float _sinceLastSend;

        public AvatarModule(LocalPlayerSampler sampleLocal, Func<NetPlayer, IAvatarBody> createBody)
        {
            _sampleLocal = sampleLocal ?? throw new ArgumentNullException(nameof(sampleLocal));
            _createBody = createBody ?? throw new ArgumentNullException(nameof(createBody));
        }

        public override string Name => "Avatars";

        public override void Init(INetContext ctx)
        {
            base.Init(ctx);
            ctx.Router.Register(MsgTransform, OnTransform);
        }

        // ---------------------------------------------------------------- send side

        public override void Tick(float dt)
        {
            bool inWorld = _sampleLocal(out Vector3 pos, out float yaw);

            // We left the store → nothing to stand in; drop all bodies until we're back.
            if (!inWorld)
            {
                if (_bodies.Count > 0) DestroyAllBodies("left the store");
                return;
            }

            _sinceLastSend += dt;
            if (_sinceLastSend < SendInterval) return;
            _sinceLastSend = 0f;

            var w = new NetWriter(MsgTransform).Peer(Ctx.LocalId).Vec3(pos).Float(yaw);
            if (Ctx.IsHost) Ctx.Broadcast(w, SendMode.Unreliable);   // host fans out directly
            else Ctx.SendToHost(w, SendMode.Unreliable);             // clients talk upward
        }

        // ---------------------------------------------------------------- receive side

        private void OnTransform(NetReader r, Peer sender)
        {
            PeerId who = r.Peer();
            Vector3 pos = r.Vec3();
            float yaw = r.Float();

            // Echo guard: the host's relay includes our own transform — drop it.
            if (who == Ctx.LocalId) return;

            // Star relay: the host forwards every client transform to everyone. The
            // original sender receives a copy and drops it via the guard above — one
            // wasted packet per relay, in exchange for dead-simple send logic. Fine at ≤4 players.
            if (Ctx.IsHost)
                Ctx.Broadcast(new NetWriter(MsgTransform).Peer(who).Vec3(pos).Float(yaw), SendMode.Unreliable);

            // No store around us → no body to move. Samples are ephemeral; skip freely.
            if (!_sampleLocal(out _, out _)) return;

            // Name intentionally not taken from `sender` — on a relayed packet the sender
            // is the host, not the player. Real names arrive via the lobby (PeerJoined).
            NetPlayer player = Ctx.Players.GetOrCreate(who, null);

            if (!_bodies.TryGetValue(who.Value, out IAvatarBody body))
            {
                body = _createBody(player);
                _bodies[who.Value] = body;
                Ctx.Log.LogInfo($"Avatar spawned for {player.Name}.");
            }
            body.PushSample(pos, yaw);
        }

        // ---------------------------------------------------------------- lifecycle

        // No SendInitialState override: the transform stream is self-healing — a late
        // joiner has everyone's avatar within one send interval (~66 ms) anyway.

        public override void OnPeerLeft(Peer peer)
        {
            if (_bodies.TryGetValue(peer.Id.Value, out IAvatarBody body))
            {
                body.Destroy();
                _bodies.Remove(peer.Id.Value);
                Ctx.Log.LogInfo($"Avatar removed for {peer.Name}.");
            }
        }

        public override void OnSessionStop() => DestroyAllBodies("session ended");

        private void DestroyAllBodies(string why)
        {
            foreach (IAvatarBody body in _bodies.Values) body.Destroy();
            _bodies.Clear();
            Ctx.Log.LogInfo($"All avatars removed ({why}).");
        }
    }
}
