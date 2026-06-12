using System;
using System.Collections.Generic;

namespace MegastoreCoop.Net.Core
{
    /// <summary>
    /// Reads the current local value. Returns false when the value doesn't exist yet
    /// (e.g. the game's TimeManager hasn't spawned because we're in the menu) — the
    /// helper then simply does nothing until it does. Money's read always succeeds;
    /// it just returns true unconditionally.
    /// (A custom delegate because Func&lt;T&gt; can't carry an out param.)
    /// </summary>
    public delegate bool TryReadValue<T>(out T value);

    /// <summary>
    /// The extracted common core of a HOST-AUTHORITATIVE VALUE-SYNC — the pattern money
    /// (EconomyModule) and day/time (TimeModule) were both hand-written as first, per the
    /// rule of three. It owns exactly the STATE half they shared:
    ///
    ///   • one STATE msg id, host → all, RELIABLE, payload = an ABSOLUTE value
    ///     (never a delta, so a missed packet self-corrects on the next one);
    ///   • OnState: host-guarded apply — the host's value is the only truth, so an
    ///     inbound STATE (buggy or rogue client) never moves it; only clients apply;
    ///   • SendInitialState: push the current value to a late joiner;
    ///   • change detection with a diff, so the wire only carries real changes.
    ///
    /// The two axes where money and time DIFFER stay deliberately pluggable:
    ///
    ///   1. CHANGE DETECTION. Time is pollable: call PollTick() each frame; it reads,
    ///      diffs against the last broadcast, and sends only on a real change. Money is
    ///      event-driven: its Harmony postfix already KNOWS the value changed, so it calls
    ///      NotifyChanged(), which broadcasts unconditionally. A module uses one or the
    ///      other (or both).
    ///   2. CLIENT INTENTS are NOT here. Time has none (clients are pure consumers).
    ///      Money keeps its own INTENT msg + handler in EconomyModule. The helper is the
    ///      state-down half only.
    ///
    /// T crosses the wire via the injected write/read lambdas, so the payload bytes are
    /// exactly whatever the module wrote by hand before — same ids, same layout, no
    /// ModVersion bump.
    ///
    /// Game-free and Steam-free (it speaks only INetContext + NetWriter/NetReader), so it
    /// lives in Net/Core next to NetWriter and is proven in the loopback harness.
    /// </summary>
    public sealed class SyncedValue<T>
    {
        private readonly ushort _stateMsgId;
        private readonly TryReadValue<T> _readLocal;
        private readonly Action<T> _applyLocal;
        private readonly Action<NetWriter, T> _write;
        private readonly Func<NetReader, T> _read;
        private readonly IEqualityComparer<T> _eq;

        private INetContext _ctx;

        // Diff baseline: the last value we BROADCAST (targeted late-join sends don't count —
        // the other peers never saw those). _hasSent disambiguates "never sent" from
        // "last sent happens to equal default(T)".
        private bool _hasSent;
        private T _lastSent;

        public SyncedValue(ushort stateMsgId,
                           TryReadValue<T> readLocal,
                           Action<T> applyLocal,
                           Action<NetWriter, T> write,
                           Func<NetReader, T> read,
                           IEqualityComparer<T> eq = null)
        {
            _stateMsgId = stateMsgId;
            _readLocal  = readLocal  ?? throw new ArgumentNullException(nameof(readLocal));
            _applyLocal = applyLocal ?? throw new ArgumentNullException(nameof(applyLocal));
            _write      = write      ?? throw new ArgumentNullException(nameof(write));
            _read       = read       ?? throw new ArgumentNullException(nameof(read));
            _eq         = eq ?? EqualityComparer<T>.Default;
        }

        /// <summary>Call from the module's Init: claims the STATE msg id on the router.</summary>
        public void Register(INetContext ctx)
        {
            _ctx = ctx ?? throw new ArgumentNullException(nameof(ctx));
            ctx.Router.Register(_stateMsgId, OnState);
        }

        /// <summary>
        /// POLL path (time-style) — call from the module's Tick. Host only: reads the value,
        /// and broadcasts iff it differs from the last broadcast. Quiet by construction:
        /// one packet per real change, no per-frame spam, and no Harmony hook needed on
        /// whatever produces the value.
        /// </summary>
        public void PollTick(INetContext ctx)
        {
            if (ctx == null || !ctx.IsHost) return;
            if (!_readLocal(out T v)) return;                    // value doesn't exist yet
            if (_hasSent && _eq.Equals(v, _lastSent)) return;    // nothing actually changed
            BroadcastNow(ctx, v);
        }

        /// <summary>
        /// EVENT path (money-style) — call when something that already detected the change
        /// (a Harmony postfix) fires. Host only; broadcasts the current value unconditionally,
        /// because the caller is the change detector. Safe no-op on clients/offline, so the
        /// caller doesn't need its own role guard.
        /// </summary>
        public void NotifyChanged(INetContext ctx)
        {
            if (ctx == null || !ctx.IsHost) return;
            if (!_readLocal(out T v)) return;
            BroadcastNow(ctx, v);
        }

        /// <summary>
        /// Late-join hook — call from the module's SendInitialState. Host only: pushes the
        /// current value to that one peer. Deliberately does NOT move the diff baseline:
        /// this is a targeted send the other peers never saw, so the next PollTick must
        /// still judge "changed?" against what was last BROADCAST.
        /// </summary>
        public void SendInitialState(INetContext ctx, PeerId peer)
        {
            if (ctx == null || !ctx.IsHost) return;
            if (!_readLocal(out T v)) return;
            ctx.SendTo(peer, Pack(v));                           // Reliable (default)
        }

        /// <summary>Call from the module's OnSessionStop: a fresh session re-sends from scratch.</summary>
        public void Reset()
        {
            _hasSent = false;
            _lastSent = default;
        }

        // ------------------------------------------------------------------ internals

        private void BroadcastNow(INetContext ctx, T v)
        {
            _hasSent = true;
            _lastSent = v;
            ctx.Broadcast(Pack(v));                              // Reliable (default)
        }

        private NetWriter Pack(T v)
        {
            var w = new NetWriter(_stateMsgId);
            _write(w, v);
            return w;
        }

        /// <summary>
        /// A STATE arrived. Authority guard first: the host ignores inbound STATE — its own
        /// value is the truth and only clients mirror. Then apply the absolute value through
        /// the module's lambda (which routes through the game bridge → HUD repaints et al).
        /// </summary>
        private void OnState(NetReader r, Peer sender)
        {
            if (_ctx == null || _ctx.IsHost) return;
            _applyLocal(_read(r));
        }
    }
}
