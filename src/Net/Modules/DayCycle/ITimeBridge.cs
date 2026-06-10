namespace MegastoreCoop.Net.DayCycle
{
    /// <summary>
    /// The day/time module's one window onto the game's clock — the only seam that touches
    /// TimeManager. The game wires the real bridge (Game/DayCycle/TimeBridge.cs); the tests wire
    /// a fake. Hiding the module behind this interface is what lets the whole day/time flow be
    /// proven in the loopback harness with no game and no Steam — exactly the trick the avatar
    /// and economy modules use (LocalPlayerSampler / IEconomyBridge).
    ///
    /// (Namespace is DayCycle, NOT Time: a "Time" namespace under MegastoreCoop.Game would shadow
    /// UnityEngine.Time for every Game-edge file and break the build. The types keep their Time*
    /// names because they wrap the game's TimeManager.)
    ///
    /// The clock's canonical state is just two integers:
    ///   • day    — the day number (TimeManager.CurrentDay / the private dayCount).
    ///   • minute — whole minutes into the business day, 0 == 06:00 (TimeManager.CurrentMin,
    ///              which the game derives as quarters / 10). One value fully defines the time.
    /// We sync at whole-minute granularity because that is the game's own per-minute heartbeat
    /// (OnMinPassed) and the cadence at which the HUD clock changes.
    /// </summary>
    public interface ITimeBridge
    {
        /// <summary>
        /// Read the current clock. Returns false when there is no clock yet (main menu / loading),
        /// so the host simply doesn't broadcast until a store scene exists.
        /// </summary>
        bool TryReadClock(out int day, out int minute);

        /// <summary>
        /// CLIENT side — set the clock to the host's authoritative value and repaint the visuals
        /// (HUD hour, day label, sun/lights), reusing the game's own repaint path so the on-screen
        /// result matches single-player exactly. Absolute, so a missed update self-corrects on the
        /// next one. A no-op when there is no clock (menu/loading).
        /// </summary>
        void ApplyClock(int day, int minute);
    }
}
