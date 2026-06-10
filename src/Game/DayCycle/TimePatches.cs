using System.Collections;
using HarmonyLib;
using MegastoreCoop.Net.Core;

namespace MegastoreCoop.Game.DayCycle
{
    /// <summary>
    /// The GAME EDGE for the shared clock — one Harmony patch, isolated here like all game knowledge.
    ///
    /// (Namespace is DayCycle, NOT Time: a "Time" namespace under MegastoreCoop.Game would shadow
    /// UnityEngine.Time and break every Game-edge file. The type stays TimePatches.)
    ///
    /// TimeManager.DayRoutine() is the coroutine (started once in TimeManager.Start) that advances the
    /// clock — it increments quarters every 0.1 game-minute while the store is open, fires OnMinPassed,
    /// runs the per-threshold day logic (sundown, shift changes, end-of-day UI) and stops at 22:00.
    /// (Verified by reading the IL of &lt;DayRoutine&gt;d__86.MoveNext.)
    ///
    /// On a CLIENT the clock is host-authoritative: TimeModule mirrors the host's broadcasts. So the
    /// client must NOT run its own DayRoutine, or the two clocks would advance independently and fight
    /// (double day-rollovers, drifting time, a spurious end-of-day screen). We replace the coroutine
    /// with an empty one on clients — the host and single-player run the real loop untouched.
    ///
    /// This needs no Bind(): clients are pure consumers (no intents), so the patch only has to know
    /// "am I a client", which it reads from NetManager.Active. Inert before any session and on the host.
    /// </summary>
    [HarmonyPatch]
    internal static class TimePatches
    {
        private static bool IsClient => NetManager.Active != null && NetManager.Active.IsClient;

        // DayRoutine is private and returns IEnumerator (it's a coroutine). AccessTools resolves it by
        // name; the prefix swaps in an empty iterator and skips the original when we're a client.
        [HarmonyPrefix, HarmonyPatch(typeof(TimeManager), "DayRoutine")]
        private static bool DayRoutinePrefix(ref IEnumerator __result)
        {
            if (!IsClient) return true;     // host / single-player: run the real clock loop
            __result = Empty();             // client: a coroutine that does nothing...
            return false;                   // ...and skip the original, so our clock only moves on host STATE
        }

        private static IEnumerator Empty() { yield break; }
    }
}
