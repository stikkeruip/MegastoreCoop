using System;
using MegastoreCoop.Net.Core;

namespace MegastoreCoop.Net.DayCycle
{
    /// <summary>
    /// Shared clock — the second value-sync (after money), now thin wiring over
    /// SyncedValue&lt;ClockState&gt;, the helper extracted from the two hand-written versions
    /// (the roadmap's rule-of-three step). The wire is UNCHANGED: same msg id, same
    /// payload (int day, int minute), so old and new builds stay compatible.
    ///
    /// (Namespace is DayCycle, NOT Time — see ITimeBridge for why. The type stays TimeModule.)
    ///
    /// Wire protocol (range 0x0030–0x003F), RELIABLE — low-rate (≈ once per game-minute) and the
    /// day-rollover packet must not be dropped while the store is closed and the clock is paused:
    ///   TIME_STATE { day:int, minute:int }   host → all : "the authoritative clock is day D, minute M"
    ///
    /// The authority rule, applied to time, is even simpler than money:
    ///   • The HOST simulates the clock exactly as in single-player (its DayRoutine advances it).
    ///     Time is a *pollable* value, so the host needs NO Harmony hook — the helper's PollTick
    ///     diffs the clock each frame and broadcasts when the whole-minute or day moves.
    ///   • A CLIENT is a pure consumer: it never advances time (its own DayRoutine is suppressed by
    ///     TimePatches) and only moves its clock when a host STATE arrives. So, unlike money, there
    ///     is no client→host intent at all — which is why nothing here exists beside the helper.
    ///
    /// Game-free: it speaks only ints and ITimeBridge, so the whole flow runs in the loopback
    /// harness (TestTimeSync) — no game, no Steam.
    /// </summary>
    public sealed class TimeModule : NetworkModuleBase
    {
        public const ushort MsgTimeState = 0x0030;   // host → all : absolute (day, minute)

        /// <summary>The clock's canonical state: one (day, minute) pair fully defines the time.</summary>
        private readonly struct ClockState : IEquatable<ClockState>
        {
            public readonly int Day;
            public readonly int Minute;
            public ClockState(int day, int minute) { Day = day; Minute = minute; }
            public bool Equals(ClockState other) => Day == other.Day && Minute == other.Minute;
            public override bool Equals(object obj) => obj is ClockState c && Equals(c);
            public override int GetHashCode() => (Day * 1441) ^ Minute;
        }

        private readonly ITimeBridge _time;
        private readonly SyncedValue<ClockState> _clock;

        public TimeModule(ITimeBridge time)
        {
            _time = time ?? throw new ArgumentNullException(nameof(time));
            _clock = new SyncedValue<ClockState>(
                MsgTimeState,
                (out ClockState v) =>
                {
                    bool ok = _time.TryReadClock(out int day, out int minute);
                    v = new ClockState(day, minute);
                    return ok;                                   // false in menu/loading → helper waits
                },
                v => _time.ApplyClock(v.Day, v.Minute),          // client mirror → repaints HUD/sun
                (w, v) => w.Int(v.Day).Int(v.Minute),            // exact bytes of the hand-written version
                r => new ClockState(r.Int(), r.Int()));          // args evaluate left→right: day, minute
        }

        public override string Name => "Time";

        public override void Init(INetContext ctx)
        {
            base.Init(ctx);
            _clock.Register(ctx);
        }

        /// <summary>HOST: poll + diff + broadcast, all inside the helper. No-op on clients.</summary>
        public override void Tick(float dt) => _clock.PollTick(Ctx);

        /// <summary>HOST ONLY: a newcomer needs the current day/time before anything else makes sense.</summary>
        public override void SendInitialState(Peer peer) => _clock.SendInitialState(Ctx, peer.Id);

        /// <summary>Forget the last sent clock so a fresh session re-broadcasts from scratch.</summary>
        public override void OnSessionStop() => _clock.Reset();
    }
}
