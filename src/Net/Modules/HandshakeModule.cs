using MegastoreCoop.Net.Core;

namespace MegastoreCoop.Net.Modules
{
    /// <summary>
    /// The connection gate (Step 2). Flow:
    ///
    ///   client → host  HELLO   { protocolVersion, modVersion, name }
    ///   host   → client WELCOME{ hostName }            (versions match)
    ///   host   → client REJECT { reason }              (mismatch → client logs + leaves)
    ///
    /// Why both versions: Protocol.Version is the WIRE format (bumped on breaking packet
    /// changes); ModVersion is the build (bumped per release). Either differing means the
    /// two builds cannot safely exchange gameplay packets, so they refuse each other
    /// BEFORE any gameplay message flows — that's the whole defense against desync bugs
    /// between mismatched installs.
    ///
    /// Note: a rejected peer may technically stay in the Steam lobby (Steam has no kick),
    /// but the host never welcomes them and they leave themselves. Friends-only lobbies +
    /// this gate is the right level of defense for friend-coop; ignoring packets from
    /// un-welcomed peers at the router level is a Step 9 hardening option if ever needed.
    /// </summary>
    public sealed class HandshakeModule : NetworkModuleBase
    {
        // This module owns the core range 0x0000–0x000F (see MessageRouter for the map).
        private const ushort MsgHello   = 0x0001;   // client → host: who I am, what I run
        private const ushort MsgWelcome = 0x0002;   // host → client: versions match, you're in
        private const ushort MsgReject  = 0x0003;   // host → client: refused, human-readable reason

        // Test seam: the loopback harness overrides these on ONE side to simulate a peer
        // built from different code. In the real game they always equal the constants.
        internal ushort ProtocolVersionOverride = Protocol.Version;
        internal string ModVersionOverride = Protocol.ModVersion;

        public override string Name => "Handshake";

        public override void Init(INetContext ctx)
        {
            base.Init(ctx);
            ctx.Router.Register(MsgHello, OnHello);
            ctx.Router.Register(MsgWelcome, OnWelcome);
            ctx.Router.Register(MsgReject, OnReject);
        }

        public override void OnSessionStart()
        {
            // The client speaks first. (This very first packet also opens the Steam P2P
            // session — the host's transport accepts it on arrival.)
            if (!Ctx.IsClient) return;

            Ctx.SendToHost(new NetWriter(MsgHello)
                .UShort(ProtocolVersionOverride)
                .Str(ModVersionOverride)
                .Str(Ctx.Players.Local != null ? Ctx.Players.Local.Name : ""));

            Ctx.Log.LogInfo($"Sent handshake to the host (mod {ModVersionOverride}, protocol {ProtocolVersionOverride})...");
        }

        private void OnHello(NetReader reader, Peer sender)
        {
            if (!Ctx.IsHost) return;   // only the host answers handshakes

            ushort theirProto = reader.UShort();
            string theirMod   = reader.Str();
            string theirName  = reader.Str();

            if (theirProto != ProtocolVersionOverride || theirMod != ModVersionOverride)
            {
                string reason = $"version mismatch — host runs mod {ModVersionOverride} (protocol {ProtocolVersionOverride}), " +
                                $"you run mod {theirMod} (protocol {theirProto}). Both players need the same mod build.";
                Ctx.Log.LogWarning($"REJECTED {theirName} ({sender.Id}): {reason}");
                Ctx.SendTo(sender.Id, new NetWriter(MsgReject).Str(reason));
                return;
            }

            // Learn their real name immediately — this packet often beats Steam's
            // lobby-member-update, and the registry call is idempotent either way.
            Ctx.Players.GetOrCreate(sender.Id, theirName);

            Ctx.Log.LogInfo($"Handshake from {theirName} — versions match. Welcoming them in.");
            Ctx.SendTo(sender.Id, new NetWriter(MsgWelcome)
                .Str(Ctx.Players.Local != null ? Ctx.Players.Local.Name : "host"));
        }

        private void OnWelcome(NetReader reader, Peer sender)
        {
            if (!Ctx.IsClient) return;
            string hostName = reader.Str();
            Ctx.Log.LogInfo($"Host {hostName} accepted us — we are CONNECTED. ✅");
        }

        private void OnReject(NetReader reader, Peer sender)
        {
            if (!Ctx.IsClient) return;
            string reason = reader.Str();
            Ctx.Log.LogError($"Join refused: {reason}");
            Ctx.LeaveSession();   // clean exit — no half-connected limbo
        }
    }
}
