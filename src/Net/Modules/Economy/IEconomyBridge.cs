namespace MegastoreCoop.Net.Economy
{
    /// <summary>
    /// The Economy module's one window onto the game's money — the only seam that touches
    /// EconomyManager. The game wires the real bridge (Game/Economy/EconomyBridge.cs); the
    /// tests wire a fake. Hiding the module behind this interface is what lets the entire
    /// money flow be proven in the loopback harness with no game and no Steam — exactly the
    /// trick the avatar module uses with LocalPlayerSampler/IAvatarBody.
    /// </summary>
    public interface IEconomyBridge
    {
        /// <summary>The current authoritative soft-currency balance (the "Balance" in the HUD).</summary>
        float ReadBalance();

        /// <summary>
        /// Change the balance by <paramref name="delta"/> (positive adds, negative removes)
        /// by running the game's REAL AddSoftCurrency/RemoveSoftCurrency.
        ///
        /// Reusing the real methods is deliberate: they fire EconomyEvents, which is what the
        /// on-screen number — and its green/red +/- highlight — listens to, so the HUD updates
        /// for free. The bridge sets a re-entrancy guard around the call so our own Harmony
        /// prefix recognises this as an authoritative apply (or a client mirror) and lets it
        /// run, instead of mistaking it for a fresh local action and bouncing it onto the wire.
        /// </summary>
        void ApplyDelta(float delta);
    }
}
