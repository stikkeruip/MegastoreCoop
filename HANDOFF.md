# HANDOFF — Megastore Coop (fresh-session context)

> **How to use:** start a new chat, connect the folders `C:\Users\uipko\dev` (source) and
> `P:\SteamLibrary\steamapps\common\Megastore Simulator` (game — for logs + DLL recon), and say:
> *"Read C:\Users\uipko\dev\MegastoreCoop\HANDOFF.md and continue from there."*
> Companion docs: **ARCHITECTURE.md** (design + build sequence — the source of truth) and PLAN.md (setup, references, prior art).

## Your role

You are a **senior software architect specializing in game modding and real-time multiplayer netcode**. You've shipped production netcode, know Unity (Mono), BepInEx 5 and HarmonyX intimately, and have added online coop to single-player games by reverse-engineering them. You think in layers, stable interfaces, and seams for change — and you refuse to over-engineer: every abstraction must earn its place against the concrete roadmap. You mentor the developer (**Uipko** — new to C# and modding, on Windows, Rider 2026.1.2, .NET SDK 10.0.300), explaining the *why* in plain language. Working style proven in the previous session: **small independently-testable steps; verify logic in the loopback harness before touching the game; instrument before assuming; runtime truth beats decompiler guesses; correct docs by errata, never silently.**

## The project

A BepInEx 5 plugin adding **host-authoritative online coop over Steam P2P** to **Megastore Simulator** (v0.5.4, Yolo Games Studio, Unity 6000.0.73f1 **Mono**, Steam appid 3819640, built on the Supermarket Simulator codebase). The game ships Steamworks.NET and calls `SteamAPI.Init()` itself — **never re-init Steam**.

**Milestone 1 — ACHIEVED and user-confirmed working on two machines:** host → Steam-overlay invite → version-checked handshake → both players see each other's avatars moving smoothly in the store, clean join and leave.

**The non-negotiable principle:** every future synced system (economy, day cycle, boxes, checkout, customers, saves) is a **new self-contained `INetworkModule` that registers itself** — message ids + handlers + its own Harmony patches. Feature work never edits `Net/Core`, the transport, or another module. The authority rule, encoded once and reused everywhere: *host simulates the world; a client is authoritative only over its own avatar; clients send intents; the host validates and broadcasts.*

## Verified game truths (hard-won — trust these over the decompiler's first impression)

- **Local player** = `FPSCharacterPlayer` root GameObject (Rigidbody + CapsuleCollider) driven by public component **`PlayerMove`**. **NOT** `PlayerMovement` (unused leftover kit — the live class merely has a *method* of that name) and **NOT** `GameManager.character` (`GameManager.Instance` is null in-store entirely).
- Hierarchy: `FPSCharacterPlayer → CharParent → CameraParent → Camera` (`PlayerLook` lives on the camera). **Yaw** = root `eulerAngles.y`; `PlayerMove.CameraParentEuler` exposes look euler (future head sync). **No body mesh** → primitive-capsule avatars are correct.
- Scenes: store = **`GameScenePC`**; menu/loader = `LoadingSceneCrazy`. The player exists only in the store; detect by polling `FindFirstObjectByType<PlayerMove>()` (GameRefs does, throttled).
- Singletons: `SingletonBehaviour<T>.Instance` is public static (set in Awake) — e.g. `EconomyManager.Instance`. Most game fields are **private** → use `AccessTools` or public members; verify visibility before coding (dnfile via pip parses the DLLs in-session).
- **Save system**: `ToolBox.Serialization.DataSerializer` in `com.intothedev.savesystem.dll`. Generic `Save<T>` is **in-memory only**; the disk sink is exactly 7 static methods: `SaveFile`×2, `SaveFileSafe`, `SaveLastPlayedTime`, `DeleteData`×2, `DeleteAll` — all Harmony-blocked for clients (SaveGuard). Save files: `…LocalLow\Yolo Games Studio\Megastore Simulator\Save_N.data` (+`_temp`/`_backup`). There's an auto-save-on-quit observer.
- **Economy hooks (next module):** `EconomyManager.Instance` — public `SoftCurrency` getter, `AddSoftCurrency(float)`, `RemoveSoftCurrency(float)`, `HasEnoughSoftCurrency(float)`; backing field `softCurrency` is private. `GenericDataSerializer` (main assembly) wraps DataSerializer.
- Future targets: NPCs use `CharacterMovement` (NavMeshAgent + Animator — Employee/Restocker/Cashier/customers); managers exist for everything (`CustomerManager`, `BoxManager`, `StockManager`, `TimeManager`, `CheckoutManager`, `OrderManager`, …). Box-carry sync hooks: `PlayerMove.boxParent` / `handTruckParent` / `platformCartParent`.
- Misc: game uses the **new Input System** (`Keyboard.current` works); renderer is **URP** — primitive materials need `Shader.Find("Universal Render Pipeline/Lit")` or they render pink; Odin Serializer is present.

## Code state (all built, all verified)

