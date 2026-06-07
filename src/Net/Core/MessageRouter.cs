using System;
using System.Collections.Generic;

namespace MegastoreCoop.Net.Core
{
    /// <summary>A handler for one message type. The header (msgId) is already consumed.</summary>
    public delegate void NetHandler(NetReader reader, Peer sender);

    /// <summary>
    /// The dispatch table that replaces the old switch in SteamNetwork.OnPacket.
    ///
    /// Modules claim their message ids here during Init(). The core dispatches through
    /// this dictionary and NEVER grows a per-message switch — which is exactly what lets
    /// a future module (economy, shelves, customers...) be added without touching any
    /// core file.
    ///
    /// MESSAGE-ID RANGES (each module declares its own const ids in its OWN file;
    /// there is deliberately no central enum to edit):
    ///   0x0000–0x000F  core / handshake
    ///   0x0010–0x001F  players / avatars
    ///   0x0020–0x002F  economy / money        (future)
    ///   0x0030–0x003F  day cycle / time       (future)
    ///   0x0040–0x004F  boxes / shelves / stock(future)
    ///   0x0050–0x005F  checkout               (future)
    ///   0x0060–0x006F  customers / NPC AI     (future)
    ///   0x0070–0x007F  save / sync-on-join    (future)
    /// </summary>
    public sealed class MessageRouter
    {
        private readonly Dictionary<ushort, NetHandler> _handlers = new Dictionary<ushort, NetHandler>();

        /// <summary>Claim a message id. Throws if two modules collide — fail loud, fail early.</summary>
        public void Register(ushort msgId, NetHandler handler)
        {
            if (handler == null) throw new ArgumentNullException(nameof(handler));
            if (_handlers.ContainsKey(msgId))
                throw new InvalidOperationException($"Message id 0x{msgId:X4} is already registered.");
            _handlers[msgId] = handler;
        }

        public void Unregister(ushort msgId) => _handlers.Remove(msgId);

        /// <summary>Returns false when nobody handles this id (caller logs it once).</summary>
        public bool Dispatch(NetReader reader, Peer sender)
        {
            if (_handlers.TryGetValue(reader.MsgId, out var handler))
            {
                handler(reader, sender);
                return true;
            }
            return false;
        }
    }
}
