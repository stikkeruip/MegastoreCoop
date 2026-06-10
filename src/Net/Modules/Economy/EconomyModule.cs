using MegastoreCoop.Net.Core;

namespace MegastoreCoop.Net.Economy
{
    /// <summary>
    /// Shared money — the second synced system, and the first proof that "a feature is just
    /// a new module": it claims its own message ids + handlers and reuses the authority rule,
    /// the router, the serializer, and the late-join hook WITHOUT editing one line of
    /// Net/Core, the transport, or the avatar module. (See ARCHITECTURE.md §6.)
    ///
    /// Wire protocol (range 0x0020–0x002F), both RELIABLE — money is not ephemeral the way a
    /// position sample is; every change must arrive:
    ///   MONEY_INTENT { delta:float }   client → host : "my game tried to change money by delta"
    ///   MONEY_STATE  { balance:float } host → all    : "the authoritative balance is now X"
    ///
    /// The authority rule, applied to money:
    ///   • A client NEVER moves its own balance. When its game tries to (sell an item, pay a
    ///     bill), our Harmony prefix catches it, sends an INTENT, and skips the local change.
    ///     The client's number only moves when the host's STATE comes back.
    ///   • The HOST runs the real economy logic — for its own actions AND for applied client
    ///     intents — and broadcasts the resulting balance to everyone.
    /// One place where money is real (the host) is exactly what kills SuperMP's "infinite
    /// money on the client" class of bug.
    ///
    /// This module is game-free: it speaks only floats and IEconomyBridge, so the whole flow
    /// is exercised in the loopback harness (TestEconomySync) — no game, no Steam.
    /// </summary>
    public sealed class EconomyModule : NetworkModuleBase
    {
        public const ushort MsgMoneyIntent = 0x0020;   // client → host : signed delta
        public const ushort MsgMoneyState  = 0x0021;   // host → all    : absolute balance

        private readonly IEconomyBridge _economy;

        public EconomyModule(IEconomyBridge economy)
        {
            _economy = economy ?? throw new System.ArgumentNullException(nameof(economy));
        }

        public override string Name => "Economy";

        public override void Init(INetContext ctx)
        {
            base.Init(ctx);
            ctx.Router.Register(MsgMoneyIntent, OnIntent);
            ctx.Router.Register(MsgMoneyState, OnState);
        }

        // ------------------------------------------------------- seam called by MoneyPatches

        /// <summary>
        /// CLIENT side — called by the Harmony PREFIX in place of a local money change:
        /// forward the attempt to the host and let it decide. A no-op on host/offline, where
        /// the original method is allowed to run normally.
        /// </summary>
        public void RequestDelta(float signedDelta)
        {
            if (!Ctx.IsClient) return;
            Ctx.SendToHost(new NetWriter(MsgMoneyIntent).Float(signedDelta));   // Reliable (default)
        }

        /// <summary>
        /// HOST side — called by the Harmony POSTFIX after the real balance changed, for any
        /// reason (the host's own sale, a daily cost, or an applied client intent). One funnel,
        /// one broadcast: every peer converges on the host's number.
        /// </summary>
        public void OnHostMoneyChanged()
        {
            if (!Ctx.IsHost) return;
            Ctx.Broadcast(new NetWriter(MsgMoneyState).Float(_economy.ReadBalance()));   // Reliable
        }

        // ------------------------------------------------------- receive side

        private void OnIntent(NetReader r, Peer sender)
        {
            if (!Ctx.IsHost) return;                  // authority lives on the host alone
            float delta = r.Float();

            // Run the REAL economy logic. That trips the host postfix, which broadcasts the
            // new balance to everyone — so we deliberately do NOT broadcast here (it would double).
            _economy.ApplyDelta(delta);
        }

        private void OnState(NetReader r, Peer sender)
        {
            float balance = r.Float();

            // Mirror the host by moving our balance the remaining distance to its number.
            // Going through the real Add/Remove (inside ApplyDelta) is what refreshes the HUD.
            // Each STATE is absolute, so any drift self-corrects on the next broadcast.
            _economy.ApplyDelta(balance - _economy.ReadBalance());
        }

        // ------------------------------------------------------- late join

        /// <summary>HOST ONLY: a newcomer needs the current balance before they touch anything.</summary>
        public override void SendInitialState(Peer peer)
        {
            if (!Ctx.IsHost) return;
            Ctx.SendTo(peer.Id, new NetWriter(MsgMoneyState).Float(_economy.ReadBalance()));
        }
    }
}
