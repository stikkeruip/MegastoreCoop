using System;
using System.IO;
using System.Reflection;
using HarmonyLib;
using MegastoreCoop.Net.SaveSync;

namespace MegastoreCoop.Game.Save
{
    /// <summary>
    /// The real save seam — the only SaveSync code that touches the game's DataSerializer / disk.
    /// DataSerializer lives in com.intothedev.savesystem.dll (not referenced by the csproj), so every
    /// call is by name via AccessTools, exactly like SaveGuardPatch.
    ///
    /// Verified against the assemblies:
    ///   • SaveFile() is SYNCHRONOUS (writes a temp file then atomically moves it into place), so
    ///     reading the file immediately after is safe.
    ///   • ChangeProfile(i) sets the active slot AND loads its file into memory.
    ///   • LoadScreen.OnLoadButtonClicked() runs the normal menu->store load for the current slot.
    ///
    /// SAFETY: the client never writes to one of the player's own slots (1-4). It uses a dedicated
    /// coop profile index (99) far outside that range, so her saves are physically untouched; on
    /// leave we delete the coop file and return her to the main menu.
    /// </summary>
    public sealed class SaveBridge : ISaveBridge
    {
        private const int CoopProfile = 99;   // dedicated coop slot — outside the game's 1-4 range

        private static readonly Type DS = AccessTools.TypeByName("ToolBox.Serialization.DataSerializer");
        private static readonly MethodInfo MSaveFile   = DS != null ? AccessTools.Method(DS, "SaveFile", Type.EmptyTypes) : null;
        private static readonly MethodInfo MChangeProf = DS != null ? AccessTools.Method(DS, "ChangeProfile", new[] { typeof(int) }) : null;
        private static readonly MethodInfo MGenPath    = DS != null ? AccessTools.Method(DS, "GeneratePath", new[] { typeof(int) }) : null;
        private static readonly FieldInfo  FProfile    = DS != null ? AccessTools.Field(DS, "_currentProfileIndex") : null;

        private bool _wroteCoopFile;

        // ---------------------------------------------------------------- host: snapshot
        public byte[] CaptureHostSave()
        {
            if (DS == null || MGenPath == null || FProfile == null)
            { Plugin.Log.LogError("SaveSync: DataSerializer not found — save system changed?"); return null; }
            try
            {
                if (MSaveFile != null) MSaveFile.Invoke(null, null);   // synchronous flush to disk
                else Plugin.Log.LogWarning("SaveSync: SaveFile() not found — sending the last existing save.");

                int idx = (int)FProfile.GetValue(null);
                string path = (string)MGenPath.Invoke(null, new object[] { idx });
                if (string.IsNullOrEmpty(path) || !File.Exists(path))
                { Plugin.Log.LogError($"SaveSync: host save file not found ({path})."); return null; }

                byte[] bytes = File.ReadAllBytes(path);
                Plugin.Log.LogInfo($"SaveSync: captured host save (slot {idx}, {bytes.Length} bytes).");
                return bytes;
            }
            catch (Exception e) { Plugin.Log.LogError($"SaveSync: capture failed: {e}"); return null; }
        }

        // ---------------------------------------------------------------- client: load host's world
        public bool LoadJoinedWorld(byte[] data)
        {
            if (DS == null || MChangeProf == null || MGenPath == null || FProfile == null)
            { Plugin.Log.LogError("SaveSync: save-system reflection unavailable — cannot load host world."); return false; }
            try
            {
                string path = (string)MGenPath.Invoke(null, new object[] { CoopProfile });
                if (string.IsNullOrEmpty(path)) return false;

                File.WriteAllBytes(path, data);   // direct write — bypasses SaveGuard (not a DataSerializer call)
                _wroteCoopFile = true;
                Plugin.Log.LogInfo($"SaveSync: wrote host world to coop slot {CoopProfile} ({data.Length} bytes).");

                // Force a (re)load even if we somehow were already on this profile.
                FProfile.SetValue(null, int.MinValue);
                MChangeProf.Invoke(null, new object[] { CoopProfile });   // set profile + load file into memory

                var ls = UnityEngine.Object.FindFirstObjectByType<LoadScreen>();
                if (ls != null)
                {
                    ls.OnLoadButtonClicked();   // normal menu->store load for the current (coop) slot
                    Plugin.Log.LogInfo("SaveSync: entering the host's world.");
                }
                else
                {
                    Plugin.Log.LogWarning("SaveSync: host world staged, but you're not on the main menu. " +
                                          "Return to the main menu and the host's world will load.");
                }
                return true;
            }
            catch (Exception e) { Plugin.Log.LogError($"SaveSync: load failed: {e}"); return false; }
        }

        public void RestoreAfterCoop()
        {
            try
            {
                if (_wroteCoopFile && MGenPath != null)
                {
                    string path = (string)MGenPath.Invoke(null, new object[] { CoopProfile });
                    foreach (string f in new[] { path, path + "_temp", path + "_backup" })
                        try { if (!string.IsNullOrEmpty(f) && File.Exists(f)) File.Delete(f); } catch { /* best effort */ }
                    _wroteCoopFile = false;
                }

                // Return her to the main menu so she's not left in the host's world (and a stray
                // offline save can never land on her own slots). Her real saves were never written.
                try { UnityEngine.SceneManagement.SceneManager.LoadScene("LoadingSceneCrazy"); }
                catch (Exception e) { Plugin.Log.LogWarning($"SaveSync: couldn't auto-return to menu: {e}"); }

                Plugin.Log.LogInfo("SaveSync: coop ended — coop slot deleted; your own saves are intact.");
            }
            catch (Exception e) { Plugin.Log.LogWarning($"SaveSync: cleanup issue (harmless): {e}"); }
        }
    }
}
