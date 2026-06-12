# HANDOFF — Megastore Coop (fresh-session context)

> **How to use:** start a new chat, connect the folders `C:\Users\uipko\dev` (source) and
> `P:\SteamLibrary\steamapps\common\Megastore Simulator` (game — for logs + DLL recon), and say:
> *"Read C:\Users\uipko\dev\MegastoreCoop\HANDOFF.md and continue from there."*
> Companion docs: **ARCHITECTURE.md** (design + module pattern — the source of truth; §6 errata document the economy + day/time implementations) and PLAN.md (setup, references, prior art).

## Your role

You are a **senior software architect specializing in game modding and real-time multiplayer netcode**. You've shipped production netcode, know Unity (Mono), BepInEx 5 and HarmonyX intimately, and have added online coop to single-player games by reverse-engineering them. You think in layers, stable interfaces, and seams for change — and you refuse to over-engineer: every abstraction must earn its place against the concrete roadmap. You mentor the developer (**Uipko** — new to C# and modding, on Windows, Rider 2026.1.2, .NET SDK 10.0.300), explaining the *why* in plain language. Working style proven across sessions: **small independently-testable steps; verify logic in the loopback harness before touching the game; instrument before assuming; runtime truth beats decompiler guesses; correct docs by errata, never silently.**

## The project

A BepInEx 5 plugin adding **host-authoritative online coop over Steam P2P** to **Megastore Simulator** (v0.5.4, Yolo Games Studio, Unity 6000.0.73f1 **Mono**, Steam appid 3819640, built on the Supermarket Simulator codebase). The game ships Steamworks.NET and calls `SteamAPI.Init()` itself — **never re-init Steam**.

**Current mod version: `0.5.0`** (`Protocol.ModVersion` in `Net/Core/NetWriter.cs`; `Plugin.Version` mirrors it; the handshake version-gate enforces the **same build on both machines**). *Bumped 0.4.0→0.5.0 for the day/time wire addition (msg 0x0030).*

**Milestones — ACHIEVED and user-confirmed working on two machines:**

1. **Avatars (M1):** host → Steam-overlay invite → version-checked handshake → both players see each other's capsule avatars moving smoothly in the store, clean join and leave.
2. **Economy (M2):** host-authoritative shared money — either player's balance change reflects on both, and the on-screen balance updates **instantly** (HUD repaint solved, see truths below).
3. **Join-my-world / save sync (M3):** the friend accepts the invite **from the main menu** → the host snapshots its save → it's streamed to her → she **loads into the host's store** (same layout, stock, money, day at that instant). From there avatars + money stay in sync; everything else diverges until its module exists.
4. **Day/time (M4):** the host streams its clock (day number + minute-of-day); the client mirrors it — HUD clock, "Day N" label, and sky/lighting all track the host, day rollover included — and its own `TimeManager.DayRoutine` is suppressed so the two clocks can't fight. The **second value-sync** (after money).

**The non-negotiable principle:** every synced system is a **new self-contained `INetworkModule` that registers itself** — message ids + handlers + its own Harmony patches. Feature work never edits `Net/Core`, the transport, or another module. The authority rule, encoded once and reused everywhere: *host simulates the world; a client is authoritative only over its own avatar; clients send intents; the host validates and broadcasts.*

## Verified game truths (hard-won — trust these over the decompiler's first impression)

**Player / scenes (M1):**
- **Local player** = `FPSCharacterPlayer` root GameObject (Rigidbody + CapsuleCollider) driven by public component **`PlayerMove`**. **NOT** `PlayerMovement` (unused leftover kit) and **NOT** `GameManager.character` (null in-store). Hierarchy: `FPSCharacterPlayer → CharParent → CameraParent → Camera`. **Yaw** = root `eulerAngles.y`; `PlayerMove.CameraParentEuler` = look euler (future head sync). No body mesh → primitive capsules are correct.
- Scenes: store = **`GameScenePC`**; menu/loader = **`LoadingSceneCrazy`**. Player exists only in the store; detect via `FindFirstObjectByType<PlayerMove>()` (GameRefs, throttled).
- Singletons: `SingletonBehaviour<T>.Instance` is **public static** (`get_Instance` confirmed). Most game fields are **private** → `AccessTools` or public members; verify visibility first (dnfile via pip parses DLLs in-session; you can also trace IL — see workflow).

