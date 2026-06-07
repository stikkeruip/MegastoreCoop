using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using MegastoreCoop.Net.Core;

namespace MegastoreCoop.Game.Patches
{
    /// <summary>
    /// STEP 4 — the save guard. While we are a coop CLIENT, the game must never write
    /// to disk: the host's world is authoritative, and a client auto-saving on quit
    /// (ApplicationStateObserver does exactly that) would overwrite the client's own
    /// solo save with half-synced coop state. SuperMP learned this the hard way.
    ///
    /// Where we block: ToolBox.Serialization.DataSerializer (com.intothedev.savesystem.dll)
    /// is the game's disk layer. Its generic Save&lt;T&gt; only writes an in-memory
    /// dictionary — we deliberately leave that working so in-session game logic behaves
    /// normally. Only the methods that touch the file system are gated:
    ///   SaveFile (x2) · SaveFileSafe · SaveLastPlayedTime · DeleteData (x2) · DeleteAll
    ///
    /// Host and offline play are untouched — the prefix lets everything through unless
    /// NetManager says we're a client. Targets are resolved by NAME via reflection
    /// (AccessTools.TypeByName), so we need no compile-time reference to the package.
    /// </summary>
    [HarmonyPatch]
    internal static class SaveGuardPatch
    {
        private static readonly string[] BlockedNames =
            { "SaveFile", "SaveFileSafe", "SaveLastPlayedTime", "DeleteData", "DeleteAll" };

        /// <summary>How many methods the guard armed — Plugin logs it at startup.</summary>
        internal static int Armed;

        private static readonly HashSet<string> _logged = new HashSet<string>();

        private static IEnumerable<MethodBase> TargetMethods()
        {
            // Deliberately NOT a yield-iterator: Harmony enumerates the result more than
            // once, and an iterator would re-run side effects each time (we shipped a
            // counter that reported 14 instead of 7 exactly this way). Build a list once.
            var targets = new List<MethodBase>();

            var serializer = AccessTools.TypeByName("ToolBox.Serialization.DataSerializer");
            if (serializer == null)
            {
                Plugin.Log.LogError("SaveGuard: ToolBox.Serialization.DataSerializer not found — " +
                                    "game update changed the save system? CLIENT SAVING IS NOT BLOCKED.");
                Armed = 0;
                return targets;
            }

            foreach (var method in serializer.GetMethods(
                         BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static))
            {
                if (System.Array.IndexOf(BlockedNames, method.Name) < 0) continue;
                if (method.IsGenericMethodDefinition) continue;   // none expected; safety
                targets.Add(method);
            }

            Armed = targets.Count;   // assignment, not increment → stable however often this runs
            return targets;
        }

        private static bool Prefix(MethodBase __originalMethod)
        {
            var net = NetManager.Active;
            if (net == null || !net.IsClient) return true;        // offline/host: save normally

            if (_logged.Add(__originalMethod.Name))
                Plugin.Log.LogInfo($"SaveGuard: blocked DataSerializer.{__originalMethod.Name} " +
                                   "(clients never write saves; the host owns the world).");
            return false;                                          // skip the original method
        }
    }
}
