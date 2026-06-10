using HarmonyLib;
using MegastoreCoop.Net.Core;
using MegastoreCoop.Net.Economy;

namespace MegastoreCoop.Game.Economy
{
    /// <summary>
    /// The GAME EDGE for shared money — the Harmony hooks on EconomyManager, isolated here like
    /// all game knowledge. This is the worked example from ARCHITECTURE.md §6, wired through the
    /// IEconomyBridge seam so the module itself stays game-free and harness-testable.
    ///
    /// Two methods carry all soft currency: AddSoftCurrency(amount) and RemoveSoftCurrency(amount)
    /// (verified: the only public mutators — there is no SoftCurrency setter). We hook both:
    ///   • PREFIX  — on a CLIENT, a money change is only an INTENT: forward it to the host and
    ///               skip the local mutation (return false). Offline/host run normally.
    ///   • POSTFIX — on the HOST, the balance really did just change: broadcast it to everyone.
    ///
    /// Bind() hands us the live module instance (once, in Plugin.Awake). Everything is null-guarded
    /// and gated on NetManager state, so before binding and whenever offline these patches are inert
    /// — single-player money behaves exactly as shipped.
    /// </summary>
    [HarmonyPatch]
    internal static class MoneyPatches
    {
        private static EconomyModule _module;

        /// <summary>
        /// Set true by EconomyBridge while it applies an authoritative or mirrored change, so the
        /// prefix below runs the original method instead of re-sending it as an intent.
        /// </summary>
        internal static bool ApplyingRemote;

        internal static void Bind(EconomyModule module) => _module = module;

        private static bool Online   => NetManager.Active != null && NetManager.Active.IsOnline;
        private static bool IsHost   => NetManager.Active != null && NetManager.Active.IsHost;
        private static bool IsClient => NetManager.Active != null && NetManager.Active.IsClient;

        // ---- AddSoftCurrency --------------------------------------------------------------------

        [HarmonyPrefix, HarmonyPatch(typeof(EconomyManager), nameof(EconomyManager.AddSoftCurrency))]
        private static bool AddSoftCurrencyPrefix(float amount) => Gate(+amount);

        [HarmonyPostfix, HarmonyPatch(typeof(EconomyManager), nameof(EconomyManager.AddSoftCurrency))]
        private static void AddSoftCurrencyPostfix() => HostBroadcast();

        // ---- RemoveSoftCurrency -----------------------------------------------------------------

        [HarmonyPrefix, HarmonyPatch(typeof(EconomyManager), nameof(EconomyManager.RemoveSoftCurrency))]
        private static bool RemoveSoftCurrencyPrefix(float amount) => Gate(-amount);

        [HarmonyPostfix, HarmonyPatch(typeof(EconomyManager), nameof(EconomyManager.RemoveSoftCurrency))]
        private static void RemoveSoftCurrencyPostfix() => HostBroadcast();

        // ---- shared logic -----------------------------------------------------------------------

        /// <summary>Returns true to RUN the original method, false to SKIP it.</summary>
        private static bool Gate(float signedDelta)
        {
            if (_module == null) return true;    // economy unbound (e.g. paused): stay completely inert
            if (!Online) return true;            // single-player: never interfere
            if (ApplyingRemote) return true;     // we're applying host truth: let the original run
            if (IsClient)
            {
                _module?.RequestDelta(signedDelta);   // forward as an intent...
                return false;                         // ...and don't move our number yet
            }
            return true;                         // host: run the real, authoritative logic
        }

        private static void HostBroadcast()
        {
            if (!Online || !IsHost) return;
            _module?.OnHostMoneyChanged();       // one funnel for every host-side money change
        }
    }
}
