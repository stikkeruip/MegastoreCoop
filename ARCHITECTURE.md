# Megastore Coop — Architecture & Implementation Plan

**Target milestone:** Host a Steam lobby, invite a friend through the Steam overlay, both connect, and **see each other walking around the same store in real time** (synchronized remote-player avatars).

**Guiding rule of this document:** the milestone is the *target*, not the *ceiling*. Everything below is designed so that the next ten synced systems (money, day cycle, boxes, restocking, checkout, customers, saves, version gate) are added by **writing a new self-contained module that registers itself** — not by editing the networking core. Avatar sync is deliberately built as *the first consumer of a general system*.

This is written for someone new to C# and modding. Where a decision matters, I explain *why*, name the alternative, and say what we deliberately are **not** building yet.

---

## 0. What I verified in the decompiled game (so the design isn't blind)

I inspected `Assembly-CSharp.dll` directly (metadata + signatures). These are confirmed facts, not guesses — they anchor every integration decision:

| Question the milestone needs answered | Confirmed answer (from the DLL) | Consequence for the design |
|---|---|---|
| How do I reach game managers? | `GameManager`, `EconomyManager`, `PlayerLook` all extend **`SingletonBehaviour<T>`**, which exposes a static **`Instance`** property (`get_Instance`/`set_Instance`, assigned in `Awake`). | Reach any manager as `Type.Instance`. No need to hunt GameObjects. |
| What **is** the local player object? | **`GameManager.Instance.character`** — a `GameObject` field. (`GameManager` also has `fpsCamera`, `tppCamera`, `isTpp`.) | This single reference *is* the player. Its `Transform` is what we replicate. |
| What drives the player's movement? | **`PlayerMovement : MonoBehaviour`** — a **Rigidbody**-based FPS controller (`rb`, `moveSpeed`, `walkSpeed`, `sprintSpeed`, `orientation` Transform, `moveDirection`, `grounded`; methods `Update`/`FixedUpdate`/`MyInput`/`MovePlayer`/`Jump`). | We read the player root's `Transform`. Remote avatars must **not** carry a Rigidbody (no physics fights). |
| What drives the look/rotation? | **`PlayerLook : SingletonBehaviour<PlayerLook>`** — `mainCam`, `cameraParent`, `mouseSensitivity`, `CameraRotation()`. Camera **pitch** lives here; body **yaw** drives movement `orientation`. | For the milestone, sync body position + yaw. Head pitch is later polish. |
| What about `CharacterMovement`? | **`CharacterMovement : MonoBehaviour`** is the **NPC** mover — `NavMeshAgent`, `Animator`, `LookAt`, `MoveTo()`, `StopMoving()`. Used by `Employee`/`Restocker`/`Cashier`/customers. | **Not** the player. It's the future *customer/employee* sync target — good to know, ignore for now. |
| When does the player exist / scene flow? | Game uses `UnityEngine.SceneManagement.SceneManager` with **`sceneLoaded`** event and `LoadSceneAsync`. **`LoadScreen.LoadGameScene`** is the menu→store transition. | Detect "player ready" by subscribing to `sceneLoaded` **and** polling `GameManager.Instance.character != null`. Never assume it exists at plugin load. |
| Where is "money" for the future economy module? | **`EconomyManager.Instance`** — `softCurrency` (float, the "Balance"), `hardCurrency` (int); methods `AddSoftCurrency`/`RemoveSoftCurrency`/`HasEnoughSoftCurrency`/`get_SoftCurrency`/`SaveSoftCurrency`. | Concrete Harmony hook points for the worked extension example in §6. |
| What future managers exist (the roadmap targets)? | Confirmed singletons: `CustomerManager`, `CarCustomerManager`, `OrderManager`, `BoxManager`, `StockManager`, `TimeManager`, `CheckoutManager`, `MerchantCheckoutManager`, `PalletManager`, `TrayManager`, `StatisticsManager`, `AudioManager`, `InputManager`, `TutorialManager`, `WanderingPeopleManager`, … | Every roadmap item maps to a real manager → a future module. The module pattern must hold up across all of them. |
| Input system? | Game ships **Unity Input System** (`InputManager` full of `InputActionReference`). | The scaffold's `Keyboard.current` (new Input System) is correct. |

A short list of what I **could not** fully resolve from metadata alone, and exactly how to close each, lives in **§7 (Risk & unknowns register)**.

> **ERRATA — verified live in-game (supersedes two rows above).** Runtime inspection (camera-rig dump from inside the store) corrected the static analysis:
> the local player is the **`FPSCharacterPlayer`** root GameObject (`Rigidbody` + `CapsuleCollider`), driven by the public **`PlayerMove`** component — *not* `PlayerMovement` (an unused leftover kit type; the live class merely has a *method* named `PlayerMovement`, which is what the original symbol scan tripped on) and *not* `GameManager.character` (stays null in the store; likely the TPP-model slot). Hierarchy: `FPSCharacterPlayer → CharParent → CameraParent → Camera`, with `PlayerLook` living on the camera. The player has **no visible body mesh** — confirming the primitive-capsule remote avatar. The store scene is **`GameScenePC`**; the menu/loader is `LoadingSceneCrazy`. Detection: `FindFirstObjectByType<PlayerMove>()`, polled. Yaw source: root `eulerAngles.y`; `PlayerMove.CameraParentEuler` exposes look euler for later head sync. Carry-sync hooks for the future boxes module: `PlayerMove.boxParent` / `handTruckParent` / `platformCartParent`.

---

## 1. Executive summary & guiding principles

**What we're building.** A BepInEx 5 / HarmonyX plugin (Unity 6, Mono — the easy case, real C# we can patch) that adds host-authoritative online coop over **Steam P2P**, reusing the game's existing Steam session. The milestone delivers synchronized player avatars; the architecture beneath it is a small, general networking foundation.

**The five layers** (detail in §2): **Transport** (raw bytes) → **Session** (Steam lobby + peers) → **Dispatch/Replication** (message router + modules) → **Game integration** (Harmony patches + typed accessors), with **Serialization** as a cross-cutting utility.

**Guiding principles:**

1. **Interfaces before implementations.** The core depends on `ITransport`, `INetworkModule`, etc. — never on `SteamNetworking.*` directly. Steam lives behind one class.
2. **Features register; the core never grows a switch.** A module claims its own message IDs and Harmony patches at runtime. Adding a system = adding a file. This is the single most important property and §6 proves it.
3. **One authority model, encoded once.** *Host simulates the world; each client owns its own avatar; clients send intents; the host validates and broadcasts state.* Every module reuses this rule rather than reinventing it.
4. **Evolvable wire format + a version gate.** Packets carry a protocol version; the handshake rejects mismatched peers cleanly. New fields are append-only.
5. **Earn every abstraction.** I build exactly six seams (transport, session, router, module lifecycle, player registry, authority/serialization+versioning) because each is demanded by a *named* item on the roadmap. I explicitly refuse to build a generic "mini-Mirror" replication framework (§10) — that's the over-engineering trap here.

**Key decisions & tradeoffs (the three you asked about):**

