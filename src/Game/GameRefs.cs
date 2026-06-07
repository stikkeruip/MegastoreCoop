using System;
using BepInEx.Logging;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace MegastoreCoop.Game
{
    /// <summary>
    /// The GAME EDGE: typed accessors into Megastore's own code. This folder is the only
    /// place allowed to name game types — if a game update renames something, the fix
    /// happens here and the netcode never notices.
    ///
    /// GROUND TRUTH (verified live, in-game): the local player is the 'FPSCharacterPlayer'
    /// root GameObject (Rigidbody + CapsuleCollider) driven by the public PlayerMove
    /// component. Hierarchy: FPSCharacterPlayer → CharParent → CameraParent → Camera
    /// (PlayerLook lives on the camera). Body yaw = root eulerAngles.y. The store scene
    /// is 'GameScenePC'. The player has no visible body mesh.
    ///
    /// (Historical note: the types 'PlayerMovement' and 'GameManager.character' look like
    /// the player in the decompiler but are dead ends — unused kit / never assigned.
    /// Details in ARCHITECTURE.md §0 errata.)
    /// </summary>
    public static class GameRefs
    {
        private static ManualLogSource _log;
        private static PlayerMove _player;           // cached; Unity-null when destroyed
        private static bool _ready;
        private static float _nextSearch;            // throttle for the scene scan
        private static bool _dumpedRig;

        /// <summary>Is the local player currently present (i.e. we're in the store)?</summary>
        public static bool IsPlayerReady => _ready;

        /// <summary>
        /// Fired once each time the local player APPEARS (entering the store). Re-arms when
        /// the player goes away (back to the menu), so it fires again on the next entry.
        /// The avatar module uses this as its "start replicating" signal.
        /// </summary>
        public static event Action<Transform> LocalPlayerReady;

        /// <summary>Fired once when the player disappears (left the store / back to menu).</summary>
        public static event Action LocalPlayerGone;

        public static void Init(ManualLogSource log)
        {
            _log = log;
            SceneManager.sceneLoaded += (scene, mode) =>
                _log.LogInfo($"Scene loaded: '{scene.name}' ({mode}).");
        }

        /// <summary>
        /// Null-guarded access to the local player's body transform (the object the
        /// Rigidbody moves). Safe to call any time; false at menu / during loads.
        /// </summary>
        public static bool TryGetLocalPlayer(out Transform player)
        {
            player = null;
            if (_player == null) return false;       // Unity-aware null (destroyed too)
            player = _player.transform;
            return true;
        }

        /// <summary>Call once per frame (Plugin.Update).</summary>
        public static void Tick()
        {
            if (!_ready)
            {
                // Scene scans aren't free, so only look twice per second until we find him.
                if (Time.unscaledTime < _nextSearch) return;
                _nextSearch = Time.unscaledTime + 0.5f;

                _player = UnityEngine.Object.FindFirstObjectByType<PlayerMove>();
                if (_player == null)
                {
                    TryDumpCameraRig();   // insurance: auto-rediscovery if an update renames things
                    return;
                }

                _ready = true;
                var t = _player.transform;
                _log.LogInfo($"Local player found: '{t.gameObject.name}' at {t.position} " +
                             $"in scene '{SceneManager.GetActiveScene().name}'.");
                LocalPlayerReady?.Invoke(t);
            }
            else
            {
                if (_player == null)                 // destroyed → back at menu
                {
                    _ready = false;
                    _nextSearch = 0f;
                    _log.LogInfo("Local player gone (left the store / back at the menu).");
                    LocalPlayerGone?.Invoke();
                }
            }
        }

        /// <summary>
        /// INSURANCE, not normally executed: if a future game update renames PlayerMove and
        /// detection starts failing in the store, this fires once and logs the camera's
        /// hierarchy with every component name — handing us the new truth without a
        /// decompiler session. (The FPS camera is always attached under the player rig.)
        /// </summary>
        private static void TryDumpCameraRig()
        {
            if (_dumpedRig) return;
            if (SceneManager.GetActiveScene().name != "GameScenePC") return;

            var cam = Camera.main;
            if (cam == null && Camera.allCamerasCount > 0) cam = Camera.allCameras[0];
            if (cam == null) return;

            _dumpedRig = true;
            _log.LogWarning("PlayerMove not found in the store — game update? Dumping camera rig:");

            var t = cam.transform;
            while (t != null)
            {
                var sb = new System.Text.StringBuilder();
                foreach (var c in t.GetComponents<Component>())
                    if (c != null) { sb.Append(c.GetType().Name); sb.Append(' '); }
                _log.LogInfo($"  · '{t.name}'  →  {sb}");
                t = t.parent;
            }
        }
    }
}
