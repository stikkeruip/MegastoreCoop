using System;
using System.Collections.Generic;
using BepInEx.Logging;
using MegastoreCoop.Net.Core;
using MegastoreCoop.Net.Modules;
using MegastoreCoop.Net.Players;
using UnityEngine;

namespace MegastoreCoop.Tests
{
    /// <summary>
    /// Plain console test runner — no framework, just asserts and an exit code.
    /// Run:  dotnet run --project tests        (from the MegastoreCoop folder)
    ///
    /// What it proves WITHOUT the game or Steam: serialization round-trips, router rules,
    /// a full host+client handshake across two NetManagers, registry bookkeeping, and
    /// that one crashing module can't take the others down.
    /// What it can NOT prove: the two Steam edge files (SteamLobby / SteamP2PTransport) —
    /// those still need the in-game F7/F8 check.
    /// </summary>
    internal static class Program
    {
        private static int _failed;
        private static readonly List<string> LogLines = new List<string>();

        private static int Main()
        {
            try { Console.OutputEncoding = System.Text.Encoding.UTF8; } catch { /* cosmetic */ }
            Console.WriteLine("=== MegastoreCoop loopback tests (no game, no Steam) ===");

            TestSerializationRoundTrip();
            TestRouterRules();
            TestHandshakeOverLoopback();
            TestVersionGate();
            TestAvatarStreaming();
            TestModuleIsolation();

            Console.WriteLine(_failed == 0
                ? "\nALL TESTS PASSED"
                : $"\n{_failed} TEST(S) FAILED");
            return _failed == 0 ? 0 : 1;
        }

        // ------------------------------------------------------------------ 1. wire format

        private static void TestSerializationRoundTrip()
        {
            Console.WriteLine("\n-- serialization round-trip --");

            var v = new Vector3(1.5f, -2.25f, 1000.125f);
            var q = new Quaternion(0.1f, 0.2f, 0.3f, 0.9f);

            var w = new NetWriter(0x0123)
                .Byte(7).Bool(true).Int(-42).UShort(65500).Float(3.14159f)
                .ULong(76561198000000001UL).Str("héllo wörld").Peer(new PeerId(42UL))
                .Vec3(v).Quat(q);
            var bytes = w.ToArray();

            var r = new NetReader(bytes, bytes.Length);
            Assert(r.MsgId == 0x0123, "msgId survives");
            Assert(r.Byte() == 7, "byte");
            Assert(r.Bool(), "bool");
            Assert(r.Int() == -42, "int");
            Assert(r.UShort() == 65500, "ushort");
            Assert(r.Float() == 3.14159f, "float (exact bits)");
            Assert(r.ULong() == 76561198000000001UL, "ulong (steamid sized)");
            Assert(r.Str() == "héllo wörld", "string incl. non-ASCII");
            Assert(r.Peer() == new PeerId(42UL), "PeerId");
            var v2 = r.Vec3();
            Assert(v2.x == v.x && v2.y == v.y && v2.z == v.z, "Vector3 (exact components)");
            var q2 = r.Quat();
            Assert(q2.x == q.x && q2.y == q.y && q2.z == q.z && q2.w == q.w, "Quaternion (exact components)");
        }

        // ------------------------------------------------------------------ 2. router rules

        private static void TestRouterRules()
        {
            Console.WriteLine("\n-- message router rules --");

            var router = new MessageRouter();
            router.Register(0x0001, (r, s) => { });

            bool threw = false;
            try { router.Register(0x0001, (r, s) => { }); }
            catch (InvalidOperationException) { threw = true; }
            Assert(threw, "duplicate msgId registration throws (fail loud, fail early)");

            var unknown = new NetWriter(0x0BBB).ToArray();
            bool handled = router.Dispatch(new NetReader(unknown, unknown.Length),
                                           new Peer { Id = new PeerId(1), Name = "x" });
            Assert(!handled, "unknown msgId reports unhandled");
        }

        // ------------------------------------------------------------------ 3. the real one:
        // a full host + client handshake across two NetManagers in one process.