**Economy / money (M2) — money runs through a STRING-KEYED EVENT BUS (verified):**
- **`EventManager`** (global namespace) is the bus: generic `AddListener<T>(string key, Action<T>)` / `RemoveListener` / **`NotifyEvent<T>(string key, T arg)`** (plus 0- and 2-arg overloads). `NotifyEvent` = "raise".
- **`EconomyEvents`** (global ns) holds the keys as **public static `string`s** (not event objects): `ADD_SOFT_CURRENCY`, `REMOVE_SOFT_CURRENCY`, `ADD_HARD_CURRENCY`, `REMOVE_HARD_CURRENCY`, `ADD_MEAT`, `REMOVE_MEAT`, `LEVEL_UP`.
- `EconomyManager.Awake` **subscribes** its `AddSoftCurrency`/`RemoveSoftCurrency`/`AddHardCurrency`/`RemoveHardCurrency` to those keys. `SoftCurrencyDisplay` (the HUD) **also subscribes** (in `Start`) and repaints via `UpdateMoney`. ⇒ **Raising the event = value change + HUD repaint; calling `AddSoftCurrency` directly = value change only** (HUD stays stale until a scene reload). *This is why M2's mirror RAISES the event.*
- `EconomyManager`: public **`SoftCurrency`** getter; public **`AddSoftCurrency(float amount)`** / **`RemoveSoftCurrency(float amount)`** are the **only public mutators** (no setter). Private `softCurrency`. `AddSoftCurrency` clamps negatives→0, calls `SaveSoftCurrency`, fires `ReachBalance1k/5k/25k`; a static `isPlaytest` flag gives ×5 money in playtest builds. `DebugAddSoftCurrency` only raises the event.

**Save / load (M3):** `ToolBox.Serialization.DataSerializer` (in `com.intothedev.savesystem.dll`, **not referenced** by the csproj → reach it via `AccessTools.TypeByName`), all static:
- `_currentProfileIndex` (int) = active slot; player slots are **1–4** (`dataSlot1..4`). `_data` = in-memory dict; managers write to it on change; **`SaveFile()` [no-arg] → `SaveFileSafe()` is SYNCHRONOUS** (writes a temp file, then `File.Move` swaps it in) → reading the file right after a save is safe.
- `GeneratePath(int)` returns the full path `…/Save_{index}.data` under `Application.persistentDataPath` (`…LocalLow\Yolo Games Studio\Megastore Simulator`). `ChangeProfile(int)` = set index + `GeneratePath` + `LoadFile` (loads that slot into `_data`; **no-ops if already current** — so to force a reload, set `_currentProfileIndex` to a sentinel first). `HasSave(int)`, `DeleteData(int)`. **No range-check on the index** → M3 uses a dedicated coop slot **99** (outside 1–4) so the client never touches her real saves.
- **Load flow:** `LoadScreen` (main-menu controller, lives in `LoadingSceneCrazy`) — `OnLoadButtonClicked()` and `OnContinueButtonClicked()` both run the `LoadGameScene` coroutine (menu → `GameScenePC`). `LoadGameWindow.LoadGameOnTheSelectedSlot` = `ChangeProfile(idx)` + `loadScreen.OnLoadButtonClicked()`. ⇒ **programmatic load = `ChangeProfile(slot)` then `LoadScreen.OnLoadButtonClicked()`** — which needs a live `LoadScreen`, so **the client must accept the invite from the MAIN MENU**.
- `ApplicationStateObserver` auto-saves on quit. **SaveGuard** Harmony-blocks the 7 `DataSerializer` disk methods **for clients only** (so coop play never overwrites a save). Our M3 client writes the coop file with `File.WriteAllBytes` directly (not a DataSerializer call → not blocked).
- **Progression rides along in the save:** tutorial state, unlocks, store name, owned licenses all transfer with the snapshot. ⇒ **no "tutorial sync" module is needed.**

