using System;
using MegastoreCoop.Net.Core;

namespace MegastoreCoop.Net.Economy
{
    /// <summary>
    /// Shared money — the first value-sync, now split along the line SyncedValue&lt;T&gt; drew
    /// when it was extracted from this module + TimeModule (the rule-of-three step):
    ///
    ///   • the STATE half (MONEY_STATE 0x0021, host → all, absolute balance) lives in a
    ///     SyncedValue&lt;float&gt; — broadcast on change, host-guarded apply, late-join push;
    ///   • the INTENT half (MONEY_INTENT 0x0020, client → host) stays HERE, because intents
    ///     are deliberately not part of the helper — time has none, and future systems
    ///     (stock, checkout) will need richer arbitration than a scalar forward.
    ///
    /// The wire is UNCHANGED: same two msg ids, same payloads (float delta / float balance),
    /// so old and new builds stay compatible and ModVersion stays put.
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
        private readonly SyncedValue<float> _balance;

        public EconomyModule(IEconomyBridge economy)
        {
            _economy = economy ?? throw new ArgumentNullException(nameof(economy));
            _balance = new SyncedValue<float>(
                MsgMoneyState,
                (out float v) => { v = _economy.ReadBalance(); return true; },   // money always exists
                // Mirror the host by moving our balance the remaining distance to its number.
                // Going through the real Add/Remove (inside ApplyDelta) is what refreshes the
                // HUD. Each STATE is absolute, so any drift self-corrects on the next one.
                v => _economy.ApplyDelta(v - _economy.ReadBalance()),
                (w, v) => w.Float(v),                                            // exact bytes as before
                r => r.Float());
        }

        public override string Name => "Economy";

        public override void Init(INetContext ctx)
        {
            base.Init(ctx);
            ctx.Router.Register(MsgMoneyIntent, OnIntent);   // the intent half stays hand-wired
            _balance.Register(ctx);                          // the state half is the helper's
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
        /// one broadcast: every peer converges on the host's number. (The event path of the
        /// helper — the postfix IS the change detector, so no polling and no diff needed.)
        /// </summary>
        public void OnHostMoneyChanged() => _balance.NotifyChanged(Ctx);

        // ------------------------------------------------------- receive side (intents only)

        private void OnIntent(NetReader r, Peer sender)
        {
            if (!Ctx.IsHost) return;                  // authority lives on the host alone
            float delta = r.Float();

            // Run the REAL economy logic. That trips the host postfix, which broadcasts the
            // new balance to everyone — so we deliberately do NOT broadcast here (it would double).
            _economy.ApplyDelta(delta);
        }

        // ------------------------------------------------------- late join

        /// <summary>HOST ONLY: a newcomer needs the current balance before they touch anything.</summary>
        public override void SendInitialState(Peer peer) => _balance.SendInitialState(Ctx, peer.Id);

        /// <summary>Forget the last broadcast balance so a fresh session starts clean.</summary>
        public override void OnSessionStop() => _balance.Reset();
    }
}
