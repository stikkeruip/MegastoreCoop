using System;
using System.Collections.Generic;
using MegastoreCoop.Net.Core;

namespace MegastoreCoop.Tests
{
    /// <summary>
    /// An in-process "network": one inbox queue per endpoint; Send = enqueue into the
    /// target's inbox. Because everything above ITransport is Steam-free by design,
    /// two complete NetManagers can talk through this in a single console process.
    /// This is the biggest payoff of the transport abstraction.
    /// </summary>
    public sealed class LoopbackHub
    {
        private readonly Dictionary<ulong, Queue<(PeerId from, byte[] data)>> _inboxes
            = new Dictionary<ulong, Queue<(PeerId, byte[])>>();

        public LoopbackTransport CreateEndpoint(PeerId self)
        {
            _inboxes[self.Value] = new Queue<(PeerId, byte[])>();
            return new LoopbackTransport(self, this);
        }

        internal void Deliver(PeerId from, PeerId to, byte[] data)
        {
            if (_inboxes.TryGetValue(to.Value, out var inbox)) inbox.Enqueue((from, data));
            // No inbox? Then the packet just disappears — exactly like the real network.
        }

        internal bool TryDequeue(PeerId self, out PeerId from, out byte[] data)
        {
            from = PeerId.None; data = null;
            if (_inboxes.TryGetValue(self.Value, out var inbox) && inbox.Count > 0)
            {
                var item = inbox.Dequeue();
                from = item.from; data = item.data;
                return true;
            }
            return false;
        }
    }

    public sealed class LoopbackTransport : ITransport
    {
        private readonly PeerId _self;
        private readonly LoopbackHub _hub;

        internal LoopbackTransport(PeerId self, LoopbackHub hub) { _self = self; _hub = hub; }

        public bool IsAvailable => true;

        // Loopback never fails; the empty add/remove silences the "unused event" warning.
        public event Action<PeerId> ConnectionFailed { add { } remove { } }

        public void Send(PeerId target, byte[] data, int length, SendMode mode)
        {
            // Copy, like the real wire would — the sender must not be able to mutate
            // a packet after sending it.
            var copy = new byte[length];
            Array.Copy(data, copy, length);
            _hub.Deliver(_self, target, copy);
        }

        public bool TryReceive(out PeerId sender, out byte[] data, out int length)
        {
            bool ok = _hub.TryDequeue(_self, out sender, out data);
            length = ok ? data.Length : 0;
            return ok;
        }

        public void OpenSession(PeerId peer) { }
        public void CloseSession(PeerId peer) { }
        public void Poll() { }
    }
}
