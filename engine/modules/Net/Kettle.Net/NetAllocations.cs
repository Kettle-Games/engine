namespace Kettle.Net;

/// <summary>Where the network path's main-thread allocations go, for checks: in the transport's poll (LiteNetLib's
/// events, outside our handlers), in handling each kind of message, and in sending. Off, it costs nothing.</summary>
public static class NetAllocations
{
    public static bool On;
    public static long Transport, Sending, HandledTotal;
    public static readonly long[] Handling = new long[32];

    public static void Reset()
    {
        Transport = Sending = HandledTotal = 0;
        Array.Clear(Handling);
    }

    public static long Total => Transport + Sending + HandledTotal;

    public static string Describe()
    {
        var parts = new List<string> { $"transport poll {Transport} B", $"sending {Sending} B" };
        for (int i = 0; i < Handling.Length; i++)
            if (Handling[i] != 0) parts.Add($"handling {NetworkSession.MessageName(i)} {Handling[i]} B");
        return string.Join(", ", parts);
    }
}
