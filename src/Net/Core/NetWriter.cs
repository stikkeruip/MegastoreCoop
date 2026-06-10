using System.IO;
using UnityEngine;

namespace MegastoreCoop.Net.Core
{
    /// <summary>Wire-format constants.</summary>
    public static class Protocol
    {
        /// <summary>
        /// Bump this on ANY breaking wire change (reordered/removed fields, changed meaning).
        /// The handshake compares it and refuses mismatched peers, so two different builds
        /// never exchange gameplay packets they'd misread.
        ///
        /// THE EVOLUTION RULE: append new fields to the END of a message; never reorder or
        /// remove. Anything that would break an old reader = bump Version.
        /// </summary>
        public const ushort Version = 1;

        /// <summary>
        /// The mod's semantic version — the single source of truth. Plugin.cs mirrors it
        /// into the BepInEx metadata, and the Step 2 handshake gate compares it between peers.
        /// (It lives here, not in Plugin.cs, so the core never depends on the entry point.)
        /// </summary>
        public const string ModVersion = "0.5.0";
    }

    /// <summary>
    /// Builds one packet: [ushort msgId][payload written in order]. Fluent so call sites
    /// stay compact: new NetWriter(MSG).Peer(id).Vec3(pos).Float(yaw)
    /// The matching NetReader must read fields in EXACTLY the same order.
    /// </summary>
    public sealed class NetWriter
    {
        private readonly MemoryStream _ms = new MemoryStream(64);
        private readonly BinaryWriter _w;

        public NetWriter(ushort msgId)
        {
            _w = new BinaryWriter(_ms);
            _w.Write(msgId);
        }

        public NetWriter Byte(byte v)   { _w.Write(v); return this; }
        public NetWriter Bool(bool v)   { _w.Write(v); return this; }
        public NetWriter Int(int v)     { _w.Write(v); return this; }
        public NetWriter UShort(ushort v){ _w.Write(v); return this; }
        public NetWriter Float(float v) { _w.Write(v); return this; }
        public NetWriter ULong(ulong v) { _w.Write(v); return this; }
        public NetWriter Str(string v)  { _w.Write(v ?? ""); return this; }
        public NetWriter Peer(PeerId p) { _w.Write(p.Value); return this; }
        public NetWriter Vec3(Vector3 v){ _w.Write(v.x); _w.Write(v.y); _w.Write(v.z); return this; }
        public NetWriter Quat(Quaternion q) { _w.Write(q.x); _w.Write(q.y); _w.Write(q.z); _w.Write(q.w); return this; }

        /// <summary>Append raw bytes (no length prefix — write the count yourself first). For blobs like save transfers.</summary>
        public NetWriter Bytes(byte[] v, int offset, int count) { _w.Write(v, offset, count); return this; }

        public byte[] ToArray() { _w.Flush(); return _ms.ToArray(); }
        public int Length => (int)_ms.Length;
    }

    /// <summary>Reads a packet produced by NetWriter — same field order, or garbage.</summary>
    public sealed class NetReader
    {
        private readonly BinaryReader _r;

        /// <summary>The message id, already consumed from the front of the packet.</summary>
        public readonly ushort MsgId;

        public NetReader(byte[] data, int length)
        {
            _r = new BinaryReader(new MemoryStream(data, 0, length, writable: false));
            MsgId = _r.ReadUInt16();
        }

        public byte Byte()     => _r.ReadByte();
        public bool Bool()     => _r.ReadBoolean();
        public int Int()       => _r.ReadInt32();
        public ushort UShort() => _r.ReadUInt16();
        public float Float()   => _r.ReadSingle();
        public ulong ULong()   => _r.ReadUInt64();
        public string Str()    => _r.ReadString();
        public PeerId Peer()   => new PeerId(_r.ReadUInt64());
        public Vector3 Vec3()  => new Vector3(_r.ReadSingle(), _r.ReadSingle(), _r.ReadSingle());
        public Quaternion Quat() => new Quaternion(_r.ReadSingle(), _r.ReadSingle(), _r.ReadSingle(), _r.ReadSingle());

        /// <summary>Read <paramref name="count"/> raw bytes (the matching write used Bytes()).</summary>
        public byte[] Bytes(int count) => _r.ReadBytes(count);
    }
}