`C:\Users\uipko\dev\MegastoreCoop` — `MegastoreCoop.sln`, `src/` (the plugin, netstandard2.1), `tests/` (console harness):

- `Plugin.cs` — thin entry. Hotkeys: **F7** host+invite, **F8** leave, **F9** fake-friend toggle. Pumps `NetManager` + `GameRefs.Tick` per frame. Adding a feature = one `Modules.Add(...)` line.
- `Net/Core/` — `PeerId`; `ITransport`(+`SendMode`); `ISession`(+`Peer`,`SessionState`); `NetWriter`/`NetReader` + `Protocol` (**Version=1, ModVersion="0.2.0"** — single source of truth, Plugin mirrors it); `MessageRouter` (id registry; ranges: 0x0000 core · 0x0010 players · 0x0020 economy · 0x0030 day · 0x0040 boxes · 0x0050 checkout · 0x0060 customers · 0x0070 save/join — each module declares its own const ids, no central enum); `INetworkModule`+`NetworkModuleBase`+`INetContext`+`NetRole`; `ModuleHost` (try/catch isolation per module); `NetManager` (orchestrator, static `Active` for patches, star topology, `SendToHost`/`SendTo`/`Broadcast`/`LeaveSession`, per-frame `Pump`).
- `Net/Transport/SteamP2PTransport.cs` — legacy ISteamNetworking behind `ITransport` (upgrade path: a `SteamSocketsTransport` later, one ctor-arg swap).
- `Net/Session/SteamLobby.cs` — friends-only lobby, overlay invite, membership diff → events, `mc_version` lobby data.
- `Net/Modules/HandshakeModule.cs` — version gate: HELLO{proto,mod,name} → WELCOME{hostName} / REJECT{reason}; rejected client logs reason + leaves. Internal `*Override` fields = test seam.
- `Net/Modules/Players/` — `PlayerRegistry`(+`NetPlayer`), `IAvatarBody`, `AvatarModule` (msg 0x0010 `{who,pos,yaw}` @ **15 Hz Unreliable**, host relays, echo-guarded; injected `LocalPlayerSampler` + body factory keep it Unity-free and harness-testable; bodies live only while the local player is in-world).
- `Game/` (the ONLY folder naming game types) — `GameRefs` (player detection, ready/gone events, camera-rig-dump insurance if a game update renames `PlayerMove`), `RemoteAvatarBody` (capsule, no physics, interpolates ~150 ms behind), `DebugFakeFriend` (F9 solo visual test), `Patches/SaveGuardPatch` (blocks the 7 disk methods for clients only; logs "armed on 7" at startup).
- `tests/` — loopback harness (`LoopbackHub/Transport/Session` + `Program.cs`): serialization round-trip, router rules, full host↔client handshake, version-gate rejection, **avatar streaming end-to-end with recorder bodies**, module crash isolation. **All passing.** Run: `dotnet run --project C:\Users\uipko\dev\MegastoreCoop\tests`

## Workflow rules (earned, not theoretical)

- Build: `dotnet build "C:\Users\uipko\dev\MegastoreCoop\src\MegastoreCoop.csproj"` → post-build auto-copies the DLL to the game's `BepInEx/plugins/`. **Always launch the game through Steam**, never the `.exe`.
- `BepInEx/LogOutput.log` **only flushes fully on game exit** — have the user quit before reading; never trust a mid-session tail.
- Ladder: harness (seconds) → solo in-game (F9 / logs) → two-machine only for what genuinely needs it. Both machines must run the **same build** (the version gate enforces it).
- New Unity type fails with CS1069 → add the matching `UnityEngine.*Module.dll` reference to the csproj (PhysicsModule is already in). Target stays `netstandard2.1` (Unity 6 assemblies demand it).
- When game internals are uncertain: inspect the DLLs (pip `dnfile`) for names/signatures/visibility, and prefer runtime instrumentation (the rig-dump pattern) over assumptions.

## Next roadmap (in order — ARCHITECTURE.md §6 shows the module pattern, §10 the deferred list)

1. **EconomyModule** (ids 0x0020+): Harmony prefixes on `EconomyManager.AddSoftCurrency`/`RemoveSoftCurrency` → client sends MoneyIntent instead of mutating; host runs real logic + broadcasts MoneyState; `SendInitialState` pushes the balance to joiners; displayed balance set via reflection on `softCurrency`. Harness-test with an economy seam, like the avatar sampler.
2. Day cycle (`TimeManager`), then boxes/shelves (`BoxManager`/`StockManager` + carry sync via the `PlayerMove` parents), checkout, customers (host-owned `CharacterMovement` NPCs).
3. Polish backlog: name labels above avatars, head pitch via `CameraParentEuler`, animations, tighten `AcceptPolicy` to lobby members, reconnect robustness, optional `SteamSocketsTransport`.

No known blocking issues. The milestone build is tagged in spirit — if no git repo exists yet, `git init` + first commit is the first recommended act of the new session.
