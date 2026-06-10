using MegastoreCoop.Net.Core;

namespace MegastoreCoop.Net.DayCycle
{
    /// <summary>
    /// Shared clock — the THIRD synced system and the second value-sync (after money). Per the
    /// "rule of three" in the roadmap, money + this are the two concrete value-syncs we hand-write
    /// before extracting a reusable SyncedValue&lt;T&gt; helper from them. Like every module it claims
    /// its own message id, reuses the authority rule / router / serializer / late-join hook, and
    /// edits nothing in Net/Core, the transport, or another module.
    ///
    /// (Namespace is DayCycle, NOT Time — see ITimeBridge for why. The type stays TimeModule.)
    ///
    /// Wire protocol (range 0x0030–0x003F), RELIABLE — low-rate (≈ once per game-minute) and the
    /// day-rollover packet must not be dropped while the store is closed and the clock is paused:
    ///   TIME_STATE { day:int, minute:int }   host → all : "the authoritative clock is day D, minute M"
    ///
    /// The authority rule, applied to time, is even simpler than money:
    ///   • The HOST simulates the clock exactly as in single-player (its DayRoutine advances it).
    ///     Time is a *pollable* value, so the host needs NO Harmony hook to notice a change — Tick
    ///     just diffs the clock each frame and broadcasts when the whole-minute or day moves.
    ///   • A CLIENT is a pure consumer: it never advances time (its own DayRoutine is suppressed by
    ///     TimePatches) and only moves its clock when a host STATE arrives. So, unlike money, there
    ///     is no client→host intent at all.
    ///
    /// Game-free: it speaks only ints and ITimeBridge, so the whole flow runs in the loopback
    /// harness (TestTimeSync) — no game, no Steam.
    /// </summary>
    public sealed class TimeModule : NetworkModuleBase
    {
        public const ushort MsgTimeState = 0x0030;   // host → all : absolute (day, minute)

        private readonly ITimeBridge _time;

        // Last clock the host broadcast, so we only send on a real change (the bandwidth throttle).
        private int _lastDay = int.MinValue;
        private int _lastMinute = int.MinValue;

        public TimeModule(ITimeBridge time)
        {
            _time = time ?? throw new System.ArgumentNullException(nameof(time));
        }

        public override string Name => "Time";

        public override void Init(INetContext ctx)
        {
            base.Init(ctx);
            ctx.Router.Register(MsgTimeState, OnState);
        }

        // ------------------------------------------------------- host: detect + broadcast

        /// <summary>
        /// HOST side — poll the clock and broadcast only when the visible minute or the day actually
        /// changes. The diff makes this quiet (one tiny packet per game-minute) without any patch on
        /// the game's time code. A no-op on clients (their clock is the host's, never their own).
        /// </summary>
        public override void Tick(float dt)
        {
            if (!Ctx.IsHost) return;
            if (!_time.TryReadClock(out int day, out int minute)) return;   // no clock yet (menu/loading)
            if (day == _lastDay && minute == _lastMinute) return;           // nothing visibly changed
            _lastDay = day;
            _lastMinute = minute;
            Ctx.Broadcast(new NetWriter(MsgTimeState).Int(day).Int(minute)); // Reliable (default)
        }

        // ------------------------------------------------------- late join

        /// <summary>HOST ONLY: a newcomer needs the current day/time before anything else makes sense.</summary>
        public override void SendInitialState(Peer peer)
        {
            if (!Ctx.IsHost) return;
            if (!_time.TryReadClock(out int day, out int minute)) return;
            Ctx.SendTo(peer.Id, new NetWriter(MsgTimeState).Int(day).Int(minute));
        }

        // ------------------------------------------------------- receive side

        private void OnState(NetReader r, Peer sender)
        {
            int day = r.Int();
            int minute = r.Int();

            // Authority guard: the host's clock is the only truth — never let an inbound STATE
            // (a buggy or rogue client) move it. Only clients apply.
            if (Ctx.IsHost) return;

            _time.ApplyClock(day, minute);
        }

        // ------------------------------------------------------- cleanup

        /// <summary>Forget the last sent clock so a fresh session re-broadcasts from scratch.</summary>
        public override void OnSessionStop()
        {
            _lastDay = int.MinValue;
            _lastMinute = int.MinValue;
        }
    }
}
