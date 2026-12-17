using System;

namespace Unity.Netcode
{
    /// <summary>A point in network time at a tick rate (NGO's NetworkTime).</summary>
    public struct NetworkTime
    {
        readonly uint tickRate;
        readonly double timeSec;

        public NetworkTime(uint tickRate) { this.tickRate = Math.Max(1u, tickRate); timeSec = 0; }
        public NetworkTime(uint tickRate, double timeSec) { this.tickRate = Math.Max(1u, tickRate); this.timeSec = timeSec; }
        public NetworkTime(uint tickRate, int tick, double tickOffset = 0) { this.tickRate = Math.Max(1u, tickRate); timeSec = tick / (double)this.tickRate + tickOffset; }

        public uint TickRate => tickRate;
        public double Time => timeSec;
        public float TimeAsFloat => (float)timeSec;
        public float FixedDeltaTime => 1f / Math.Max(1u, tickRate);
        public double FixedTime => Tick / (double)Math.Max(1u, tickRate);
        public int Tick => (int)Math.Floor(timeSec * Math.Max(1u, tickRate) + 1e-9);
        public double TickOffset => timeSec - FixedTime;
        public double TickWithPartial => timeSec * Math.Max(1u, tickRate);

        public NetworkTime ToFixedTime() => new NetworkTime(tickRate, FixedTime);
        public static NetworkTime TimeTicksAgo(int ticks, NetworkTime from) => new NetworkTime(from.tickRate, from.Time - ticks / (double)Math.Max(1u, from.tickRate));
        public NetworkTime TimeTicksAgo(int ticks) => TimeTicksAgo(ticks, this);
        public static NetworkTime operator -(NetworkTime a, NetworkTime b) => new NetworkTime(a.tickRate, a.timeSec - b.timeSec);
        public static NetworkTime operator +(NetworkTime a, NetworkTime b) => new NetworkTime(a.tickRate, a.timeSec + b.timeSec);
        public static NetworkTime operator +(NetworkTime a, double b) => new NetworkTime(a.tickRate, a.timeSec + b);
        public static NetworkTime operator -(NetworkTime a, double b) => new NetworkTime(a.tickRate, a.timeSec - b);
        public override string ToString() => $"{timeSec:F3}s (tick {Tick} @ {tickRate} Hz)";
    }

    /// <summary>Raises <see cref="Tick"/> at the network tick rate; NetworkManager sends replicated state on each tick.</summary>
    public class NetworkTickSystem
    {
        public const int NoTick = int.MinValue;
        public uint TickRate { get; internal set; }
        public NetworkTime LocalTime { get; internal set; }
        public NetworkTime ServerTime { get; internal set; }
        public event Action Tick;

        public NetworkTickSystem(uint tickRate, double localTimeSec, double serverTimeSec)
        {
            TickRate = Math.Max(1u, tickRate);
            LocalTime = new NetworkTime(TickRate, localTimeSec);
            ServerTime = new NetworkTime(TickRate, serverTimeSec);
        }

        public void Reset(double localTimeSec, double serverTimeSec)
        {
            LocalTime = new NetworkTime(TickRate, localTimeSec);
            ServerTime = new NetworkTime(TickRate, serverTimeSec);
        }

        internal void RaiseTick()
        {
            try { Tick?.Invoke(); } catch (Exception e) { Kettle.Log.Exception(e, "NetworkTickSystem.Tick"); }
        }
    }
}