        private static void TestHandshakeOverLoopback()
        {
            Console.WriteLine("\n-- host+client handshake over loopback --");
            lock (LogLines) LogLines.Clear();

            var hub = new LoopbackHub();
            var hostId = new PeerId(1111UL);
            var clientId = new PeerId(2222UL);

            var hostSession = new LoopbackSession(hostId, "HostPlayer");
            var hostNet = new NetManager(hub.CreateEndpoint(hostId), hostSession, MakeLog("HOST"));
            hostNet.Modules.Add(new HandshakeModule());
            hostNet.Initialize();

            var clientSession = new LoopbackSession(clientId, "ClientPlayer");
            var clientNet = new NetManager(hub.CreateEndpoint(clientId), clientSession, MakeLog("CLIENT"));
            clientNet.Modules.Add(new HandshakeModule());
            clientNet.Initialize();

            // Host presses F7 (so to speak).
            hostSession.Host();
            Assert(hostNet.IsHost, "host takes the Host role");
            Assert(hostSession.GetLobbyData("mc_version") == Protocol.ModVersion,
                   "host stamps mc_version on the lobby");

            // Client accepts the invite → goes online → HandshakeModule fires HELLO at the host.
            clientSession.SimulateEnterAsClient(hostId, "HostPlayer");
            Assert(clientNet.IsClient, "client takes the Client role");

            // Host pumps BEFORE the lobby tells it about the member — deliberately, to prove
            // the 'packet races ahead of membership' case is survivable (transient peer).
            hostNet.Pump(0.016f);
            Assert(LogContains("Handshake from"), "host received HELLO and logged it");

            // Now the lobby membership update lands on the host.
            hostSession.SimulatePeerJoined(clientId, "ClientPlayer");
            Assert(hostNet.Players.Count == 2, "host registry has host+client");

            // Client pumps and receives the ACK.
            clientNet.Pump(0.016f);
            Assert(LogContains("CONNECTED"), "client received WELCOME — full round trip");

            // Clean leave: host sees the client go; client tears down entirely.
            hostSession.SimulatePeerLeft(clientId);
            Assert(hostNet.Players.Count == 1, "host registry drops the leaver");

            clientSession.Leave();
            Assert(!clientNet.IsOnline, "client back to Offline");
            Assert(clientNet.Players.Count == 0, "client registry cleared on session stop");
        }

        // ------------------------------------------------------------------ 3b. the version gate:
        // a client built from different code must be refused BEFORE any gameplay packets,
        // and must exit the session cleanly on its own.

        private static void TestVersionGate()
        {
            Console.WriteLine("\n-- version gate rejects a mismatched client --");
            lock (LogLines) LogLines.Clear();

            var hub = new LoopbackHub();
            var hostId = new PeerId(1111UL);
            var clientId = new PeerId(2222UL);

            var hostSession = new LoopbackSession(hostId, "HostPlayer");
            var hostNet = new NetManager(hub.CreateEndpoint(hostId), hostSession, MakeLog("HOST"));
            hostNet.Modules.Add(new HandshakeModule());
            hostNet.Initialize();

            // The client pretends to be an older build (the test seam in HandshakeModule).
            var clientSession = new LoopbackSession(clientId, "ClientPlayer");
            var clientNet = new NetManager(hub.CreateEndpoint(clientId), clientSession, MakeLog("CLIENT"));
            clientNet.Modules.Add(new HandshakeModule { ModVersionOverride = "0.0.9-old" });
            clientNet.Initialize();

            hostSession.Host();
            clientSession.SimulateEnterAsClient(hostId, "HostPlayer");   // → HELLO with wrong version

            hostNet.Pump(0.016f);                                        // host sees HELLO → REJECT
            Assert(LogContains("REJECTED"), "host refused the mismatched client");
            Assert(hostNet.Players.Count == 1, "host registry never admitted the client");

            clientNet.Pump(0.016f);                                      // client sees REJECT → leaves
            Assert(LogContains("Join refused"), "client logged the human-readable reason");
            Assert(!clientNet.IsOnline, "client exited the session cleanly");
            Assert(!LogContains("CONNECTED"), "no false CONNECTED on either side");
        }

        // ------------------------------------------------------------------ 3c. THE MILESTONE PIPELINE:
        // avatar transforms streaming host⇄client, bodies spawning/updating/despawning —
        // the exact module the game runs, with fake players and recorder bodies.

        private sealed class RecorderBody : IAvatarBody
        {
            public readonly List<(Vector3 pos, float yaw)> Samples = new List<(Vector3, float)>();
            public bool Destroyed;
            public void PushSample(Vector3 position, float yaw) => Samples.Add((position, yaw));
            public void Destroy() => Destroyed = true;
        }

