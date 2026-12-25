using System.Collections.Concurrent;
using System.Net;
using System.Net.Sockets;
using System.Text;

namespace Kettle.Kernel;

/// <summary>One end of a connection carrying messages (one JSON object a line). Receiving never blocks: a pump
/// takes what has arrived.</summary>
public interface IWire : IDisposable
{
    void Send(Value message);
    bool TryReceive(out Value message);
    /// <summary>False once the other end has gone (what was sent before is still received).</summary>
    bool Open { get; }
}

static class WireText
{
    /// <summary>The next message in <paramref name="inbox"/>. False when there is none, and (with <paramref name="bad"/>
    /// set) when it isn't a JSON object: the other end isn't Kettle, and its link is to be closed.</summary>
    public static bool Next(ConcurrentQueue<string> inbox, out Value message, out bool bad)
    {
        message = null; bad = false;
        if (!inbox.TryDequeue(out var line)) return false;
        try { message = Value.ParseJson(line); } catch (System.Text.Json.JsonException) { }
        if (message is { Kind: ValueKind.Object }) return true;
        message = null; bad = true;
        inbox.Clear();
        return false;
    }

    const int Part = 64 * 1024;

    /// <summary>Writes a message in parts, so that the socket's send timeout is about the other end having stopped reading
    /// and not about how long a big message takes.</summary>
    public static void Send(System.IO.Stream stream, byte[] bytes)
    {
        for (int at = 0; at < bytes.Length; at += Part) stream.Write(bytes, at, Math.Min(Part, bytes.Length - at));
        stream.Flush();
    }
}

/// <summary>A wire from another machine, which knows its address (for limiting wrong invites per address).</summary>
public interface IRemoteWire
{
    /// <summary>The other end's IP address, as text.</summary>
    string Remote { get; }
}

/// <summary>Two connected ends in one process (checks, and an editor talking to a server it hosts). Messages go
/// through their JSON text, exactly as over a socket.</summary>
public sealed class MemoryWire : IWire
{
    readonly ConcurrentQueue<string> inbox = new();
    MemoryWire other;
    bool closed;

    public static (MemoryWire a, MemoryWire b) Pair()
    {
        var a = new MemoryWire(); var b = new MemoryWire();
        a.other = b; b.other = a;
        return (a, b);
    }

    public bool Open => !closed && !other.closed;

    public void Send(Value message)
    {
        if (!Open) return;
        other.inbox.Enqueue(message.ToJson());
    }

    public bool TryReceive(out Value message)
    {
        bool got = WireText.Next(inbox, out message, out bool bad);
        if (bad) closed = true;
        return got;
    }

    public void Dispose() => closed = true;
}

/// <summary>A TCP connection: a reader thread queues incoming lines; sends are written at once.</summary>
public sealed class TcpWire : IWire, IRemoteWire
{
    readonly TcpClient client;
    readonly NetworkStream stream;
    readonly ConcurrentQueue<string> inbox = new();
    readonly object writeLock = new();
    readonly Thread reader;
    readonly StreamReader lines;
    volatile bool open = true;
    public string Remote { get; }
    /// <summary>How long a send waits for an end that has stopped reading (a laptop asleep) before its link is dropped: sends
    /// are on the editor's own thread.</summary>
    public static int SendTimeoutMs = 5000;

    public TcpWire(TcpClient client)
    {
        this.client = client;
        client.NoDelay = true;
        client.SendTimeout = SendTimeoutMs;
        stream = client.GetStream();
        // made here, not on the reading thread: a wire disposed at once (a probe that only says hello) would leave
        // that thread a closed stream, and its throw would end the process
        lines = new StreamReader(stream, new UTF8Encoding(false));
        Remote = (client.Client.RemoteEndPoint as System.Net.IPEndPoint)?.Address.ToString() ?? client.Client.RemoteEndPoint?.ToString();
        reader = new Thread(Read) { IsBackground = true, Name = "kettle wire" };
        reader.Start();
    }

    /// <summary>Connects to <c>host:port</c> (port 7777 if left out).</summary>
    public static TcpWire Connect(string address)
    {
        var (host, port) = Split(address);
        var c = new TcpClient();
        c.Connect(host, port);
        return new TcpWire(c);
    }

    public static (string host, int port) Split(string address)
    {
        int colon = address.LastIndexOf(':');
        return colon < 0 ? (address, SessionServer.DefaultPort) : (address[..colon], int.Parse(address[(colon + 1)..], System.Globalization.CultureInfo.InvariantCulture));
    }

    void Read()
    {
        try
        {
            using var r = lines;
            string line;
            while ((line = r.ReadLine()) != null) if (line.Length > 0) inbox.Enqueue(line);
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException or ArgumentException or InvalidOperationException) { }
        open = false;
    }

    public bool Open => open || !inbox.IsEmpty;

    public void Send(Value message)
    {
        if (!open) return;
        var bytes = Encoding.UTF8.GetBytes(message.ToJson() + "\n");
        try { lock (writeLock) WireText.Send(stream, bytes); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException) { open = false; }
    }

    public bool TryReceive(out Value message)
    {
        bool got = WireText.Next(inbox, out message, out bool bad);
        if (bad) Dispose();
        return got;
    }

    bool disposed;

    public void Dispose()
    {
        if (disposed) return;
        disposed = true;
        open = false;
        try { client.Client?.Shutdown(SocketShutdown.Both); } catch (SocketException) { } catch (ObjectDisposedException) { }
        client.Dispose();
    }
}

/// <summary>Listens for TCP connections without blocking: <see cref="Accept"/> returns one if it's waiting.</summary>
public sealed class TcpHost : IDisposable
{
    readonly TcpListener listener;
    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;

    /// <summary>Port 0 picks a free one.</summary>
    public TcpHost(int port, bool anyAddress = false)
    {
        listener = new TcpListener(anyAddress ? IPAddress.Any : IPAddress.Loopback, port);
        listener.Start();
    }

    public TcpWire Accept()
    {
        if (!listener.Pending()) return null;
        TcpClient c = null;
        try { return new TcpWire(c = listener.AcceptTcpClient()); }
        catch (Exception e) when (e is IOException or SocketException or InvalidOperationException) { c?.Dispose(); return null; }   // gone again already
    }

    public void Dispose() => listener.Stop();
}