**Day / time (M4) — the clock is a host-simulated continuous value (verified by reading TimeManager IL):**
- `TimeManager : SingletonBehaviour<TimeManager>` (public, global ns; `Instance` public static). Canonical clock state is two ints: **`dayCount`** (the day number) and **`quarters`** (tenths of a minute since 06:00 — the integer master clock). `mins` (float) = `quarters / 10`. Public getters: **`CurrentDay`** (= `dayCount`) and **`CurrentMin`** (= `quarters / 10`, whole minutes). One `(day, minute)` pair fully defines the time.
- **`DayRoutine()`** (private coroutine, started once in `Start` via `StartCoroutine`) is the **sole clock driver**: while the store is open it increments `quarters` every 0.1 game-min, derives `mins`, fires the static **`OnMinPassed` (Action)** each whole minute, runs threshold logic (sundown at quarters 7500=18:30, shift change 4800=14:00, spawn-over 8400=20:00, end-of-day UI at 9600=22:00), and stops at `mins >= 960`. Because it's a pure loop, suppressing it on the client (return an empty `IEnumerator` from a Harmony prefix on `DayRoutine`) cleanly stops the client advancing its own clock.
- Day rollover = **`StartTheNewDay()`** (`dayCount++`, `mins=0`, `quarters=0`, repaints, fires `NEW_DAY_STARTED`); reached via the End-Day button → `OnEndDay()` (closes store, fires `DAY_ENDED`, `SaveFile`) → next-day UI → `StartTheNewDay`. `ChangeTime(hour)` sets the clock to an hour boundary but does **no repaint** (so it's not the apply path).
- **Applying time on the client must repaint, like money RAISES its event:** set `dayCount`/`quarters`/`mins` (private → `AccessTools`), then call the game's own **`RepaintDay`** (day label), **`RepaintHourText`** (HUD clock), **`RepaintSun`** (sky+lights) so the screen matches single-player. Poking the fields alone leaves the UI/lighting stale. (This is `Game/DayCycle/TimeBridge.cs`.)
- Time is a **pollable** value, so unlike money the host needs **no Harmony hook** to detect changes — `TimeModule.Tick` just diffs `(CurrentDay, CurrentMin)` each frame and broadcasts on a real change. Clients send **nothing** upstream (pure consumers; no intent message).

**Future targets:** NPCs use `CharacterMovement` (NavMeshAgent + Animator — Employee/Restocker/Cashier/customers). Managers still to sync: `CustomerManager`, `BoxManager`, `StockManager`, `CheckoutManager`, `OrderManager`, … (`TimeManager` done in M4). Box-carry hooks: `PlayerMove.boxParent` / `handTruckParent` / `platformCartParent`. Misc: new Input System (`Keyboard.current`); URP (primitive materials need `Shader.Find("Universal Render Pipeline/Lit")` or render pink); Odin Serializer present.

## Code state (all built; M2 + M3 + M4 confirmed in-game)

`C:\Users\uipko\dev\MegastoreCoop` — `MegastoreCoop.sln`, `src/` (plugin, netstandard2.1), `tests/` (console harness).

- `Plugin.cs` — thin entry. Hotkeys **F7** host+invite · **F8** leave · **F9** fake-friend. Modules registered, in order: `HandshakeModule`, `AvatarModule`, **`SaveSyncModule(new SaveBridge())`**, **`EconomyModule(new EconomyBridge())` + `MoneyPatches.Bind(economy)`**, **`TimeModule(new TimeBridge())`** (no Bind — `TimePatches` is PatchAll-discovered). Pumps `NetManager` + `GameRefs.Tick` per frame.
- `Net/Core/` — `PeerId`; `ITransport`(+`SendMode`); `ISession`(+`Peer`,`SessionState`); `NetWriter`/`NetReader` + `Protocol` (**Version=1, ModVersion="0.5.0"**) — **now includes `Bytes(byte[],offset,count)` writer + `Bytes(count)` reader** for raw blobs (save chunks); `MessageRouter`; `INetworkModule`+`NetworkModuleBase`+`INetContext`+`NetRole`; `ModuleHost` (per-module try/catch); `NetManager` (orchestrator, static `Active`, star topology, `SendToHost`/`SendTo`/`Broadcast`/`LeaveSession`, `Pump`).
- `Net/Transport/SteamP2PTransport.cs` — legacy ISteamNetworking behind `ITransport`; 8 KB recv buffer but **oversized packets get a one-off buffer**, and reliable sends are Steam-fragmented.
- `Net/Session/SteamLobby.cs` — friends-only lobby, overlay invite, membership→events, `mc_version` lobby data.
- `Net/Modules/HandshakeModule.cs` — version gate (HELLO/WELCOME/REJECT). Internal `*Override` test seam.
- `Net/Modules/Players/` — `PlayerRegistry`(+`NetPlayer`), `IAvatarBody`, `AvatarModule` (msg **0x0010** `{who,pos,yaw}` @ 15 Hz Unreliable, host relays, echo-guarded; injected sampler + body factory → harness-testable).
- `Net/Modules/Economy/` — **`EconomyModule`** (msg **0x0020** MoneyIntent client→host, **0x0021** MoneyState host→all; both Reliable) + **`IEconomyBridge`** seam. Host postfix → broadcast; client prefix → send intent + skip; `SendInitialState` pushes balance; mirror applies via the bridge. Game-free, harness-tested.
- `Net/Modules/SaveSync/` — **`SaveSyncModule`** (msg **0x0070** SaveChunk `{seq,total,len,bytes}`, Reliable, 4 KB chunks; host `SendInitialState` captures+chunks; client reassembles by seq → `LoadJoinedWorld`; `OnSessionStop` → `RestoreAfterCoop`) + **`ISaveBridge`** seam. Game-free, harness-tested.
- `Net/Modules/DayCycle/` — **`TimeModule`** (msg **0x0030** TimeState host→all `{day:int, minute:int}`, Reliable) + **`ITimeBridge`** seam. Host `Tick` diffs the clock and broadcasts on whole-minute/day change; `SendInitialState` pushes current; client `OnState` mirrors via the bridge; **no client→host intent** (pure consumers). Game-free, harness-tested. *(Namespace/folder is `DayCycle`, NOT `Time` — a `MegastoreCoop.*.Time` namespace shadows `UnityEngine.Time` and breaks every Game-edge file that uses `Time.deltaTime`. Types keep their `Time*` names.)*
- `Game/` (the ONLY folder naming game types):
  - `GameRefs`, `RemoteAvatarBody`, `DebugFakeFriend`, `Patches/SaveGuardPatch` (M1).
  - **`Economy/EconomyBridge.cs`** — `ReadBalance` via `EconomyManager.Instance.SoftCurrency`; `ApplyDelta` **raises `EventManager.NotifyEvent<float>(EconomyEvents.ADD/REMOVE_SOFT_CURRENCY, amount)`** (reflection, resolved once) under the `MoneyPatches.ApplyingRemote` guard → value + HUD both update.
  - **`Economy/MoneyPatches.cs`** — Harmony prefix/postfix on `EconomyManager.AddSoftCurrency`/`RemoveSoftCurrency` (prefix: client → intent + skip; postfix: host → broadcast). Inert when no module is bound or offline.
  - **`Save/SaveBridge.cs`** — `CaptureHostSave` (SaveFile() + read current slot bytes); `LoadJoinedWorld` (write coop slot **99** + force `ChangeProfile(99)` + `LoadScreen.OnLoadButtonClicked()`); `RestoreAfterCoop` (delete coop files + return to `LoadingSceneCrazy`). All `DataSerializer` access via `AccessTools` by name.
  - **`DayCycle/TimeBridge.cs`** — `ReadClock` via public `TimeManager.Instance.CurrentDay`/`CurrentMin` (reflection-free); `ApplyClock` sets private `dayCount`/`quarters`/`mins` (`AccessTools`) then calls `RepaintDay`/`RepaintHourText`/`RepaintSun` so the client's HUD clock, day label, and lighting update like single-player.
  - **`DayCycle/TimePatches.cs`** — `[HarmonyPatch]` prefix on `TimeManager.DayRoutine`: on a **client**, return an empty `IEnumerator` and skip the original so the client never advances its own clock (host-authoritative). Inert offline/host. No `Bind` needed (clients send no intents).
- `tests/` — loopback harness (`LoopbackHub/Transport/Session` + `Program.cs`): serialization round-trip, router rules, handshake, version-gate, avatar streaming, **economy sync (intent→apply→broadcast→mirror, late-join, anti-cheat)**, **`TestTimeSync` (host clock → client mirror, diff-throttle, day rollover, two late-joins, client-is-pure-consumer)**, **save sync (chunked transfer reassembles byte-for-byte, cleanup on leave)**, module crash isolation. Run: `dotnet run --project C:\Users\uipko\dev\MegastoreCoop\tests`. **All passing** (incl. `TestTimeSync`).

**Message-id map:** `0x0001/2/3` handshake · `0x0010` avatars · `0x0020/0x0021` economy · `0x0030` day/time · `0x0070` save/join. Reserved: `0x0040` boxes/shelves · `0x0050` checkout · `0x0060` customers. Each module owns its consts — no central enum.

## Workflow rules (earned, not theoretical)

- Build: `dotnet build "C:\Users\uipko\dev\MegastoreCoop\src\MegastoreCoop.csproj"` → auto-copies the DLL to the game's `BepInEx/plugins/`. **Always launch through Steam.** **The assistant's sandbox has NO `dotnet` and `git` is read-only there — Uipko builds in Rider, runs the harness, and commits.**
- `BepInEx/LogOutput.log` **flushes fully only on game exit** — quit before reading.
- Ladder: harness (seconds) → solo in-game → two-machine. Both machines must run the **same build** (gate enforces). The version gate won't catch a stale build if the version string matches, so **bump `ModVersion` whenever wire behavior changes** and rebuild both.
- DLL recon: `pip install dnfile --break-system-packages`. You can read **structure** (types/methods/fields/visibility/params) and **trace IL** (calls/fields/branches — see `/tmp` recon scripts pattern) but not reconstruct clean C# — use Rider's Ctrl+Click for real source. Prefer runtime instrumentation when uncertain.
- New Unity type fails with CS1069 → add the matching `UnityEngine.*Module.dll` reference (SceneManager + FindFirstObjectByType are in `UnityEngine.CoreModule`, already referenced). Target stays `netstandard2.1`.

## Known limitations / decisions (v0.5.0)

- **Client must accept the invite from the MAIN MENU** (a live `LoadScreen` is required to trigger the world load). Accepting mid-game stages the save but logs a note instead of auto-entering.
- After the snapshot, **avatars + money + day/time stay in sync**; customers/stock/orders/checkout/boxes still diverge (each game simulates independently). That gap *is* the roadmap.
- On client leave: coop slot 99 is deleted and she's returned to the main menu; her real saves (1–4) are never touched.

## Next roadmap & the "make it generic" decision

The user asked whether we can build **one generic replication mechanism** (Java-Spring-annotation style) instead of hand-writing each module. **Conclusion (acted on through M4):** don't build a full attribute/reflection framework — it's the over-engineering trap (we don't own the game's classes, so we can't annotate them; and the systems aren't uniform — money is value-sync, customers are transform-streaming, boxes are physics-ownership). Instead, **rule of three:** day/time is now built as the *second* value-sync by hand (M4 ✅) — so the **next step is to extract a reusable `SyncedValue<T>` helper** from money + day/time, making future value-syncs ~10 lines. The codebase has two reusable patterns: **streaming** (avatars; customers will reuse it) and **value-sync** (money + day/time; `SyncedValue<T>` to be extracted next).

**Build order (easiest → hardest):**
1. **Day/time** (`TimeManager`, ids 0x0030) — ✅ **DONE (M4, v0.5.0, confirmed in-game).** Host streams the clock; client mirrors it; client `DayRoutine` suppressed. The second value-sync.
2. **Extract `SyncedValue<T>`** from money + day/time (the earned helper) — **← NEXT.** Both concrete value-syncs now exist, so the rule-of-three extraction is unblocked. See *Immediate state* for the shape to factor out.
3. **Shelves & stock** (`StockManager`, ids 0x0040) — restock together; client sends intent, host arbitrates + broadcasts.
4. **Ordering / deliveries** (`OrderManager`).
5. **Checkout** (`CheckoutManager`) — ties customers + economy.
6. **Customers** (`CustomerManager` + `CharacterMovement` NPCs, ids 0x0060) — host-owned, **reuse the avatar streaming pattern**. Highest "alive together" payoff, hard.
7. **Carried boxes** (`BoxManager` + `PlayerMove` carry parents) — physics ownership, the hardest; defer like SuperMP.
8. Polish: name labels over avatars, head pitch via `CameraParentEuler`, animations, tighten `AcceptPolicy` to lobby members, reconnect robustness, optional `SteamSocketsTransport`.

## Immediate state

**M4 (day/time) is DONE and user-confirmed on two machines** — built, harness green (`TestTimeSync` passes), and verified in-game: the client's HUD clock, "Day N" label, and sky/lighting track the host, day rollover propagates, and her clock stays put instead of drifting (her `DayRoutine` is suppressed). Shipped at **v0.5.0**. *If it isn't committed yet, that's the user's step:* `git add -A && git commit -m "Add day/time sync (M4) + bump to 0.5.0"`.

**▶ NEXT TASK — START HERE (roadmap step 2): extract `SyncedValue<T>`.** Money + day/time are the two value-syncs; factor their shared shape into one harness-tested helper and re-express both modules on top of it. **Work harness-first — do not touch the game until the harness is green.**

**Acceptance:**
1. `EconomyModule` (its STATE half) and `TimeModule` both re-expressed as thin wiring over `SyncedValue<T>`.
2. **Every existing harness test still passes unchanged** — that's the regression proof (`TestEconomySync`, `TestTimeSync`, etc.).
3. **Wire bytes identical** (same msg ids + payloads) ⇒ **no `ModVersion` bump and old↔new stay compatible.** Verify, don't assume.
4. Quick two-machine smoke: money + clock still sync as before.

**The helper owns the common core** (no game, no Steam → lives in `Net/Core/SyncedValue.cs`, harness-testable like `NetWriter`):
- one STATE msg id; `OnState` applies an **absolute** value, host-guarded (the host ignores inbound STATE — only clients apply);
- `SendInitialState(peer)` pushes the current value (late-join);
- broadcasts on change, with a **diff** so it only sends on a real change;
- `T` is (de)serialized via injected `write`/`read` lambdas (always absolute state, never deltas, so a miss self-corrects).

**Leave the two axes where money & time DIFFER pluggable — do NOT fuse them:**
1. *Change detection.* Time **polls** (`PollTick()` reads a `Func<T>` each frame and diffs). Money is **event-driven** (its Harmony postfix calls `NotifyChanged()`). Support both — a module uses whichever it needs.
2. *Client intents.* Keep intents **out** of the helper. `TimeModule` has none. `EconomyModule` keeps its own INTENT msg (0x0020) + the client prefix that forwards a delta; only its STATE half (0x0021) moves into the helper.

Sketch:
```csharp
public sealed class SyncedValue<T>
{
    public SyncedValue(ushort stateMsgId, Func<T> readLocal, Action<T> applyLocal,
                       Action<NetWriter,T> write, Func<NetReader,T> read,
                       IEqualityComparer<T> eq = null);
    public void Register(INetContext ctx);                  // ctx.Router.Register(stateMsgId, OnState)
    public void PollTick(INetContext ctx);                  // host: v=readLocal(); if changed -> broadcast
    public void NotifyChanged(INetContext ctx);             // host: broadcast readLocal() now (event path)
    public void SendInitialState(INetContext ctx, PeerId peer);
}
```
- `TimeModule` → one `SyncedValue<ClockState>` (a `readonly struct ClockState { int Day, Minute; }`), `PollTick` in `Tick`, `applyLocal = bridge.ApplyClock`.
- `EconomyModule` → one `SyncedValue<float>` for the balance, `applyLocal = v => bridge.ApplyDelta(v - bridge.ReadBalance())`, `NotifyChanged()` called from the host postfix; the INTENT half stays as-is.

**Guardrail (the whole point of doing this carefully):** if the two modules don't collapse to ~10–15 lines each over a *thin* helper — if you catch yourself adding flags to make money and time agree — **stop and don't force it.** Two examples isn't always enough to abstract from; leave them hand-written and do step 3 instead, and write down what didn't fit. This is the §10 over-engineering line.

After step 2, **step 3 (shelves & stock, `StockManager`)** is the first system needing real client→host **intents + host arbitration over a collection** (not a scalar) — a new pattern and a bigger recon.

**Day/time notes worth keeping** (confirmed in-game; may matter when generalizing or extending):
- Sync granularity is **whole minutes** (the game's `OnMinPassed` cadence), so the client's sun steps once per game-minute. If that ever looks too coarse at dusk, broadcast `quarters` (0.1-min) instead — a ~3-line change in `TimeModule` + `TimeBridge`.
- **Join-time seeding:** the host's time `SendInitialState` fires *before* the client's `TimeManager` exists (she's still loading the save), so it no-ops; her clock is **seeded by the save snapshot** and **corrected by the first live broadcast** within ~1 game-minute. Works because the snapshot time *is* the host's time at that instant. (If a stale clock on join ever shows up, the cheap fix is to re-apply the last received `(day,minute)` each client `Tick` until `TimeManager` exists — deliberately not added; no observed need.)
- **Naming gotcha (cost a build):** never name a namespace `MegastoreCoop.*.Time` — it shadows `UnityEngine.Time` for every Game-edge file (`Time.deltaTime` → CS0234). The feature lives under `DayCycle/`; the types keep their `Time*` names.
