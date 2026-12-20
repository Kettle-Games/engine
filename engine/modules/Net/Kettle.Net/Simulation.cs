using System.Buffers;
using System.Diagnostics;

namespace Kettle.Net
{
    /// <summary>A bad network, for trying a game under it: one-way delay, jitter and loss.</summary>
    public sealed class NetSimulation
    {
        /// <summary>Added to every message one way (a round trip is twice this, when both ends simulate).</summary>
        public double LatencyMs;
        /// <summary>Up to this much more or less, at random per message (unreliable messages may then arrive out of order).</summary>
        public double JitterMs;
        /// <summary>The chance a packet is lost (0 to 1). An unreliable message is gone; a reliable one arrives a resend
        /// later (another round trip), as many times as it's lost, still in order.</summary>
        public double Loss;
        public int Seed = 1;

        /// <summary>"150" or "150,5" or "150,5,10": round trip ms, loss %, jitter ms (each end simulates half the trip).</summary>
        public static NetSimulation Parse(string text)
        {
            var parts = text.Split(',');
            double Num(int i) => i < parts.Length ? double.Parse(parts[i].Trim().TrimEnd('%').Replace("ms", ""), System.Globalization.CultureInfo.InvariantCulture) : 0;
            return new NetSimulation { LatencyMs = Num(0) / 2, Loss = Num(1) / 100, JitterMs = Num(2) };
        }

        public override string ToString() => FormattableString.Invariant($"{LatencyMs * 2:0} ms round trip, {Loss * 100:0.#}% loss, {JitterMs:0} ms jitter");
    }

    /// <summary>
    /// Wraps a transport and makes what it sends late and lossy (<see cref="NetSimulation"/>). Only the sending side is
    /// delayed, so a round trip gets the delay twice when both ends wrap theirs. Held messages wait in pooled buffers:
    /// nothing allocates per frame once warm.
    /// </summary>
    public sealed class SimulatedTransport : IPeerTransport, IRoomCodes
    {
        struct Held { public int Connection, Length; public byte[] Data; public NetDelivery Delivery; }

        readonly IPeerTransport inner;
        public readonly NetSimulation Sim;
        readonly Random random;
        readonly PriorityQueue<Held, (double due, long seq)> held = new(256);
        readonly Dictionary<int, double> lastReliable = new();
        readonly Stopwatch clock = Stopwatch.StartNew();
        long seq;
        /// <summary>Messages sent, and unreliable ones dropped / reliable ones resent by the simulation.</summary>
        public int Sent, Dropped, Resent;

        public SimulatedTransport(IPeerTransport inner, NetSimulation sim)
        {
            this.inner = inner;
            Sim = sim;
            random = new Random(sim.Seed);
            // room for a busy simulated network up front (~0.3 s of a host's sends), so it doesn't grow while playing
            for (int i = 0; i < 128; i++) free.Push(new byte[512]);
        }

        public IPeerTransport Inner => inner;
        public bool IsServer => inner.IsServer;
        public bool IsRunning => inner.IsRunning;
        public int LocalPort => inner.LocalPort;
        public string RoomCode => (inner as IRoomCodes)?.RoomCode;
        public event Action<int> Connected { add => inner.Connected += value; remove => inner.Connected -= value; }
        public event Action<int, string> Disconnected { add => inner.Disconnected += value; remove => inner.Disconnected -= value; }
        public event Action<int, NetReader, NetDelivery> Received { add => inner.Received += value; remove => inner.Received -= value; }
        public event Action<string> Failed { add => inner.Failed += value; remove => inner.Failed -= value; }

        public bool StartServer(string listenAddress, int port, int maxConnections, string connectionKey) => inner.StartServer(listenAddress, port, maxConnections, connectionKey);
        public bool StartClient(string address, int port, string connectionKey) => inner.StartClient(address, port, connectionKey);

        /// <summary>For checks: the next this many unreliable sends are lost, whatever the dice say.</summary>
        public int DropUnreliable;
        /// <summary>For checks: which of the next unreliable sends are lost, after <see cref="DropUnreliable"/>'s: bit 0
        /// the next one, bit 1 the one after, and so on (0b101: the next and the third).</summary>
        public ulong DropPattern;

        double Now => clock.Elapsed.TotalMilliseconds;

        public void Send(int connectionId, byte[] data, int length, NetDelivery delivery)
        {
            Sent++;
            double now = Now;
            double due = now + Math.Max(0, Sim.LatencyMs + (Sim.JitterMs > 0 ? (random.NextDouble() * 2 - 1) * Sim.JitterMs : 0));
            if (delivery == NetDelivery.Unreliable)
            {
                if (DropUnreliable > 0) { DropUnreliable--; Dropped++; return; }
                bool forced = (DropPattern & 1) != 0;
                DropPattern >>= 1;
                if (forced) { Dropped++; return; }
                if (random.NextDouble() < Sim.Loss) { Dropped++; return; }
            }
            else
            {
                // lost and sent again a round trip later (plus a little), as often as it's lost; never ahead of an earlier one
                while (random.NextDouble() < Sim.Loss) { due += Sim.LatencyMs * 2 + 30; Resent++; }
                if (lastReliable.TryGetValue(connectionId, out double before) && due < before) due = before;
                lastReliable[connectionId] = due;
            }
            if (due <= now && held.Count == 0) { inner.Send(connectionId, data, length, delivery); return; }
            var copy = Rent(length);
            Buffer.BlockCopy(data, 0, copy, 0, length);
            held.Enqueue(new Held { Connection = connectionId, Data = copy, Length = length, Delivery = delivery }, (due, seq++));
        }

        public void Poll()
        {
            double now = Now;
            while (held.TryPeek(out var h, out var at) && at.due <= now)
            {
                held.Dequeue();
                inner.Send(h.Connection, h.Data, h.Length, h.Delivery);
                free.Push(h.Data);
            }
            inner.Poll();
        }

        // held packets' buffers, kept for the next ones (the shared pool's per-thread cache holds too few for a busy
        // simulated network, and allocates past it)
        readonly Stack<byte[]> free = new(256);

        byte[] Rent(int length)
        {
            if (free.TryPop(out var b))
            {
                if (b.Length >= length) return b;
                free.Push(b);   // too small for this one: keep it for a smaller one
            }
            return new byte[Math.Max(length, 512)];
        }

        public int MaxUnreliableSize(int connectionId) => inner.MaxUnreliableSize(connectionId);
        public double RoundTripSeconds(int connectionId) => inner.RoundTripSeconds(connectionId) + Sim.LatencyMs * 2 / 1000;
        public void Disconnect(int connectionId) { Flush(); inner.Disconnect(connectionId); }

        public void Shutdown()
        {
            Flush();
            inner.Shutdown();
            lastReliable.Clear();
        }

        /// <summary>Sends everything held at once (a reliable goodbye still arrives).</summary>
        void Flush()
        {
            while (held.TryDequeue(out var h, out _))
            {
                inner.Send(h.Connection, h.Data, h.Length, h.Delivery);
                free.Push(h.Data);
            }
        }
    }
}
