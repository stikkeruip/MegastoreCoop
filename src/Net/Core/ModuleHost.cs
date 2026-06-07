using System;
using System.Collections.Generic;
using BepInEx.Logging;

namespace MegastoreCoop.Net.Core
{
    /// <summary>
    /// Owns the list of modules and fans lifecycle events out to them.
    ///
    /// Every module call is wrapped in try/catch: one buggy module must never take down
    /// the network layer or the other modules. The exception is logged loudly instead —
    /// in modding, "log and keep running" beats "crash the game" every time.
    /// </summary>
    public sealed class ModuleHost
    {
        private readonly List<INetworkModule> _modules = new List<INetworkModule>();
        private readonly ManualLogSource _log;

        public ModuleHost(ManualLogSource log) { _log = log; }

        public IReadOnlyList<INetworkModule> Modules => _modules;

        /// <summary>Add before NetManager.Initialize(). One line per feature, that's the API.</summary>
        public void Add(INetworkModule module) => _modules.Add(module);

        public void InitAll(INetContext ctx)         { ForEach(m => m.Init(ctx),            "Init"); }
        public void SessionStart()                   { ForEach(m => m.OnSessionStart(),     "OnSessionStart"); }
        public void PeerJoined(Peer p)               { ForEach(m => m.OnPeerJoined(p),      "OnPeerJoined"); }
        public void SendInitialState(Peer p)         { ForEach(m => m.SendInitialState(p),  "SendInitialState"); }
        public void PeerLeft(Peer p)                 { ForEach(m => m.OnPeerLeft(p),        "OnPeerLeft"); }
        public void Tick(float dt)                   { ForEach(m => m.Tick(dt),             "Tick", quiet: true); }
        public void SessionStop()                    { ForEach(m => m.OnSessionStop(),      "OnSessionStop"); }

        private void ForEach(Action<INetworkModule> call, string hook, bool quiet = false)
        {
            for (int i = 0; i < _modules.Count; i++)
            {
                try { call(_modules[i]); }
                catch (Exception e)
                {
                    // 'quiet' keeps a throwing Tick from spamming 60 lines/second with full stacks.
                    if (quiet) _log.LogWarning($"[{_modules[i].Name}] {hook} threw: {e.Message}");
                    else       _log.LogError($"[{_modules[i].Name}] {hook} threw:\n{e}");
                }
            }
        }
    }
}