        private static void TestAvatarStreaming()
        {
            Console.WriteLine("\n-- avatar transform streaming host<->client --");
            lock (LogLines) LogLines.Clear();

            var hub = new LoopbackHub();
            var hostId = new PeerId(1111UL);
            var clientId = new PeerId(2222UL);

            var hostBodies = new Dictionary<ulong, RecorderBody>();    // bodies the HOST spawned
            var clientBodies = new Dictionary<ulong, RecorderBody>();  // bodies the CLIENT spawned

            // The client "walks" east one unit per sample; the host stands still at (5,0,5).
            float clientX = 0f;
            LocalPlayerSampler clientSampler = (out Vector3 p, out float y) =>
            { clientX += 1f; p = new Vector3(clientX, 0f, 0f); y = 90f; return true; };
            LocalPlayerSampler hostSampler = (out Vector3 p, out float y) =>
            { p = new Vector3(5f, 0f, 5f); y = 180f; return true; };

            var hostSession = new LoopbackSession(hostId, "HostPlayer");
            var hostNet = new NetManager(hub.CreateEndpoint(hostId), hostSession, MakeLog("HOST"));
            hostNet.Modules.Add(new AvatarModule(hostSampler,
                p => { var r = new RecorderBody(); hostBodies[p.Id.Value] = r; return r; }));
            hostNet.Initialize();

            var clientSession = new LoopbackSession(clientId, "ClientPlayer");
            var clientNet = new NetManager(hub.CreateEndpoint(clientId), clientSession, MakeLog("CLIENT"));
            clientNet.Modules.Add(new AvatarModule(clientSampler,
                p => { var r = new RecorderBody(); clientBodies[p.Id.Value] = r; return r; }));
            clientNet.Initialize();

            hostSession.Host();
            clientSession.SimulateEnterAsClient(hostId, "HostPlayer");
            hostSession.SimulatePeerJoined(clientId, "ClientPlayer");

            // Six "frames" at dt=0.1s — larger than the 1/15s send interval, so every
            // frame sends, and each side drains what the other sent the frame before.
            for (int i = 0; i < 6; i++) { clientNet.Pump(0.1f); hostNet.Pump(0.1f); }

            hostBodies.TryGetValue(clientId.Value, out var hostView);
            Assert(hostView != null && hostView.Samples.Count >= 3,
                   "host spawned a body for the client and received samples");

            bool increasing = hostView != null && hostView.Samples.Count >= 2;
            if (hostView != null)
                for (int i = 1; i < hostView.Samples.Count; i++)
                    if (hostView.Samples[i].pos.x <= hostView.Samples[i - 1].pos.x) { increasing = false; break; }
            Assert(increasing, "client samples advance (x strictly increasing — the walk arrived in order)");

            clientBodies.TryGetValue(hostId.Value, out var clientView);
            Assert(clientView != null && clientView.Samples.Count >= 3,
                   "client spawned a body for the host and received samples");
            Assert(clientView != null && clientView.Samples[0].pos == new Vector3(5f, 0f, 5f)
                                      && clientView.Samples[0].yaw == 180f,
                   "host position+yaw arrived intact");

            Assert(!clientBodies.ContainsKey(clientId.Value), "echo guard: client never grew a body of itself");
            Assert(!hostBodies.ContainsKey(hostId.Value), "host never grew a body of itself");

            hostSession.SimulatePeerLeft(clientId);
            Assert(hostView != null && hostView.Destroyed, "body destroyed when the peer left");

            clientSession.Leave();
            Assert(clientView != null && clientView.Destroyed, "client bodies destroyed on session stop");
        }

        // ------------------------------------------------------------------ 4. module isolation

        private sealed class ThrowingModule : NetworkModuleBase
        {
            public override string Name => "Throwing";
            public override void Tick(float dt) => throw new InvalidOperationException("boom");
        }

        private sealed class CountingModule : NetworkModuleBase
        {
            public int Ticks;
            public override string Name => "Counting";
            public override void Tick(float dt) => Ticks++;
        }

        private static void TestModuleIsolation()
        {
            Console.WriteLine("\n-- one crashing module can't kill the rest --");
            lock (LogLines) LogLines.Clear();

            var host = new ModuleHost(MakeLog("ISOLATION"));
            var counting = new CountingModule();
            host.Add(new ThrowingModule());   // deliberately first, so it throws before the counter
            host.Add(counting);

            host.Tick(0.016f);

            Assert(counting.Ticks == 1, "second module still ticked");
            Assert(LogContains("threw"), "the crash was logged, not swallowed");
        }

        // ------------------------------------------------------------------ plumbing

        private static ManualLogSource MakeLog(string name)
        {
            var src = new ManualLogSource(name);
            src.LogEvent += (sender, e) =>
            {
                var line = $"[{name}] {e.Data}";
                lock (LogLines) LogLines.Add(line);
                Console.WriteLine($"      {line}");
            };
            return src;
        }

        private static bool LogContains(string fragment)
        {
            lock (LogLines) return LogLines.Exists(l => l.Contains(fragment));
        }

        private static void Assert(bool condition, string what)
        {
            if (condition) { Console.WriteLine($"  PASS  {what}"); }
            else { Console.WriteLine($"  FAIL  {what}"); _failed++; }
        }
    }
}
