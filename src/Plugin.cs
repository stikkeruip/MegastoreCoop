using BepInEx;
using BepInEx.Logging;
using HarmonyLib;
using MegastoreCoop.Game;
using MegastoreCoop.Game.Economy;
using MegastoreCoop.Game.Save;
using MegastoreCoop.Game.DayCycle;
using MegastoreCoop.Net.Core;
using MegastoreCoop.Net.Economy;
using MegastoreCoop.Net.Modules;
using MegastoreCoop.Net.Players;
using MegastoreCoop.Net.SaveSync;
using MegastoreCoop.Net.Session;
using MegastoreCoop.Net.DayCycle;
using MegastoreCoop.Net.Transport;
using UnityEngine;
using UnityEngine.InputSystem;

namespace MegastoreCoop
{
    /// <summary>
    /// BepInEx entry point — deliberately thin. It builds the network stack, registers
    /// the feature modules, and forwards hotkeys + the per-frame pump. All real logic
    /// lives behind the seams: ITransport / ISession / MessageRouter / INetworkModule.
    ///
    /// Adding a future synced feature (economy, boxes, customers...) touches exactly one
    /// line here: another _net.Modules.Add(...). That's the whole point of the refactor.
    /// </summary>
    [BepInPlugin(Guid, Name, Version)]
    public class Plugin : BaseUnityPlugin
    {
        public const string Guid = "com.uipko.megastorecoop";
        public const string Name = "Megastore Coop";
        public const string Version = Protocol.ModVersion;   // single source of truth: Net/Core/NetWriter.cs

        internal static ManualLogSource Log;

        private Harmony _harmony;
        private NetManager _net;

        private void Awake()
        {
            Log = Logger;
            Log.LogInfo($"{Name} v{Version} loaded.");

            // Harmony patches live in Game/Patches (currently: the Step 4 save guard).
            _harmony = new Harmony(Guid);
            _harmony.PatchAll();
            Log.LogInfo($"SaveGuard armed on {Game.Patches.SaveGuardPatch.Armed} save-system methods.");

            // --- build the network stack (the only place concrete types are wired) ---
            var transport = new SteamP2PTransport(Logger);
            var lobby = new SteamLobby(Logger);

            // Who may open P2P sessions with us: anyone, but only while we are in a lobby.
            // (Step 2's version gate rejects strangers meaningfully; tightening this to
            // lobby.IsMember would risk racing Steam's membership update on first contact.)
            transport.AcceptPolicy = _ => lobby.State == SessionState.Connected;

            _net = new NetManager(transport, lobby, Logger);
            _net.Modules.Add(new HandshakeModule());
            _net.Modules.Add(new AvatarModule(SampleLocalPlayer, RemoteAvatarBody.Create));

            // Join-my-world: on join, the host snapshots its save and streams it; the client loads
            // it and spawns into the host's store. Added before economy so the world arrives first.
            _net.Modules.Add(new SaveSyncModule(new SaveBridge()));

            // Shared money — host-authoritative. The mirror raises the game's money event so the
            // client HUD repaints (EconomyBridge), fixing the earlier "value synced but invisible" gap.
            var economy = new EconomyModule(new EconomyBridge());
            _net.Modules.Add(economy);
            MoneyPatches.Bind(economy);

            // Shared clock — host streams the day + time-of-day; clients mirror it and (via TimePatches,
            // a PatchAll-discovered Harmony patch — no Bind needed) suppress their own DayRoutine so the
            // two clocks never fight. Second value-sync; SyncedValue<T> gets extracted from money + this.
            _net.Modules.Add(new TimeModule(new TimeBridge()));

            _net.Initialize();

            // Attach to the game's ALREADY-RUNNING Steam session (never SteamAPI.Init ourselves).
            if (transport.IsAvailable)
            {
                transport.Init();
                lobby.Init();
                Log.LogInfo("SteamNetwork ready (reusing the game's Steam session).");
            }
            else
            {
                Log.LogWarning("Steam not detected — launch the game through Steam. Networking disabled.");
            }

            // Game-edge: starts watching for the local player (logs scenes + found/gone).
            GameRefs.Init(Logger);

            Log.LogInfo("Controls: F7 = host a coop lobby (then pick your friend in the Steam invite dialog). F8 = leave.");
        }

        private void Update()
        {
            // Hotkeys via the new Input System (the game ships Unity.InputSystem).
            var kb = Keyboard.current;
            if (kb != null)
            {
                if (kb.f7Key.wasPressedThisFrame) _net.StartHost();
                if (kb.f8Key.wasPressedThisFrame) _net.Leave();
                if (kb.f9Key.wasPressedThisFrame) DebugFakeFriend.Toggle(Log);   // solo avatar test
            }

            // Watch for the local player appearing/disappearing (store entry/exit).
            GameRefs.Tick();

            // Drain incoming packets + tick modules, once per frame, on the main thread.
            _net.Pump(Time.deltaTime);
        }

        /// <summary>The avatar module's window onto the game — wired here, at the edge.</summary>
        private static bool SampleLocalPlayer(out Vector3 position, out float yaw)
        {
            if (GameRefs.TryGetLocalPlayer(out var t))
            {
                position = t.position;
                yaw = t.eulerAngles.y;
                return true;
            }
            position = Vector3.zero;
            yaw = 0f;
            return false;
        }

        private void OnDestroy()
        {
            _net?.Shutdown();
            _harmony?.UnpatchSelf();
        }
    }
}
