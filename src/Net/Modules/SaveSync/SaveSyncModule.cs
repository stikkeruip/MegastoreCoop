using System;
using System.Collections.Generic;
using System.IO;
using MegastoreCoop.Net.Core;

namespace MegastoreCoop.Net.SaveSync
{
    /// <summary>
    /// "Join my world" — on join, the host snapshots its save and streams it to the newcomer,
    /// who loads it and spawns into the host's store (same layout, stock, money, day at that
    /// instant). After that, the live world stays in sync only for systems we've built
    /// (avatars, money); everything else diverges until its module exists. This is the
    /// foundation the rest of the roadmap layers onto.
    ///
    /// Wire protocol (range 0x0070–0x007F), RELIABLE (a save must arrive whole and in order):
    ///   SAVE_CHUNK { seq:int, totalChunks:int, len:int, bytes[len] }   host → joiner
    /// The blob is split into fixed-size chunks so it never trips a P2P packet-size limit;
    /// the client reassembles them by sequence (reliable delivery keeps them ordered, but we
    /// key by seq anyway) and applies the whole save once.
    ///
    /// Game-free: it speaks only byte[] and ISaveBridge, so the chunk/reassembly path is
    /// exercised end-to-end in the loopback harness (TestSaveSync).
    /// </summary>
    public sealed class SaveSyncModule : NetworkModuleBase
    {
        public const ushort MsgSaveChunk = 0x0070;
        public const int ChunkSize = 4096;   // payload per packet — far under the transport's buffer

        private readonly ISaveBridge _save;
        private readonly Dictionary<int, byte[]> _incoming = new Dictionary<int, byte[]>();
        private int _expectedChunks = -1;
        private bool _loadedJoinedWorld;

        public SaveSyncModule(ISaveBridge save)
        {
            _save = save ?? throw new ArgumentNullException(nameof(save));
        }

        public override string Name => "SaveSync";

        public override void Init(INetContext ctx)
        {
            base.Init(ctx);
            ctx.Router.Register(MsgSaveChunk, OnChunk);
        }

        // ---------------------------------------------------------------- host: push the world

        /// <summary>HOST ONLY: snapshot the current game and stream it to the freshly joined peer.</summary>
        public override void SendInitialState(Peer peer)
        {
            if (!Ctx.IsHost) return;

            byte[] data = _save.CaptureHostSave();
            if (data == null || data.Length == 0)
            {
                Ctx.Log.LogWarning("SaveSync: no host save to send (capture returned nothing).");
                return;
            }

            int total = (data.Length + ChunkSize - 1) / ChunkSize;
            for (int seq = 0; seq < total; seq++)
            {
                int offset = seq * ChunkSize;
                int len = Math.Min(ChunkSize, data.Length - offset);
                Ctx.SendTo(peer.Id,
                    new NetWriter(MsgSaveChunk).Int(seq).Int(total).Int(len).Bytes(data, offset, len),
                    SendMode.Reliable);
            }
            Ctx.Log.LogInfo($"SaveSync: sent host save to {peer.Name} — {data.Length} bytes in {total} chunk(s).");
        }

        // ---------------------------------------------------------------- client: reassemble + load

        private void OnChunk(NetReader r, Peer sender)
        {
            int seq = r.Int();
            int total = r.Int();
            int len = r.Int();
            byte[] part = r.Bytes(len);

            if (Ctx.IsHost) return;          // the host never loads a joined world

            _expectedChunks = total;
            _incoming[seq] = part;
            if (_incoming.Count < total) return;   // still gathering

            using (var ms = new MemoryStream())
            {
                for (int i = 0; i < total; i++)
                {
                    if (!_incoming.TryGetValue(i, out byte[] chunk))
                    {
                        Ctx.Log.LogError($"SaveSync: missing chunk {i}/{total} — aborting load.");
                        return;
                    }
                    ms.Write(chunk, 0, chunk.Length);
                }

                byte[] full = ms.ToArray();
                _incoming.Clear();
                _expectedChunks = -1;
                Ctx.Log.LogInfo($"SaveSync: received host world ({full.Length} bytes) — loading into a coop slot.");
                _loadedJoinedWorld = _save.LoadJoinedWorld(full);
            }
        }

        // ---------------------------------------------------------------- cleanup

        public override void OnSessionStop()
        {
            _incoming.Clear();
            _expectedChunks = -1;
            if (_loadedJoinedWorld)
            {
                _save.RestoreAfterCoop();   // delete the coop slot; her own saves were never touched
                _loadedJoinedWorld = false;
            }
        }
    }
}
