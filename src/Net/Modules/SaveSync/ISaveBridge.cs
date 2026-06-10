namespace MegastoreCoop.Net.SaveSync
{
    /// <summary>
    /// The SaveSync module's one window onto the game's save system — the only seam that
    /// touches DataSerializer / the disk. The game wires the real bridge (Game/Save/SaveBridge.cs);
    /// tests wire a fake. This keeps the transfer/reassembly logic game-free and harness-testable,
    /// exactly like IAvatarBody and IEconomyBridge.
    /// </summary>
    public interface ISaveBridge
    {
        /// <summary>HOST: flush the current game to disk and return its raw save bytes (null if none).</summary>
        byte[] CaptureHostSave();

        /// <summary>
        /// CLIENT: write the host's save into a dedicated coop slot and load it, so we spawn into the
        /// host's world. Returns true if the load was triggered.
        /// </summary>
        bool LoadJoinedWorld(byte[] saveData);

        /// <summary>CLIENT: coop ended — delete the coop slot and leave the player's own saves untouched.</summary>
        void RestoreAfterCoop();
    }
}
