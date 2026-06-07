# Megastore Simulator — Coop Mod: Plan & Workflow

Target: play coop with one other person (you + gf). Host-authoritative. Built on **BepInEx 5 + Harmony** and **Steam P2P** (the game already ships Steamworks.NET, so we get the transport for free).

First milestone: **connect over Steam and see each other walking around the same store.**

> **Two docs, two jobs:** [`ARCHITECTURE.md`](./ARCHITECTURE.md) is the source of truth for the design and the step-by-step build plan — start there for *how* to build it. **This file (`PLAN.md`)** is the practical companion: tooling/Rider setup, the build-and-test loop, references, and prior-art.

---

## 0. The facts we're building on (verified from your install)

| Thing | Value | Why it matters |
|---|---|---|
| Engine | Unity **6000.0.73f1** | Modern Unity 6 |
| Scripting backend | **Mono** (`MonoBleedingEdge/`, readable `Assembly-CSharp.dll`) | We can decompile + patch real C#. The easy case. |
| Mod loader | **BepInEx 5** (Tobey's pack) | Standard for Unity Mono |
| Transport | **Steamworks.NET** shipped (`com.rlabrecque.steamworks.net.dll`) | Steam lobbies + P2P, no extra netcode lib needed |
| Steam App ID | **3819640** | Needed for direct-launch testing |
| Codebase lineage | internal paths read `\Assets\_SuperMarketManager\...` | Megastore is built on the Supermarket Simulator project → class/method names from that game transfer |
| Real symbols found | `PlayerMovement`, `CharacterMovement`, `GameManager`, `EconomyManager`, `Balance` (money), `*Manager` singletons | Our patch targets exist and are named sensibly |

> ⚠️ **Superseded by live verification:** the actual player is the `FPSCharacterPlayer` object driven by **`PlayerMove`** — `PlayerMovement` is an unused leftover kit, and `GameManager.character` stays null in the store. Details: `ARCHITECTURE.md` §0 errata.

There is **no built-in netcode** (no Mirror/FishNet/Photon/Netcode for GameObjects, no `NetworkBehaviour`/RPC/SyncVar). We add networking ourselves.

---

## 1. How we load the mod into the game

[BepInEx](https://github.com/toebeann/BepInEx.MegastoreSimulator) does it. The flow:

1. You install **Tobey's BepInEx Pack for Megastore Simulator** into the game folder.
2. It drops a `winhttp.dll` (a "doorstop") next to the game `.exe`. When the game starts, Windows loads that DLL first; it bootstraps BepInEx before Unity fully spins up.
3. BepInEx loads every `*.dll` in `BepInEx/plugins/` that has a `[BepInPlugin]` class.
4. Our mod **is** that DLL. Inside it, **Harmony** lets us "patch" any game method — run our code before/after/instead of the original — which is how we'll hook into movement, money, shelves, etc.

So loading = "drop our compiled DLL into `BepInEx/plugins/` and launch the game." Our project's build step does that copy automatically (see §6).

---

## 2. The Rider workflow (you have JetBrains)

Rider is the best fit here and replaces a couple of separate tools.

- **Open the project**: open `MegastoreCoop.sln` in Rider.
- **Read the game's code (no separate decompiler needed)**: `Assembly-CSharp.dll` is a project reference. In Rider, expand it in the Solution Explorer, or `Ctrl/Cmd+Click` any game type/method in your code → Rider decompiles it inline. This is your replacement for dnSpy/ILSpy. Use it constantly to find the exact method name + signature you want to patch.
- **Build**: `Build → Build Solution` (or `Ctrl+F9`). Our post-build step copies the DLL straight into `BepInEx/plugins/`.
- **Run/test**: launch the game from Steam, watch the BepInEx console (see §3).
- **Optional — Unity support plugin**: Rider's bundled Unity plugin adds nice navigation; install if prompted. (Live debugger *attach* to a shipped retail player is unreliable — see §3 — so don't rely on it.)

### One-time toolchain setup (you said "need setup help")

1. **.NET SDK** — install the latest .NET SDK from <https://dotnet.microsoft.com/download>. Gives you `dotnet build` and is what Rider uses under the hood.
2. **Rider** — install from the JetBrains Toolbox. (Your decompiler is built in.)
3. **BepInEx pack** — download [Tobey's BepInEx Pack for Megastore Simulator](https://www.nexusmods.com/megastoresimulator/mods/2) and extract its contents into the game folder (replace files if prompted). Per the pack's own instructions you should then see a **`BepInEx/`** folder plus **`winhttp.dll`** and **`doorstop_config.ini`** next to `Megastore Simulator.exe`. The reference DLLs our project needs (`BepInEx/core/BepInEx.dll` and `0Harmony.dll`) **ship inside the zip** — they exist the moment you extract, so you can build right away. Then **launch the game once from Steam and quit at the main menu**: this first run generates `BepInEx/config/`, the `BepInEx/plugins/` folder and `BepInEx/LogOutput.log`, and confirms BepInEx actually loads (you'll see a loading splash). ⚠️ **Always launch through Steam — never double-click the `.exe`**, or BepInEx won't inject (this is called out explicitly in the pack's README).
4. **Config the console (optional)** — by default the pack logs to `BepInEx/LogOutput.log` with no console window. To get a live console window, open `BepInEx/config/BepInEx.cfg` and set `[Logging.Console] Enabled = true`. Either way, `LogOutput.log` always has the full log.

---

## 3. Testing & live reload

**Normal loop (reliable):** Build in Rider → DLL auto-copies to `BepInEx/plugins/` → **launch the game from Steam** (never the `.exe` directly) → read the log. Logs always go to `BepInEx/LogOutput.log`; if you enabled the console window (setup step 4) they also appear there live. The game boots fast, so build→relaunch is a perfectly workable loop. Our code logs every important step, so "did it work" is answered by reading the log.

**Live reloading — partial, with caveats.** BepInEx has a tool called **ScriptEngine** (from the BepInEx.Debug tools) that reloads plugins from `BepInEx/scripts/` when you press **F6**, without restarting the game. It's great for tweaking plain logic, but it does **not** play perfectly with Harmony patches or with network state (reloading mid-session can leave dangling patches/sessions). Use it for fast iteration on non-patch logic; restart the game when you change patches. Don't expect Visual-Studio-style hot reload.

**Debugger attach — don't count on it.** Attaching Rider's managed debugger with breakpoints works for the Unity *editor*, but a shipped retail Mono player usually isn't a "development build," so attach is flaky. Logging is the dependable tool here. (dnSpy can *sometimes* attach to Mono games for breakpoints if you ever need it.)

**Multiplayer testing — the real constraint.** You need two Steam accounts on two machines, because Steam runs one instance per account. Practical options:
- **Best:** you + your gf on two PCs. This is exactly your use case anyway.
- A second Steam account on a second PC (or laptop) for solo iteration.
- **Loopback for serialization:** you can unit-test packet read/write logic in isolation (write a packet, read it back, assert it matches) without Steam at all — handy for catching bugs before a 2-machine test.

**Save safety (copying SuperMP's approach):** the host plays on a normal save; clients run with **saving disabled** so two machines never fight over one save file. We implement this early to avoid corrupting your real save.

---

## 4. The Steam P2P foundation we need no matter what

This is the invariant core — it doesn't change regardless of whether we end up syncing 1 thing or 100. It's already scaffolded in `src/Net/SteamNetwork.cs`. Six pieces:

1. **Piggy-back on the game's Steam session.** The game already calls `SteamAPI.Init()`. We must **never** init again — we just use the static Steamworks.NET API on the running session. (Re-initing breaks Steam.)
2. **Identity.** Every player is a `CSteamID` (`SteamUser.GetSteamID()`).
3. **Lobby layer (discovery + invites).** `SteamMatchmaking` creates a friends-only lobby; `SteamFriends.ActivateGameOverlayInviteDialog` lets the host invite via the Steam overlay; `GameLobbyJoinRequested_t` fires when the friend accepts; `JoinLobby` puts them in. The lobby also tells a joiner who the **host** is (`GetLobbyOwner`).
4. **Transport (raw bytes).** Steam P2P: `SendP2PPacket` / `ReadP2PPacket`, plus accepting the channel via the `P2PSessionRequest_t` callback. We use the simple "legacy" P2P API to start; can upgrade to SteamNetworkingSockets later.
5. **A per-frame pump.** Each frame we drain all waiting packets and dispatch them by their first byte (the `MsgType`). Callbacks fire automatically because the game already pumps `SteamAPI.RunCallbacks()`.
6. **Roles + lifecycle.** Exactly one **host** (the lobby owner = authority); everyone else is a **client** (sends intents, receives state). Plus a clean connect → handshake → disconnect/cleanup path.

Everything we build later — avatars, money, shelves, customers — is just **a new `MsgType` and a handler** riding on top of this. The packet protocol lives in `src/Net/NetProtocol.cs`.

The scaffold already does: press **F7** to host + open the invite dialog, accept on the other machine, and both sides log a successful **handshake**. That proves the whole pipe end-to-end. **F8** leaves.

---

## 5. What we can (and can't) take from Supermarket Simulator / SuperMP

**Can't:** copy SuperMP's code. Its public repo (`SatyPardus/SuperMP-Public`) is **README + a compiled DLL only** — no source, no license. Lifting it isn't possible or legal.

**Can — and this is a lot:**
- **The shared codebase.** Megastore's internals literally sit under `\Assets\_SuperMarketManager\...`, i.e. it's built on the Supermarket Simulator project. So the class/method knowledge from that game's modding scene maps onto ours. When you need to find "where does restocking happen," Supermarket Simulator tutorials/mods point you at the same class names (verify each in Rider's decompiler, since Megastore extends them — e.g. it adds escalators, cars, multiple floors).
- **The architecture, confirmed.** SuperMP is host-authoritative, disables client saving, and version-gates host/client. We adopt all three.
- **A free map of the hard parts.** SuperMP's own "Known Issues" tells us exactly where the pain is, so we sequence around it:

  | SuperMP known issue | Lesson for us |
  |---|---|
  | Restockers invisible on clients, boxes "float" | NPC employees + carried objects need explicit ownership + transform sync; do them late |
  | Sounds mis-synced | Don't try to network audio; let each client play sounds locally off state changes |
  | Bank loans not synced → infinite money | All economy mutations must go through the **host** only |
  | Players pushed through walls by thrown boxes | Be careful with networked physics; prefer host-authoritative positions |
  | Cashier scan UI wrong on client | UI state needs syncing separately from logic |
  | No player animations | Sync transforms first; animations are a later polish pass |

**For actual reusable *code***, our own `SteamNetwork.cs` + `NetProtocol.cs` are the foundation; beyond that, lean on **public Steamworks.NET P2P samples** and **BepInEx/Harmony docs**, which are openly licensed — not SuperMP's binary.

---

## 6. Project layout

```
_MegastoreCoopMod/
├─ ARCHITECTURE.md         ← canonical design + build sequence (read this for the "how")
├─ PLAN.md                 ← this file: setup, workflow, testing, references, prior-art
├─ MegastoreCoop.sln       ← open this in Rider
├─ .gitignore
└─ src/
   ├─ MegastoreCoop.csproj ← references game + BepInEx DLLs; auto-copies build to plugins
   ├─ Plugin.cs            ← BepInEx entry point; F7 host / F8 leave; pumps the network each frame
   └─ Net/
      ├─ NetProtocol.cs    ← MsgType enum + tiny packet writer/reader (the wire format)
      └─ SteamNetwork.cs   ← the §4 foundation: lobby, transport, pump, roles, lifecycle
```

> The `src/` tree above is the **current scaffold**. The refactored target structure (Transport / Session / Core / Modules / Game) is defined in [`ARCHITECTURE.md`](./ARCHITECTURE.md) §4.

> **Keep this source project separate from the Steam install** (e.g. move it to `C:\Dev\MegastoreCoop`). The official BepInEx dev workflow keeps your project independent of the game — only the *compiled DLL* is deployed into `BepInEx/plugins/`, which our build does automatically. The concrete reason to move it: if you ever **uninstall the game**, Steam deletes this entire folder (and a "verify integrity" / update can disturb it). It's also just cleaner. The build still works from anywhere because `MegastoreCoop.csproj` points back at the install via the `GameDir` property — **edit that property if your install path ever changes.**

---

## 7. Roadmap (the long arc — detailed build steps live in ARCHITECTURE.md §8)

> **Source of truth:** the step-by-step plan to the first milestone (host → invite → version-checked handshake → see each other move), each step with a test, is **[`ARCHITECTURE.md`](./ARCHITECTURE.md) §8**. The architecture behind it is §2–§5, the future-module pattern is §6, and what's deferred (and why it's cheap to add later) is §10. This section is only the big-picture sequence.

- **Milestone 1 — Avatars (current target).** Synchronized remote-player avatars over Steam P2P. *(Build steps: ARCHITECTURE.md §8; design: §2–§5.)*
- **Then, one self-contained module at a time** — each a new folder under `Net/Modules/` that registers itself, never a core rewrite (the pattern is proven in ARCHITECTURE.md §6): shared economy/money → day cycle → boxes & shelves → checkout → customers/NPC AI → save handling & version-gate polish.

For "play with my gf," the milestone plus economy and boxes already make a genuinely fun shared store; the rest makes it robust.

---

## 8. Reality check

This is a real project — SuperMP took many builds and still lists unsolved issues. But it's very doable incrementally, each phase is independently testable, and you get a "wow" moment early (Phase 2: seeing each other move). If official Megastore multiplayer ships first, you've lost nothing — you'll have learned Unity modding on a game you love.

---

## 9. Documentation & references

> ⭐ = read these first, in this order, if you're new. The rest are reference material to reach for when you hit that specific topic.

### BepInEx — what loads our mod
- ⭐ [BepInEx docs home](https://docs.bepinex.dev/) — the hub for everything below.
- [Installing BepInEx (official)](https://docs.bepinex.dev/articles/user_guide/installation/index.html) — the generic install flow. For *our* game, prefer Tobey's pack instructions below.
- [Configuration guide](https://docs.bepinex.dev/articles/user_guide/configuration.html) — every option in `BepInEx.cfg`, incl. enabling the console window.
- [Troubleshooting](https://docs.bepinex.dev/articles/user_guide/troubleshooting.html) — when the mod doesn't load or the game won't start.

### Writing a plugin — the actual coding
- ⭐ [Writing a basic plugin — walkthrough](https://docs.bepinex.dev/articles/dev_guide/plugin_tutorial/index.html) — the 4-part tutorial our project already follows:
  - ⭐ [1. Setting up the dev environment](https://docs.bepinex.dev/articles/dev_guide/plugin_tutorial/1_setup.html) — references, target framework (matches our `.csproj`).
  - ⭐ [2. Creating a plugin project](https://docs.bepinex.dev/articles/dev_guide/plugin_tutorial/2_plugin_start.html) — the `[BepInPlugin]` class + `Awake()` (this is our `Plugin.cs`).
  - [3. Logging messages](https://docs.bepinex.dev/articles/dev_guide/plugin_tutorial/3_logging.html) — the `Logger` we use everywhere.
  - [4. Using configuration files](https://docs.bepinex.dev/articles/dev_guide/plugin_tutorial/4_configuration.html) — for settings (e.g. rebindable host key) later.
- [BepInEx.PluginTemplate](https://github.com/BepInEx/BepInEx.PluginTemplate) — official starter template; useful to compare against our scaffold.

### Harmony — patching the game's methods (Phase 2+)
- ⭐ [Patching methods at runtime (BepInEx)](https://docs.bepinex.dev/articles/dev_guide/runtime_patching.html) — how to hook game methods; this is the core technique for syncing.
- [HarmonyX wiki](https://github.com/BepInEx/HarmonyX/wiki) — the patcher BepInEx 5 ships (the `0Harmony.dll` we reference).
- [Harmony docs (pardeike)](https://harmony.pardeike.net/) — the broader Harmony manual; concepts carry over.

### Tools, debugging & live reload
- [Useful plugins & tools for modding](https://docs.bepinex.dev/articles/dev_guide/dev_tools.html) — includes **ScriptEngine** (the F6 live-reload tool from §3) and the config manager.
- [Debugging plugins with dnSpy](https://docs.bepinex.dev/articles/advanced/debug/plugins_dnSpy.html) · [with Visual Studio](https://docs.bepinex.dev/articles/advanced/debug/plugins_vs.html) — breakpoint debugging (the unreliable-but-sometimes-works path from §3).
- [Decompiling all game assemblies with dnSpy](https://docs.bepinex.dev/articles/advanced/debug/assemblies_dnSpy.html) — Rider does this inline, but this explains the same idea.
- [Doorstop: debugging Unity Mono games](https://github.com/NeighTools/UnityDoorstop#debugging-in-unitymono) — the injector (`winhttp.dll`) under BepInEx.

### This game specifically
- ⭐ [Tobey's BepInEx Pack for Megastore Simulator — install instructions](https://github.com/toebeann/BepInEx.MegastoreSimulator) — the authoritative setup for our game ([Nexus page](https://www.nexusmods.com/megastoresimulator/mods/2)).
- [Modded Megastore Simulator Discord](https://discord.gg/9KrRZx7akG) — where the modders hang out; best place for game-specific questions.
- [All Megastore Simulator mods (Nexus)](https://www.nexusmods.com/games/megastoresimulator/mods) — see how existing plugins are structured.

### Steam P2P — our networking transport (§4)
- [Steamworks.NET](https://steamworks.github.io/) — the C# wrapper the game ships (`com.rlabrecque.steamworks.net.dll`); docs + API listing.
- [Valve: ISteamMatchmaking](https://partner.steamgames.com/doc/api/ISteamMatchmaking) — lobbies & invites (`CreateLobby`, `JoinLobby`, etc.).
- [Valve: ISteamNetworking](https://partner.steamgames.com/doc/api/ISteamNetworking) — the P2P packet API we use (`SendP2PPacket` / `ReadP2PPacket`). Note Valve marks this "legacy" in favor of [ISteamNetworkingSockets](https://partner.steamgames.com/doc/api/ISteamNetworkingSockets) — our planned upgrade later.

---

## 10. Other open-source coop mods to learn from (and the license catch)

There's no formal "how to add Steam-P2P coop to a Unity game with BepInEx" tutorial — the real teaching material is **other mods' source code**. The catch is licensing, and it decides what "take from" actually means:

- **Permissive (MIT/BSD/Apache):** you can copy and adapt the code in our mod, just keep the attribution/license notice. ✅ Safe to lift.
- **Copyleft (GPL/AGPL):** you can read and learn freely, but if you *copy code*, our mod legally has to be released under the same license too. Fine for a personal project, awkward if we ever distribute. ⚠️ Reference freely, copy with care.
- **No license file = all rights reserved:** you may **not** copy the code at all. You *can* still read it and reuse the *ideas/architecture* (ideas aren't copyrightable — specific code is). 👀 Reference only.

### Closest matches — BepInEx mods that add netcode to a Unity game
- [**MegaBonk.Multiplayer**](https://github.com/DeliriumPulse/MegaBonk.Multiplayer) — the best structural blueprint I found. A BepInEx plugin that bolts deterministic online coop onto a single-player Unity game: Harmony patches for game hooks + a **pluggable transport** (`NetDriverCore`, LiteNetLib now / Steamworks later), with `Core/` `Networking/` `Runtime/` (remote avatars) `Patches/` folders — almost exactly our layout. ⚠️ Caveats: it targets **BepInEx 6 / IL2CPP** (ours is BepInEx 5 / Mono, so the IL2CPP-specific bits don't apply), and it has **no license file** → architecture reference only, don't copy code.
- [**UltrakillMultiplayerUtil**](https://github.com/DolfeLive/UltrakillMultiplayerUtil) — a Steam-P2P helper library for BepInEx mods: lobby create/search/join, reliable/unreliable send modes, auto-serialization, and a subscribe-to-type receive model. It's basically a more mature version of our `SteamNetwork.cs` — excellent for seeing how to structure send-modes and callbacks. ⚠️ Custom "AGPL-ish" license → read and learn, don't copy. 💡 Bonus: it documents using **Steam app 480 (Spacewar)** for testing P2P — a known trick for testing lobbies without your real game's appid.
- [**NetworkingReworked**](https://github.com/Ian0526/NetworkingReworked) — a BepInEx/Harmony mod that reworks ownership & network physics in the Unity game R.E.P.O. Good specifically for **ownership-model patterns** (who is authoritative over an object) — a problem we'll hit with boxes/shelves. Check its license before copying.

### Reusable building blocks — permissive, actually copyable
- [**Steamworks.NET**](https://steamworks.github.io/) (**MIT**) — the exact wrapper our game ships. Its docs and examples are directly applicable, and MIT means we can borrow freely.
- [**Steamworks.NET matchmaking & lobbies example**](https://github.com/PickleJesus123/Steamworks.NET-matchmaking-lobbies-example) — a focused Unity example of lobby + P2P using the **same wrapper we use**. Great for cross-checking our lobby/P2P calls. (Confirm its license before copying.)
- [**Facepunch.Steamworks P2P tutorial**](https://github.com/bthomas2622/facepunch-steamworks-tutorial) (**MIT**) — a clean, well-explained P2P + lobby walkthrough ([blog version](https://bthomas2622.github.io/gamedevblog/2020_12_09_post.html)). ⚠️ Uses the *Facepunch* wrapper, not Steamworks.NET — concepts transfer, exact calls differ.
- [**RiptideNetworking-BepInEx**](https://github.com/perzeroo/RiptideNetworking-BepInEx) — packages [Riptide](https://github.com/RiptideNetworking/Riptide) (reliable UDP, **MIT**) for BepInEx. A fallback transport if Steam P2P ever gives us trouble.

### Bigger picture — adding multiplayer to a single-player Unity game from scratch
- [**MSCMP — My Summer Car Multiplayer**](https://github.com/MSCMP) (**GPL-3.0**) — a mature project that added coop to a single-player Unity game over **Steam P2P**. The [old coop-style source](https://github.com/RootKiller/MSCMP-OLD) (e.g. [`Client.cs`](https://github.com/RootKiller/MSCMP-OLD/blob/master/src/MSCMPClient/Client.cs)) shows real session/sync code. ⚠️ Older Unity + custom loader (not BepInEx) and GPL — strong *reference*, copy only under GPL terms.

**Bottom line for us:** copy freely from Steamworks.NET (MIT) and the MIT examples; treat MegaBonk.Multiplayer, UltrakillMultiplayerUtil, MSCMP, and SuperMP as architecture/idea references, not copy sources. Our own `SteamNetwork.cs` already mirrors the patterns these converge on.