- **Legacy `ISteamNetworking` (P2P) vs `ISteamNetworkingSockets`.** Start **legacy P2P**: it's already scaffolded, the API is two calls (`SendP2PPacket`/`ReadP2PPacket`), and for 2–4 friends it's more than enough. Valve marks it deprecated, but the cost of that is low for a personal mod, and we neutralize the risk by putting it behind `ITransport` — upgrading to Sockets later is "write `SteamSocketsTransport : ITransport`," touching zero feature code. *Tradeoff:* Sockets gives nicer connection objects, lanes, and better congestion handling, at the price of a more complex connection/callback model. Not worth it for the milestone; trivial to adopt later.
- **Polling vs event dispatch.** Both, each where it fits. Receiving packets is **polled** once per frame (legacy P2P *requires* draining `IsP2PPacketAvailable` — there's no callback for data). Lobby/session lifecycle uses Steam's **event callbacks** (`LobbyCreated_t`, `GameLobbyJoinRequested_t`, …). Routing a parsed message to a feature is **registry dispatch** (a `Dictionary<ushort, handler>`), never a hand-written `switch` — that's what keeps the core closed to edits.
- **How aggressively to abstract now.** Minimally but completely: the six seams above and nothing more. I justify each against a concrete roadmap item and list the tempting-but-deferred abstractions in §10 so the line is explicit.

**Honest scope.** SuperMP (the closest prior art, on the same Supermarket-Simulator codebase) took many iterations and still has open issues. But each phase here is independently testable and the "wow" comes early. If official multiplayer ships first, nothing is lost — the foundation is reusable and the learning is real.

---

## 2. Layered architecture overview

Four layers + one cross-cutting utility. **Dependencies point downward only.** Game-specific code is quarantined at the top edge; Steam-specific code at the bottom edge. Swap either edge without touching the middle.

```
                         ┌─────────────────────────────────────────────────────────┐
   GAME EDGE  (Harmony)  │  Game Integration                                         │
   game-specific, the    │  GameRefs (typed accessors: LocalPlayer = GameManager     │
   only code that knows  │  .Instance.character)   ·   Patches/ (SaveGuard, scene    │
   Megastore types       │  ready)   ·   RemoteAvatar (the visible body)             │
                         └───────────────▲───────────────────────┬─────────────────┘
                                         │ reads transform        │ spawns/updates
                                         │ (intent)               │ bodies
                         ┌───────────────┴───────────────────────▼─────────────────┐
   FEATURE LAYER         │  Modules + Replication                                    │
   self-contained,       │  INetworkModule (Init/OnPeerJoined/Tick/OnPeerLeft/...)   │
   register themselves   │  ModuleHost  ·  PlayerRegistry  ·  AvatarModule           │
                         │  HandshakeModule (version gate)   [Economy, NPCs … later] │
                         └───────────────▲───────────────────────┬─────────────────┘
                                         │ Register(msgId,h)      │ Send / Broadcast
                                         │ INetContext            │ (msgId + payload)
                         ┌───────────────┴───────────────────────▼─────────────────┐
   CORE                  │  NetManager (orchestrator)                                │
   the dispatcher;       │  · owns the per-frame Pump   · NetRole (Host/Client)      │
   knows nothing about   │  · MessageRouter (Dictionary<msgId,handler> — NOT a       │
   the game or Steam     │    switch)   · prepends/strips the packet header          │
                         └──────▲──────────────────────────────────┬───────────────┘
                                │ PeerJoined/Left, IsHost           │ Send(peer,bytes,mode)
                                │ events                            │ TryReceive(...)
              ┌─────────────────┴───────────────┐   ┌──────────────▼────────────────┐
   SESSION    │  ISession  (SteamLobby)         │   │  ITransport (SteamP2PTransport)│  STEAM EDGE
   who is in  │  CreateLobby/JoinLobby/invite,  │   │  SendP2PPacket/ReadP2PPacket,  │  steam-specific
   the game   │  peer list, lobby callbacks,    │   │  Accept/CloseP2PSession,       │  the only code that
              │  host = lobby owner             │   │  P2PSessionRequest accept      │  calls Steamworks
              └─────────────────────────────────┘   └────────────────────────────────┘
                                │                                   │
                                └──────────────┬────────────────────┘
                                               ▼
                                   ┌───────────────────────────┐
   CROSS-CUTTING                   │  Serialization            │
   used by every layer             │  NetWriter / NetReader,   │
                                   │  Protocol.Version, header │
                                   └───────────────────────────┘
```

**How data flows (one sentence per direction):**

- **Outbound:** a module calls `ctx.SendToHost(msgId, writer)` → `NetManager` writes the header `[protocolVer?][msgId]` + the module's payload → `ITransport.Send` hands raw bytes to Steam.
- **Inbound:** `NetManager.Pump()` drains `ITransport.TryReceive` each frame → reads the header → `MessageRouter.Dispatch(msgId, reader, sender)` → the registered module handler runs (e.g. `AvatarModule` pushes a transform sample) → the Game-edge `RemoteAvatar` renders it.

**Why these exact boundaries:**

- **Transport ↔ Session split.** Steam happens to bundle "lobbies" and "P2P packets" in one SDK, but they're different concerns: *discovery/identity* vs *byte delivery*. Splitting them means a future LAN/UDP transport (no Steam lobby) can reuse the session abstraction, and a future Sockets transport can reuse the lobby code.
- **Core ↔ Feature split via a registry.** If the core dispatched with a `switch (msgType)`, every new feature would edit the core file — the exact thing the brief forbids. A `Dictionary<ushort, handler>` that modules populate at init makes the core *closed for modification, open for extension*.
- **Game edge isolated.** Only `GameRefs` and `Patches/` mention `GameManager`, `PlayerMovement`, etc. If a game update renames a field, you fix it in one folder; the netcode core never notices.

---

## 3. Core abstractions & interfaces

These are the contracts. They are minimal but complete for the milestone, and shaped so the roadmap fits without changing them. (Signatures target `netstandard2.1` — Unity 6's own assemblies are built against .NET Standard 2.1, so the plugin must match; we hit CS1705 with 2.0 in practice. No default-interface-methods; we use abstract base classes instead.)

### 3.1 Identity — `PeerId`

A tiny value type wrapping `CSteamID`, so the core never holds a Steam type directly.

```csharp
namespace MegastoreCoop.Net.Core
{
    public readonly struct PeerId : System.IEquatable<PeerId>
    {
        public readonly ulong Value;                       // == CSteamID.m_SteamID
        public PeerId(ulong v) { Value = v; }
        public PeerId(Steamworks.CSteamID id) { Value = id.m_SteamID; }
        public Steamworks.CSteamID Steam => new Steamworks.CSteamID(Value);
        public bool IsValid => Value != 0;
        public bool Equals(PeerId o) => Value == o.Value;
        public override bool Equals(object o) => o is PeerId p && Equals(p);
        public override int GetHashCode() => Value.GetHashCode();
        public override string ToString() => Value.ToString();
        public static bool operator ==(PeerId a, PeerId b) => a.Value == b.Value;
        public static bool operator !=(PeerId a, PeerId b) => a.Value != b.Value;
    }
}
```

*Why:* every dictionary key, message field, and registry lookup uses `PeerId`. Wrapping `CSteamID` now means a future non-Steam transport can mint its own ids without the core caring.

### 3.2 Transport — raw bytes, nothing else

```csharp
namespace MegastoreCoop.Net.Core
{
    public enum SendMode { Unreliable, Reliable }   // maps to EP2PSend now; lanes later

    /// Delivers opaque byte arrays between peers. Knows nothing about lobbies,
    /// message types, players, or the game. The ONLY layer that calls Steamworks P2P.
    public interface ITransport
    {
        bool IsAvailable { get; }                                    // Steam up & reusable?
        void Send(PeerId target, byte[] data, int length, SendMode mode);
        bool TryReceive(out PeerId sender, out byte[] data, out int length); // false when drained
        void OpenSession(PeerId peer);                               // accept/anticipate a peer
        void CloseSession(PeerId peer);
        void Poll();                                                 // backend housekeeping per frame
        event System.Action<PeerId> ConnectionFailed;               // e.g. P2P session error
    }
}
```

The concrete `SteamP2PTransport : ITransport` is the only file that includes `using Steamworks;` for packet I/O. It implements `Send` via `SteamNetworking.SendP2PPacket(...)`, `TryReceive` via `IsP2PPacketAvailable`/`ReadP2PPacket`, `OpenSession`/`CloseSession` via `AcceptP2PSessionWithUser`/`CloseP2PSessionWithUser`, and wires the `P2PSessionRequest_t` callback to auto-accept peers that are in our lobby. The later `SteamSocketsTransport` is a drop-in replacement.

### 3.3 Session — who is in the game

```csharp
namespace MegastoreCoop.Net.Core
{
    public sealed class Peer
    {
        public PeerId Id;
        public string Name;          // SteamFriends.GetFriendPersonaName
        public bool   IsHost;
    }

    public enum SessionState { Offline, Hosting, Joining, Connected }

    /// Lobby + membership + invites. Maps to SteamMatchmaking; emits events, never
    /// touches packets. Host == lobby owner (GetLobbyOwner).
    public interface ISession
    {
        SessionState State { get; }
        PeerId LocalId  { get; }
        PeerId HostId   { get; }
        bool   IsHost   { get; }
        System.Collections.Generic.IReadOnlyList<Peer> Peers { get; }   // remotes only

        event System.Action            Started;     // we created or entered a lobby
        event System.Action            Stopped;     // we left / lobby closed
        event System.Action<Peer>      PeerJoined;
        event System.Action<Peer>      PeerLeft;

        void Host(int maxMembers = 4);               // CreateLobby(friends-only) + invite dialog
        void InviteOverlay();                        // ActivateGameOverlayInviteDialog
        void Leave();                                // CloseP2PSession(all) + LeaveLobby
        string GetLobbyData(string key);             // for the version gate (mc_version)
        void   SetLobbyData(string key, string val);
    }
}
```

`SteamLobby : ISession` owns the Steam callbacks (`LobbyCreated_t`, `LobbyEnter_t`, `GameLobbyJoinRequested_t`, `LobbyChatUpdate_t`) — exactly the ones the scaffold already has — and translates them into the framework-neutral events above. **Keep the callback references as fields** (the scaffold already does this) so the GC can't collect them.

### 3.4 Serialization — evolvable wire format + versioning

This is the scaffold's `NetProtocol.cs`, promoted and given a version. Every packet is `[ushort msgId][payload…]`. (We drop a per-packet protocol-version byte to save bandwidth on the 15 Hz transform stream; version is checked **once** at handshake instead — see §3.7.)

```csharp
namespace MegastoreCoop.Net.Core
{
    public static class Protocol
    {
        public const ushort Version = 1;   // bump on any breaking wire change
        public const string ModVersion = MegastoreCoop.Plugin.Version; // semantic mod version
    }

    public sealed class NetWriter                       // fluent, append-only
    {
        readonly System.IO.MemoryStream _ms = new System.IO.MemoryStream(64);
        readonly System.IO.BinaryWriter _w;
        public NetWriter(ushort msgId) { _w = new System.IO.BinaryWriter(_ms); _w.Write(msgId); }
        public NetWriter Byte(byte v)   { _w.Write(v); return this; }
        public NetWriter Bool(bool v)   { _w.Write(v); return this; }
        public NetWriter Int(int v)     { _w.Write(v); return this; }
        public NetWriter Float(float v) { _w.Write(v); return this; }
        public NetWriter Str(string v)  { _w.Write(v ?? ""); return this; }
        public NetWriter ULong(ulong v) { _w.Write(v); return this; }
        public NetWriter Peer(PeerId p) { _w.Write(p.Value); return this; }
        public NetWriter Vec3(UnityEngine.Vector3 v)    { _w.Write(v.x); _w.Write(v.y); _w.Write(v.z); return this; }
        public NetWriter Quat(UnityEngine.Quaternion q) { _w.Write(q.x); _w.Write(q.y); _w.Write(q.z); _w.Write(q.w); return this; }
        public byte[] ToArray() { _w.Flush(); return _ms.ToArray(); }
        public int Length => (int)_ms.Length;
    }

    public sealed class NetReader
    {
        readonly System.IO.BinaryReader _r;
        public readonly ushort MsgId;
        public NetReader(byte[] data, int length)
        { _r = new System.IO.BinaryReader(new System.IO.MemoryStream(data, 0, length)); MsgId = _r.ReadUInt16(); }
        public byte Byte()  => _r.ReadByte();
        public bool Bool()  => _r.ReadBoolean();
        public int  Int()   => _r.ReadInt32();
        public float Float()=> _r.ReadSingle();
        public string Str() => _r.ReadString();
        public ulong ULong()=> _r.ReadUInt64();
        public PeerId Peer()=> new PeerId(_r.ReadUInt64());
        public UnityEngine.Vector3 Vec3()    => new UnityEngine.Vector3(_r.ReadSingle(), _r.ReadSingle(), _r.ReadSingle());
        public UnityEngine.Quaternion Quat() => new UnityEngine.Quaternion(_r.ReadSingle(), _r.ReadSingle(), _r.ReadSingle(), _r.ReadSingle());
    }
}
```

**Evolution rule (write it on the wall):** *append new fields to the end of a message; never reorder or remove. A change that breaks old readers means a new `Protocol.Version` and the handshake gate refuses old peers.* This is the cheapest forward-compatible scheme that survives a real roadmap, and it costs nothing now.

### 3.5 Message routing — the registry that replaces the switch

```csharp
namespace MegastoreCoop.Net.Core
{
    public delegate void NetHandler(NetReader reader, Peer sender);

    /// Modules populate this at Init(). The core dispatches through it and NEVER
    /// contains a per-message switch. Adding a message type touches no core file.
    public sealed class MessageRouter
    {
        readonly System.Collections.Generic.Dictionary<ushort, NetHandler> _handlers
            = new System.Collections.Generic.Dictionary<ushort, NetHandler>();

        public void Register(ushort msgId, NetHandler handler)
        {
            if (_handlers.ContainsKey(msgId))
                throw new System.InvalidOperationException($"msgId 0x{msgId:X4} already registered");
            _handlers[msgId] = handler;
        }
        public void Unregister(ushort msgId) => _handlers.Remove(msgId);
        public bool Dispatch(NetReader r, Peer sender)
        {
            if (_handlers.TryGetValue(r.MsgId, out var h)) { h(r, sender); return true; }
            return false;                                  // unknown id → caller logs once
        }
    }
}
```

**Message-ID ranges** (documented constants, *owned by each module's own file* — there is no central enum to edit):

```
0x0000–0x000F  core / handshake
0x0010–0x001F  players / avatars          ← this milestone
0x0020–0x002F  economy / money            ← §6 worked example
0x0030–0x003F  day cycle / time
0x0040–0x004F  boxes / shelves / stock
0x0050–0x005F  checkout
0x0060–0x006F  customers / NPC AI
0x0070–0x007F  save / sync-on-join
```

### 3.6 Module lifecycle — the unit of extension

```csharp
namespace MegastoreCoop.Net.Core
{
    /// Controlled access the core hands to each module. Modules talk to the network
    /// ONLY through this — they never touch ITransport, ISession, or globals directly.
    public interface INetContext
    {
        NetRole Role { get; }
        bool   IsHost   { get; }
        bool   IsClient { get; }
        PeerId LocalId  { get; }
        System.Collections.Generic.IReadOnlyList<Peer> Peers { get; }
        MessageRouter  Router  { get; }
        PlayerRegistry Players { get; }
        BepInEx.Logging.ManualLogSource Log { get; }

        void SendToHost(NetWriter w, SendMode mode = SendMode.Reliable);
        void SendTo(PeerId peer, NetWriter w, SendMode mode = SendMode.Reliable);
        void Broadcast(NetWriter w, SendMode mode = SendMode.Reliable);   // host → all clients
    }

    public enum NetRole { Offline, Host, Client }

    /// A self-contained synced concern (avatars now; economy, shelves, customers later).
    public interface INetworkModule
    {
        string Name { get; }
        void Init(INetContext ctx);          // register msg ids + Harmony patches here
        void OnSessionStart();               // we went online (host created / client connected)
        void OnPeerJoined(Peer peer);        // someone else connected
        void SendInitialState(Peer peer);    // HOST ONLY: push current state to a fresh peer
        void OnPeerLeft(Peer peer);          // someone disconnected
        void Tick(float dt);                 // per frame, main thread, only while online
        void OnSessionStop();                // we went offline / cleanup
    }

    /// Override only what you need. Most modules ignore most hooks.
    public abstract class NetworkModuleBase : INetworkModule
    {
        protected INetContext Ctx;
        public abstract string Name { get; }
        public virtual void Init(INetContext ctx) { Ctx = ctx; }
        public virtual void OnSessionStart() { }
        public virtual void OnPeerJoined(Peer peer) { }
        public virtual void SendInitialState(Peer peer) { }
        public virtual void OnPeerLeft(Peer peer) { }
        public virtual void Tick(float dt) { }
        public virtual void OnSessionStop() { }
    }
}
```

`ModuleHost` just owns `List<INetworkModule>`, calls `Init` on all of them once, and fans out the lifecycle hooks. Registering a module is one line in `Plugin.Awake` (or, later, reflection auto-discovery of every `INetworkModule` in the assembly — then even *that* line disappears).

```csharp
public sealed class ModuleHost
{
    readonly System.Collections.Generic.List<INetworkModule> _modules = new();
    public void Add(INetworkModule m) => _modules.Add(m);
    public void InitAll(INetContext ctx) { foreach (var m in _modules) m.Init(ctx); }
    public void SessionStart() { foreach (var m in _modules) m.OnSessionStart(); }
    public void PeerJoined(Peer p) { foreach (var m in _modules) m.OnPeerJoined(p); }
    public void Tick(float dt) { foreach (var m in _modules) m.Tick(dt); }
    public void PeerLeft(Peer p) { foreach (var m in _modules) m.OnPeerLeft(p); }
    public void SessionStop() { foreach (var m in _modules) m.OnSessionStop(); }
}
```

### 3.7 Host authority, encoded once

`NetRole` (above) plus this rule, applied identically by every module:

> **Host simulates the world. A client is authoritative only over its *own* avatar. Clients send *intents*; the host validates, mutates world state, and broadcasts the result.**

For avatars, "intent" and "state" happen to be the same thing (a position) and the owner is the sender, so it's the simplest case. For economy/customers the host ignores client-side mutation and only trusts its own simulation (§6). The helpers are just `ctx.IsHost` / `ctx.IsClient` — authority is a *convention the modules follow*, not a heavy framework, which is the right amount of structure for 2–4 friends.

### 3.8 Player registry — peers ↔ avatars (+ interpolation)

```csharp
namespace MegastoreCoop.Net.Players
{
    public sealed class NetPlayer
    {
        public PeerId Id;
        public string Name;
        public bool   IsLocal;
        public UnityEngine.GameObject Avatar;   // null for the local player
        // small interpolation buffer (see RemoteAvatar in §5c)
        public void PushSample(UnityEngine.Vector3 pos, float yaw, float sentTime);
    }

    public sealed class PlayerRegistry
    {
        public NetPlayer Local { get; }
        public System.Collections.Generic.IEnumerable<NetPlayer> Remotes { get; }
        public bool TryGet(PeerId id, out NetPlayer p);
        public NetPlayer GetOrCreate(PeerId id, string name);  // spawns avatar lazily
        public void Remove(PeerId id);                         // destroys avatar
    }
}
```

`PlayerRegistry` earns its place immediately (avatars) and is reused by *every* future per-player concern: who is carrying which box, whose money action this is, who scanned an item. It is the natural home for "spawn/despawn a remote body."

### 3.9 The orchestrator — `NetManager`

`NetManager` is the only stateful core object. It owns `ITransport`, `ISession`, `MessageRouter`, `ModuleHost`, `PlayerRegistry`, and the `INetContext` implementation. Responsibilities, all small:

- subscribe to `ISession` events → set `NetRole`, drive `ModuleHost` lifecycle, manage `PlayerRegistry`;
- `Pump()` each frame: `transport.Poll()`, then drain `TryReceive` → build `NetReader` → `Router.Dispatch`, then `ModuleHost.Tick(dt)`;
- `Send*` helpers: prepend nothing (the `NetWriter` already wrote `msgId`), call `transport.Send`.

That's the whole core. Everything else is a module.

---

## 4. Module boundaries, folder/namespace structure, and how the scaffold refactors

### 4.1 Target layout

Namespaces mirror folders; root is `MegastoreCoop`. Each leaf is small and single-purpose.

```
src/
├─ Plugin.cs                         MegastoreCoop          BepInEx entry; builds NetManager, registers modules, F7/F8, pump
├─ Net/
│  ├─ Core/                          MegastoreCoop.Net.Core
│  │  ├─ PeerId.cs
│  │  ├─ ITransport.cs   SendMode
│  │  ├─ ISession.cs     Peer, SessionState
│  │  ├─ NetWriter.cs    NetReader, Protocol
│  │  ├─ MessageRouter.cs
│  │  ├─ INetworkModule.cs  NetworkModuleBase, INetContext, NetRole
│  │  ├─ ModuleHost.cs
│  │  └─ NetManager.cs            ← orchestrator + INetContext impl
│  ├─ Transport/
│  │  ├─ SteamP2PTransport.cs     ← only packet-level Steamworks code
│  │  └─ (later) SteamSocketsTransport.cs
│  ├─ Session/
│  │  └─ SteamLobby.cs            ← only lobby-level Steamworks code + callbacks
│  └─ Modules/
│     ├─ HandshakeModule.cs       core 0x0000–0x000F : version gate
│     ├─ Players/
│     │  ├─ PlayerRegistry.cs     NetPlayer
│     │  ├─ AvatarModule.cs       0x0010 : transform stream  ← THE MILESTONE
│     │  └─ PlayerTransformMsg ids live here (consts), not in a central enum
│     └─ (later) Economy/EconomyModule.cs   0x0020…   (see §6)
└─ Game/                            MegastoreCoop.Game        ← the ONLY place that names Megastore types
   ├─ GameRefs.cs                  LocalPlayer = GameManager.Instance.character; scene-ready event
   ├─ RemoteAvatar.cs              the visible body component (interpolates)
   └─ Patches/
      ├─ SceneReadyPatch.cs        (optional) or just SceneManager.sceneLoaded in GameRefs
      └─ SaveGuardPatch.cs         disable client saving (early safety)
```

**Boundary rules (the contract that keeps it modular):**

1. `Net/Core/` references **nothing** below it except through `ITransport`/`ISession` interfaces. It never `using Steamworks` and never `using`s the game.
2. `Net/Transport/` and `Net/Session/` are the **only** folders that call Steamworks. Two files, two concerns.
3. `Net/Modules/**` reference `Net/Core` and `Game/` (for `GameRefs`/`RemoteAvatar`) but **not** each other and **not** Steam. Modules are siblings; they never call into one another (they communicate, if ever, by messages — but for the roadmap they don't need to).
4. `Game/` is the **only** folder that mentions `GameManager`, `PlayerMovement`, `EconomyManager`, etc. A game patch that changes is contained here.

### 4.2 How the current scaffold maps onto this (keep / split / replace)

The scaffold is a good *spike* — it proves the Steam pipe end-to-end — but it's a single static god-class (`SteamNetwork`) doing lobby + transport + dispatch + roles, with a hand-written `switch` in `OnPacket`. We refactor, keeping the proven Steam call patterns and throwing away only the structure.

| Scaffold today | Becomes | Keep / change | Why |
|---|---|---|---|
| `SteamNetwork.Send/Broadcast/Pump`, `_recvBuffer`, `AcceptP2PSessionWithUser` | `SteamP2PTransport : ITransport` | **Keep** the Steamworks calls; **move** behind the interface | Lets us swap to Sockets later with zero feature changes |
| `SteamNetwork` lobby half: `CreateLobby`, `JoinLobby`, the 5 callbacks, `RefreshPeers`, `HostId`/`IsHost` | `SteamLobby : ISession` | **Keep** the logic; **re-expose** as events | Separates "who's in the game" from "byte delivery" |
| `SteamNetwork.OnPacket`'s `switch (r.Type)` | `MessageRouter` + module handlers | **Replace** | The switch is exactly the core-edit-per-feature trap |
| `MsgType` enum in `NetProtocol.cs` | per-module `const ushort` ids + range doc | **Replace** | No central enum → no core edit when adding a system |
| `PacketWriter`/`PacketReader` | `NetWriter`/`NetReader` (+ versioning rule) | **Keep & rename**, add `ushort` id header | Already the right idea; just formalize it |
| `Plugin.cs` (F7/F8, per-frame `Pump`, Harmony bootstrap) | `Plugin.cs` (unchanged shape) but delegates to `NetManager` | **Keep**; thin it | Entry point stays tiny; logic moves into the core |
| handshake-in-`OnPacket` (`Handshake`/`HandshakeAck`) | `HandshakeModule` (adds the **version gate**) | **Promote** to a module | Handshake is itself "the first module," and now gates versions |
| `mc_version` lobby data (already set on create) | read by `HandshakeModule` | **Keep** | Scaffold already stamps it — we just enforce it |

**Net effect:** roughly the same number of lines, reorganized from one 220-line static class into ~10 small files behind interfaces, plus the module seam. Nothing the scaffold proved is lost; everything it conflated is separated.

`Plugin.cs` after refactor (shape):

```csharp
[BepInPlugin(Guid, Name, Version)]
public class Plugin : BaseUnityPlugin
{
    public const string Guid = "com.uipko.megastorecoop", Name = "Megastore Coop", Version = "0.1.0";
    internal static ManualLogSource Log;
    NetManager _net; Harmony _harmony;

    void Awake()
    {
        Log = Logger;
        _harmony = new Harmony(Guid); _harmony.PatchAll();   // patches live in Game/Patches

        _net = new NetManager(new SteamP2PTransport(), new SteamLobby(), Log);
        _net.Modules.Add(new HandshakeModule());             // core
        _net.Modules.Add(new AvatarModule());                // the milestone
        // _net.Modules.Add(new EconomyModule());            // ← future: ONE line, no core edits
        _net.Initialize();
        Log.LogInfo("F7 = host + invite · F8 = leave");
    }

    void Update()
    {
        var kb = Keyboard.current;
        if (kb != null) { if (kb.f7Key.wasPressedThisFrame) _net.StartHost();
                          if (kb.f8Key.wasPressedThisFrame) _net.Leave(); }
        _net.Pump(Time.deltaTime);
    }

    void OnDestroy() { _net?.Shutdown(); _harmony?.UnpatchSelf(); }
}
```

Notice the only place the feature set is declared is the three `Modules.Add(...)` lines — and even those can become reflection auto-discovery later.

---

## 5. Data-flow walkthroughs

### 5a. Host starts a session (press F7)

```
F7 ─► Plugin ─► NetManager.StartHost() ─► ISession.Host(4)
        │                                     │
        │                                     ▼  SteamMatchmaking.CreateLobby(FriendsOnly,4)
        │                            (Steam callback) LobbyCreated_t
        │                                     ▼
        │   ISession: set HostId=me, IsHost=true, SetLobbyData("mc_version", ModVersion),
        │             SetLobbyData("proto", Protocol.Version) ; fire Started
        │                                     ▼
        ├─ NetManager.Started: Role=Host; Players.GetOrCreate(me) as Local;
        │                      ModuleHost.SessionStart()  (AvatarModule begins ticking)
        ▼
   ISession.InviteOverlay() ─► SteamFriends.ActivateGameOverlayInviteDialog(lobby)
   (host picks friend; nothing else happens until the friend accepts)
```

Result: host is "online, alone," already broadcasting its own transform into the void (harmless), invite dialog open.

### 5b. Client joins + version-checked handshake

```
Friend clicks invite ─► (Steam callback) GameLobbyJoinRequested_t ─► ISession.JoinLobby
                                                       │
                                          (Steam callback) LobbyEnter_t
                                                       ▼
   Client ISession: HostId = GetLobbyOwner; IsHost=false; fire Started
   NetManager.Started (client): Role=Client; transport.OpenSession(HostId)
                                                       ▼
   HandshakeModule.OnSessionStart (client): SendToHost( HELLO {proto, modVer, mySteamId, name} , Reliable)
                                                       ▼  (Steam P2P)
   HOST receives HELLO ─► Router.Dispatch ─► HandshakeModule.OnHello(host side):
        if (proto != Protocol.Version || modVer != ModVersion):
              SendTo(client, REJECT {reason}, Reliable);  transport.CloseSession(client)   ── clean fail
        else: Players.GetOrCreate(client);
              SendTo(client, WELCOME {hostName}, Reliable);
              ModuleHost.PeerJoined(client);                     ◄─ host modules learn of the peer
              foreach module: module.SendInitialState(client)    ◄─ host pushes current world to newcomer
                                                       ▼
   CLIENT receives WELCOME ─► HandshakeModule marks Connected;
              ModuleHost.SessionStart()/PeerJoined(host) on client side
   CLIENT receives REJECT ─► log "version mismatch: host vX you vY"; NetManager.Leave()   ── clean fail
```

Two correctness points baked in here, both reused by every later module:

- **The version gate** is a single reliable exchange. Mismatched mods never proceed to send gameplay packets, so they can't corrupt each other. (The lobby already advertises `mc_version`, so a client can even *pre-check* before sending HELLO and show a friendly message.)
- **`SendInitialState`** is the late-join hook: when a third friend joins an in-progress game, the host tells them about the players (and later: current money, open boxes, customer positions) that already exist. The milestone uses it to spawn avatars for already-present peers.

### 5c. Per-frame avatar replication (the milestone in motion)

Topology decision: **star, with host relay.** Clients send their transform to the host; the host re-broadcasts everyone's transforms to all clients. *Why not full mesh (everyone→everyone)?* For 2 players they're identical; for 3–4, star keeps **one** consistent model that the host-authoritative economy/customer modules also use, at the cost of one extra hop (client→host→client) — negligible over Steam's relay. Mesh remains a possible *optimization* for the peer-owned transform stream only, addable later without touching the model.

```
                CLIENT (and host, for its own body)                         EVERY RECEIVER
   ┌──────────────────────────────────────────────┐        ┌────────────────────────────────────────┐
   │ AvatarModule.Tick(dt):                        │        │ AvatarModule.OnTransform(reader, sender):│
   │   if !GameRefs.TryGetLocalPlayer(out t) return│        │   who=reader.Peer(); pos; yaw            │
   │   accumulate dt; if < 1/15s return; reset      │        │   if who==LocalId: return  (ignore echo) │
   │   yaw = t.eulerAngles.y                         │        │   p = Players.GetOrCreate(who, name)     │
   │   w = NetWriter(0x0010).Peer(LocalId)           │        │   p.PushSample(pos, yaw, sentTime)       │
   │        .Vec3(t.position).Float(yaw)             │        │   if IsHost: Broadcast(same) to others    │ ← relay
   │   IsHost ? Broadcast(w,Unreliable)              │        └───────────────┬──────────────────────────┘
   │          : SendToHost(w,Unreliable)             │                        │ (creates if absent)
   └──────────────────────────────────────────────┘                        ▼
                                                            ┌────────────────────────────────────────┐
                                                            │ RemoteAvatar.Update()  (Game edge, MonoBehaviour)
                                                            │   renderTime = Time.time - 0.10f  (≈100ms behind)
                                                            │   sample buffer → lerp position, slerp yaw
                                                            │   → smooth capsule that walks like the friend
                                                            └────────────────────────────────────────┘
```

- **Rate & reliability:** ~15 Hz, **Unreliable**. Position is ephemeral — the newest packet supersedes a lost one, so reliable ordering would only add latency. Spawn/despawn/handshake/economy use **Reliable**.
- **Interpolation:** each `NetPlayer` keeps the last 2–3 samples; `RemoteAvatar` renders ~100 ms in the past and lerps/slerps between them. This turns 15 discrete packets/sec into smooth motion and absorbs jitter. Without it the avatar teleports 15×/sec.
- **No physics on remotes:** `RemoteAvatar` is a plain capsule (or cloned player mesh) with **no Rigidbody and no `PlayerMovement`** — we set its transform directly. This is why confirming the player is Rigidbody-driven mattered: we must not duplicate that component on the copy or the two would fight.
- **Spawn/despawn:** `GetOrCreate` instantiates the capsule the first time a peer's transform (or join) is seen; `OnPeerLeft`/`Remove` destroys it. Clean join and clean leave fall out of the registry.

---

## 6. Worked extension example — a future "shared money" module (the modularity proof)

> **ERRATA — IMPLEMENTED (v0.2.0, EconomyModule).** This section is no longer hypothetical: shared money ships as `Net/Modules/Economy/EconomyModule.cs` (+ `IEconomyBridge`), with the game edge in `Game/Economy/` (`EconomyBridge`, `MoneyPatches`). It confirmed the modularity claim — **zero edits to Net/Core, the transport, or AvatarModule; one line added to `Plugin.Awake`.** Two refinements to the sketch below, both verified against `Assembly-CSharp` and proven in the loopback harness (`TestEconomySync`):
> 1. **Wired through a seam, not raw statics.** The module depends on `IEconomyBridge` (mirroring AvatarModule's `LocalPlayerSampler`/`IAvatarBody`), so the whole money flow runs in the harness with no game. `MoneyPatches` stays thin: the prefix forwards a client intent and skips the local change; the postfix tells the host module to broadcast. Broadcasting lives on the host postfix alone (one funnel for host-local actions *and* applied client intents), so `OnIntent` never double-broadcasts.
> 2. **`SetDisplayedBalance` was the wrong idea — there is no manual UI poke.** Verified the only public mutators are `AddSoftCurrency(float)` / `RemoveSoftCurrency(float)` (no `SoftCurrency` setter), and the HUD `SoftCurrencyDisplay.UpdateMoney` subscribes to `EconomyEvents.ADD_SOFT_CURRENCY` / `REMOVE_SOFT_CURRENCY`. So rather than reflect on the private `softCurrency` field and hunt for a UI refresh, the client **mirrors by replaying the real Add/Remove** for `(hostBalance − localBalance)` under a re-entrancy guard — the on-screen number and its green/red +/- highlight update exactly as in single-player, for free. Money is sent **Reliable** (it is not ephemeral like a transform sample).

> **ERRATA — IMPLEMENTED (v0.5.0, TimeModule): the SECOND value-sync (day/time).** Day/time ships as `Net/Modules/DayCycle/TimeModule.cs` (+ `ITimeBridge`) with the game edge in `Game/DayCycle/` (`TimeBridge`, `TimePatches`). *(Folder/namespace is `DayCycle`, not `Time` — a `MegastoreCoop.*.Time` namespace shadows `UnityEngine.Time` and breaks every Game-edge file; the types keep their `Time*` names.)* Same modularity result as money — **zero edits to Net/Core, the transport, or any other module; one `Modules.Add` line.** Two ways it differs from money, both instructive for the coming `SyncedValue<T>` extraction (roadmap step 2): **(a) the host needs no Harmony hook** — `TimeManager`'s clock (`CurrentDay`, `CurrentMin = quarters/10`) is a *pollable value*, so `TimeModule.Tick` just diffs it each frame and broadcasts on change; money had to hook the mutator calls because money changes are discrete events, not a readable level. **(b) there is no client intent** — time is purely host-simulated, so a client is a *pure consumer*: its own clock driver (`TimeManager.DayRoutine`, a coroutine) is replaced with an empty one on clients via a Harmony prefix, and it only moves its clock when a host `TimeState` arrives. Apply mirrors the money lesson exactly: set the private fields, then **reuse the game's own `RepaintDay`/`RepaintHourText`/`RepaintSun`** so the HUD/lighting update like single-player (don't poke fields and hunt for a refresh). ⇒ The reusable helper to extract is a host-side `pollable value → diff → broadcast` + client-side `apply` pair; money is the *event-driven* variant of the same shape.

This is the test of the whole design: **can I add shared money without editing a single core or game-edge file already written?** Here is exactly how, end to end. (This is illustrative for *later* — not part of the milestone — but it's the reason the seams exist.)

**New files only** — `Net/Modules/Economy/EconomyModule.cs` and `Net/Modules/Economy/MoneyPatches.cs`. Plus **one** `Modules.Add(new EconomyModule())` line in `Plugin.Awake`. Nothing else changes.

```csharp
namespace MegastoreCoop.Net.Modules.Economy
{
    public sealed class EconomyModule : NetworkModuleBase
    {
        // This module OWNS the 0x0020–0x002F range. The constants live HERE, not in the core.
        const ushort MSG_MONEY_INTENT = 0x0020;   // client → host: "I want to change money by delta"
        const ushort MSG_MONEY_STATE  = 0x0021;   // host → all:   "authoritative balance is X"
        public override string Name => "Economy";

        public override void Init(INetContext ctx)
        {
            base.Init(ctx);
            ctx.Router.Register(MSG_MONEY_INTENT, OnIntent);     // ① claim ids on the shared router
            ctx.Router.Register(MSG_MONEY_STATE,  OnState);
            MoneyPatches.Bind(this);                              // ② its own Harmony patches (own category)
        }

        // ③ HOST late-join hook: a new peer needs the current balance immediately.
        public override void SendInitialState(Peer peer)
        {
            if (!Ctx.IsHost) return;
            Ctx.SendTo(peer, new NetWriter(MSG_MONEY_STATE).Float(EconomyManager.Instance.SoftCurrency));
        }

        // Called by the patch on a CLIENT instead of mutating locally.
        public void RequestDelta(float delta)
            => Ctx.SendToHost(new NetWriter(MSG_MONEY_INTENT).Float(delta));

        void OnIntent(NetReader r, Peer sender)                  // host side
        {
            if (!Ctx.IsHost) return;                             // authority lives on host only
            float delta = r.Float();
            MoneyPatches.ApplyAuthoritative(delta);              // run the REAL game method (host)
            Ctx.Broadcast(new NetWriter(MSG_MONEY_STATE).Float(EconomyManager.Instance.SoftCurrency));
        }

        void OnState(NetReader r, Peer sender)                   // every client side
        {
            float value = r.Float();
            MoneyPatches.SetDisplayedBalance(value);             // mirror host's number + refresh UI
        }
    }
}
```

```csharp
// MoneyPatches.cs — the GAME EDGE for this feature, isolated like all game knowledge.
namespace MegastoreCoop.Net.Modules.Economy
{
    [HarmonyPatch(typeof(EconomyManager))]
    static class MoneyPatches
    {
        static EconomyModule _mod;
        public static void Bind(EconomyModule m) => _mod = m;

        // On a CLIENT, intercept money changes → send intent, skip local mutation.
        [HarmonyPrefix, HarmonyPatch(nameof(EconomyManager.AddSoftCurrency))]
        static bool AddPrefix(float amount)
        {
            if (NetManager.Active && NetManager.Active.IsClient && !_applyingRemote)
            { _mod.RequestDelta(+amount); return false; }   // false = don't run original on client
            return true;                                     // host & offline run normally
        }
        // (RemovePrefix mirrors this with -amount.)

        static bool _applyingRemote;
        public static void ApplyAuthoritative(float delta)   // host runs the real logic
        { _applyingRemote = true; try { if (delta >= 0) EconomyManager.Instance.AddSoftCurrency(delta);
                                        else EconomyManager.Instance.RemoveSoftCurrency(-delta); }
          finally { _applyingRemote = false; } }
        public static void SetDisplayedBalance(float value) { /* set softCurrency + fire UI refresh */ }
    }
}
```

**Walk the flow:** a client sells an item → game calls `EconomyManager.AddSoftCurrency` → our prefix sees `IsClient`, fires `MSG_MONEY_INTENT` to the host and returns `false` (the client's number doesn't move yet) → host receives the intent, runs the *real* economy logic (authoritative), reads the new balance, `Broadcast`s `MSG_MONEY_STATE` → every client (and the host) sets the displayed balance. Bank loans, daily costs, anything that touches money funnels through the same host gate, killing the "infinite money on client" class of bug SuperMP hit.

**Why this proves modularity — what it touched and what it didn't:**

| Did it edit…? | No, it reused via the seam |
|---|---|
| `NetManager` / `MessageRouter`? | No — it called `ctx.Router.Register` and `ctx.Send*` |
| `ITransport` / `SteamP2PTransport`? | No — transport is oblivious to "money" |
| `AvatarModule` or `PlayerRegistry`? | No — modules are siblings; it only used `sender`/`IsHost` |
| The central message enum? | There is none — it declared its own ids in its own file |
| The handshake/version code? | No — it inherited the gate for free |

It *reused*: the authority rule (§3.7), serialization (§3.4), the router (§3.5), the lifecycle + `SendInitialState` late-join hook (§3.6), and the `Active`/`IsHost` flags. The same shape works for the day cycle (`TimeManager`), shelves (`StockManager`/`BoxManager`), checkout (`CheckoutManager`), and customers (`CustomerManager` + the already-identified `CharacterMovement` NPC mover) — each a new folder under `Net/Modules/`.

---

## 7. Risk & unknowns register

Each row: the risk, why it bites, and the concrete mitigation. The first block is "must confirm in the decompiled game" (mostly resolved already, with the residual check named); the second is netcode pitfalls.

### 7.1 Game-integration unknowns (confirm in Rider's inline decompiler)

| # | Unknown / risk | Status from my DLL inspection | Mitigation / what to check |
|---|---|---|---|
| G1 | **Which transform is "the player"?** | Resolved: `GameManager.Instance.character` (GameObject). | `GameRefs.LocalPlayer => GameManager.Instance.character.transform`. In Rider, confirm whether `character`'s own transform is the body root or whether the visible mesh is a child with an offset; if offset, read the child for rendering but the root for position. 30-second check. |
| G2 | **When does the player exist?** | Resolved in principle: scene-driven; `LoadScreen.LoadGameScene`; `SceneManager.sceneLoaded` is used. | `GameRefs` subscribes to `SceneManager.sceneLoaded` **and** polls `GameManager.Instance?.character != null` each frame until true, then raises `LocalPlayerReady`. Never assume it exists at `Awake`. Confirm the gameplay scene's name in Rider if you want name-based gating (optional — null-poll works without it). |
| G3 | **Is `PlayerMovement` on `character` or a child?** | Likely on `character` (Rigidbody controller). | `Ctrl+Click` `character` usage in Rider; confirm `GetComponentInChildren<PlayerMovement>()`. Only matters if you later sync sprint/jump *state*; for transform sync it's irrelevant. |
| G4 | **What body do we clone for a remote avatar?** | Open (cosmetic). | Milestone: instantiate `GameObject.CreatePrimitive(PrimitiveType.Capsule)`, strip its collider, no Rigidbody — zero dependencies, guaranteed to work. Enhancement: find the player's visual mesh child under `character` and `Instantiate` just that (no scripts). Pick the capsule first; prettify later. |
| G5 | **Singleton timing / null `Instance`.** | `SingletonBehaviour<T>.Instance` set in `Awake`; null before. | All access via `GameRefs` with null guards; modules `Tick` only while online and bail if `TryGetLocalPlayer` is false. Never cache `Instance` across scene loads. |
| G6 | **Save corruption from two machines.** | SuperMP disables client saving; game has `SAVE_VERSION_KEY`, `GetSaveVersion`. | `SaveGuardPatch` (Harmony) **early**: on a client, no-op the save call(s). Implement in Phase 0/1 *before* multi-machine tests so a test never overwrites your real save. Confirm the save method name (look around `DataManager`/`GameManager.GetSaveVersion`) in Rider. |
| G7 | **Main-thread safety.** | Unity APIs must run on the main thread. | All packet handling happens inside `Pump()` called from `Plugin.Update` → already main thread. Don't add background threads for receive. |

### 7.2 Netcode pitfalls

| # | Pitfall | Why it bites | Mitigation |
|---|---|---|---|
| N1 | **Ownership confusion** (who is authoritative over what). | The classic source of "rubber-banding" and dupe bugs. | One rule (§3.7): client owns *its own* avatar; host owns the world. Encoded as `IsHost`/`IsClient` checks in each module. Avatars are peer-owned (sender is authority); economy/NPCs are host-owned. |
| N2 | **Tick rate too high/low.** | Too high = bandwidth/jitter; too low = laggy avatars. | 15 Hz transform stream, **configurable** via BepInEx config. Unreliable. Re-evaluate only if it looks bad on a real 2-PC test. |
| N3 | **No interpolation → teleporting avatars.** | 15 discrete updates/sec looks like stutter. | `RemoteAvatar` buffers 2–3 samples and renders ~100 ms behind with lerp/slerp (§5c). This is the single most important "feel" detail of the milestone. |
| N4 | **Packet size / MTU.** | Legacy P2P *unreliable* packets should stay small (~1200 B before fragmentation issues); large unreliable can drop. | Transform packets are ~30 bytes — fine. Anything large (initial state, future shelf dumps) uses **Reliable**, which Steam fragments/reassembles for you. Keep the 8 KB receive buffer; reject oversized unknown packets (scaffold already guards). |
| N5 | **NAT / connectivity.** | Direct P2P can fail behind strict NATs. | Steam's P2P **automatically falls back to Valve relay** when direct fails — no code needed. Ensure both sides `AcceptP2PSessionWithUser` (handle `P2PSessionRequest_t` both ways). Log `ConnectionFailed`. |
| N6 | **Rigidbody fight on remote bodies.** | Cloning the player would duplicate `PlayerMovement`+Rigidbody and physics would shove the copy around. | `RemoteAvatar` has **no** Rigidbody/`PlayerMovement`; transform is set directly (kinematic). Confirmed necessary because the player *is* Rigidbody-driven (G3). |
| N7 | **Steam callback GC.** | If `Callback<T>` objects are collected, lobby events silently stop firing. | Hold them as fields in `SteamLobby` (scaffold already does). Don't make them locals. |
| N8 | **Version mismatch between friends.** | Different mod builds → desync/crashes. | Handshake gate (§5b) + lobby `mc_version`. Reject cleanly with a readable log line. |
| N9 | **Late join misses existing state.** | A 3rd joiner wouldn't see players/objects already there. | `SendInitialState(peer)` on the host pushes current state on join (§3.6). Milestone uses it for existing avatars; future modules for money/boxes/etc. |
| N10 | **Echo of your own broadcasts** (host relay). | Host re-broadcasts all transforms incl. the sender's → an avatar of yourself, or feedback. | Handlers drop `who == LocalId` (§5c). Host relays to *other* clients only. |
| N11 | **Reload/teardown leaves dangling sessions or Harmony patches.** | ScriptEngine live-reload + Harmony/network state don't mix. | `OnSessionStop`/`Teardown` close P2P sessions, unregister router ids, destroy avatars; `UnpatchSelf` on `OnDestroy`. Restart the game when changing patches (don't rely on F6 reload for patch/network code). |

---

## 8. Incremental task plan to the milestone

Small, independently testable steps. Each has a concrete pass/fail check. The ordering builds confidence bottom-up: *plugin loads → two peers handshake → see each other move*. Steps 1–3 you can verify **solo on one machine**; steps 6–9 need two machines (or two Steam accounts). Where possible, an offline test (loopback / unit) precedes the networked test.

**Step 0 — Toolchain & scaffold sanity.** Install the .NET SDK, Tobey's BepInEx pack into the game folder, launch once from Steam to generate `BepInEx/`. Build the scaffold in Rider.
- *Test:* `BepInEx/LogOutput.log` shows `Megastore Coop v0.1.0 loaded.` and `F7 = host…`. ✅ environment works.

**Step 1 — Refactor scaffold into layers (no behavior change).** Introduce `PeerId`, `ITransport`+`SteamP2PTransport`, `ISession`+`SteamLobby`, `NetWriter`/`NetReader`, `MessageRouter`, `INetContext`/`NetManager`, `ModuleHost`. Move the scaffold's Steam calls into the two edge files. No modules yet except an empty handshake.
- *Test (offline, unit):* a tiny loopback test — `new NetReader(new NetWriter(0x0010).Vec3(v).ToArray(), len)` round-trips `v` exactly. *Test (networked):* F7 still opens the invite dialog; F8 leaves; logs identical to before. ✅ refactor is behavior-preserving.

**Step 2 — HandshakeModule + version gate.** Promote handshake to a module: client sends `HELLO{proto, modVer, name}`; host replies `WELCOME` or `REJECT{reason}`.
- *Test:* same-version build → both log `CONNECTED ✅`. Temporarily bump `Version` on one side → the other logs `version mismatch: host vX you vY` and leaves, **no gameplay packets exchanged**. ✅ clean fail.

**Step 3 — GameRefs + "local player ready".** Subscribe to `SceneManager.sceneLoaded`; poll `GameManager.Instance?.character`. Raise `LocalPlayerReady` once; expose `TryGetLocalPlayer(out Transform)`.
- *Test (solo):* log `local player found at (x,y,z)` exactly when you enter the store from the menu; before that, `TryGetLocalPlayer` returns false and logs nothing spammy. ✅ spawn-timing handled.

**Step 4 — SaveGuardPatch (safety, do this before any 2-machine test).** Harmony-patch the save path so a client never writes the save file.
- *Test:* host a session, join as client on a second account, play briefly, leave; the client machine's save file timestamp is unchanged. ✅ real saves protected.

**Step 5 — PlayerRegistry + RemoteAvatar spawn/despawn (no movement yet).** On `OnPeerJoined`, `GetOrCreate` a capsule at the store entrance; on `OnPeerLeft`, destroy it.
- *Test (2 machines):* when the friend joins, a capsule appears in the host's store (and vice-versa); on F8 it disappears. Position is wrong/static — that's expected here. ✅ lifecycle works.

**Step 6 — AvatarModule transform send + apply (snap, no interpolation).** Client sends `0x0010 {peer,pos,yaw}` at 15 Hz unreliable; host relays; receivers snap the capsule to the latest sample.
- *Test (2 machines):* the capsule jumps to and tracks the friend's real position as they walk — jittery but clearly *them*. ✅ data path proven.

**Step 7 — Interpolation.** `RemoteAvatar` buffers samples, renders ~100 ms behind, lerps position + slerps yaw.
- *Test (2 machines):* the friend's avatar walks **smoothly**, no teleporting. **← THIS IS THE MILESTONE: two friends see each other moving smoothly around the same store, with clean join and leave.** ✅
- *Offer to schedule:* nothing recurring here, so no scheduled task.

**Step 8 — Late-join + polish.** Host `SendInitialState` spawns avatars for already-present peers; add a floating name label (`SteamFriends.GetFriendPersonaName`); move the host key/rate into BepInEx config.
- *Test:* with host + client A connected and moving, client B joins → B immediately sees both existing avatars in the right places, names shown. ✅ robust milestone.

**Step 9 — Stabilize.** Verify clean teardown (F8 on either side destroys avatars and closes P2P with no errors), reconnect works, and a dropped friend (close game) triggers `OnPeerLeft` via `LobbyChatUpdate`.
- *Test:* host→leave→re-host→re-invite works repeatedly without a game restart. ✅

After Step 9 the foundation is done and the first future module (Economy, §6) is the natural next phase — added without reopening any of the above.

---

## 9. Testing strategy

Three independent levels, cheapest first — you should rarely need a 2-machine test to catch a serialization bug.

**1. Offline unit tests (no Steam, no game) — for serialization & logic.**
Your wire format is pure C#. Test it in isolation: write a message, read it back, assert equality (Vec3 round-trips to the bit; string lengths; msgId). Catch field-order mistakes here, not at 2 AM on two PCs. Run these as a tiny console project referencing the same `Net/Core` files, or as plain assertions behind a debug hotkey.

**2. In-process loopback transport — for the whole stack minus Steam.**
Write a `LoopbackTransport : ITransport` that delivers a `Send` straight back into its own receive queue (or to a paired instance in the same process). Because *everything above `ITransport` is Steam-agnostic*, you can spin up a fake "host" and "client" `NetManager` in one running game, exercise the router, modules, `PlayerRegistry`, and even spawn a `RemoteAvatar` of yourself — all solo, no second machine. This is the biggest payoff of the transport abstraction: most netcode logic becomes testable without networking at all.

**3. Two-machine / two-account testing — for the real thing.**
Steam runs one instance per account, so you need two: ideally you + your gf on two PCs (your actual use case), or a second Steam account on a laptop for solo iteration. The loop: build in Rider (auto-copies the DLL to `BepInEx/plugins`) → launch **through Steam** on both → F7 on one, accept the overlay invite on the other → read both `LogOutput.log`s. The game boots fast, so build→relaunch is workable; logging (not the debugger) is your primary instrument, since a retail Mono player isn't a dev build.

**The Spacewar (app 480) technique — for P2P experiments without your appid.**
Steam ships a public test appid, **480 ("Spacewar")**, that anyone can use for lobbies + P2P. If you want to prototype the transport/lobby code in a *throwaway standalone* project (outside Megastore), drop a `steam_appid.txt` containing `480` next to that test exe and Steamworks will let two clients lobby and exchange P2P packets. *Caveat:* it's shared by the world, so use unique lobby metadata to find your own. For testing **inside Megastore**, just use the game's real appid (3819640) — the game already inits Steam; 480 is only for isolated harnesses where you don't have an appid of your own.

**What "done" looks like (acceptance):** on two machines, two friends host/join via the Steam overlay, a version-checked handshake establishes, and each sees the other's avatar **moving smoothly** around the same store, with clean join (avatar appears) and clean leave (avatar disappears, no errors).

---

## 10. Intentionally deferred (and why it's cheap to add later)

Each of these is deliberately **not** built now. For each I name the seam that makes it a later add-on rather than a rewrite — this is how I avoid both tunnel vision and over-engineering.

| Deferred | Why defer now | The seam that makes it cheap later |
|---|---|---|
| **`SteamNetworkingSockets` transport** | Legacy P2P is simpler and enough for 2–4 friends. | Write `SteamSocketsTransport : ITransport`; swap one constructor arg in `Plugin`. Zero feature changes. |
| **Generic replication framework** (Mirror-style `NetworkObject`/`SyncVar`, auto-diffing) | This is *the* over-engineering trap. The module pattern + hand-serialization covers the entire named roadmap without it. | If module count ever explodes, a `SyncVar` helper can be built *on top of* `NetWriter`/router without changing the core. Revisit only on evidence. |
| **Shared money / day / boxes / checkout / customers** | Out of milestone scope. | Each is a new folder under `Net/Modules/` implementing `INetworkModule`, claiming its id range, adding its own patches — exactly §6. The NPC ones reuse the already-identified `CharacterMovement` mover. |
| **Client-side prediction & reconciliation, lag compensation** | Needed for competitive/fast games; a co-op store with 2–4 friends doesn't feel it. | Lives entirely inside `AvatarModule`/`RemoteAvatar` (and per-module). Core untouched. |
| **Area-of-interest / interest management** | One small store, few players — everyone sees everything cheaply. | A filter at the `Broadcast` step in `NetManager`/modules; additive. |
| **Delta/snapshot compression, bit-packing** | At ~30 B × 15 Hz × few players, bandwidth is a non-issue. | `NetWriter` can grow quantized writers (e.g. half-floats) behind the same API; messages opt in. |
| **Animation & audio sync** | SuperMP shipped without animations; sounds desync badly. | Animation = extend `PlayerTransformMsg` with a few floats (append-only, §3.4). Audio = play locally off synced state, never networked. |
| **Physics ownership transfer** (thrown/carried boxes) | Hardest, error-prone (SuperMP's "floating boxes"). | Belongs to a future Boxes module; the authority rule (§3.7) + `PlayerRegistry` ("who carries what") already exist to express it. |
| **Full save-state transfer / world snapshot on join** | Milestone late-join only needs player list. | `SendInitialState(peer)` already exists; future modules fill in their slice (money, stock, customers). |
| **Reflection auto-discovery of modules** | Three explicit `Modules.Add` lines are clearer while there are three. | Swap the explicit adds for a scan of `INetworkModule` implementers; the module contract doesn't change. |
| **Dedicated server / >4 players / matchmaking beyond friends** | Not the use case. | Star topology + `ISession` already assume a single host authority; raising `maxMembers` and relaxing lobby type is incremental. |

---

## Assumptions & the few genuinely-blocking questions

**Assumptions I proceeded on** (all low-risk; stated so they're visible): the deliverable is a written architecture/plan (no code committed yet); the milestone is exactly the avatar sync described; "Balance" maps to `EconomyManager.softCurrency`; you'll keep the source project separate from the Steam install per PLAN.md §6; and a primitive-capsule remote body is acceptable for the milestone (mesh-clone is a later prettify).

**Nothing here is blocking** — you can start at Step 0 today. The only items worth confirming in Rider as you reach the relevant step (none gate the design):

1. **G1/G3:** confirm `GameManager.Instance.character`'s transform is the body root (vs. a child mesh offset) and where `PlayerMovement` sits — a 1-minute `Ctrl+Click` when you write `GameRefs` (Step 3).
2. **G6:** confirm the exact save method name to no-op for clients (look around `DataManager`/`GameManager.GetSaveVersion`) before the first 2-machine test (Step 4).
3. **G2 (optional):** the gameplay scene's name, only if you prefer name-based readiness over the null-poll (which works regardless).

Everything else is resolved against the decompiled assembly and captured above.




