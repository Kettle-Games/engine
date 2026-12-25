using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Security;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;

namespace Kettle.Kernel;

/// <summary>
/// Sessions beyond one machine: TLS (.NET's <see cref="SslStream"/>, no native library of our own) and sign-in by
/// invite. The server keeps a self-signed certificate in <c>.kettle/serve/</c>; an invite token carries a hash of it,
/// so a client checks it reached the right server without any certificate authority (the token is the trust).
/// A token is <c>secret.pin</c>: 16 random bytes and the first 16 bytes of the certificate's SHA-256, both base64url.
/// The server stores only the secret's hash, with the role (and optionally name and folders) it grants.
/// </summary>
public static class SessionCertificate
{
    public static string Folder(string projectRoot) => Path.Combine(projectRoot, ".kettle", "serve");

    /// <summary>The server's certificate, made on first use and kept (so invites stay valid across restarts).</summary>
    public static X509Certificate2 LoadOrMake(string projectRoot)
    {
        string dir = Folder(projectRoot), file = Path.Combine(dir, "server.pfx");
        if (File.Exists(file)) return X509CertificateLoader.LoadPkcs12FromFile(file, null);
        Directory.CreateDirectory(dir);
        using var key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var req = new CertificateRequest("CN=kettle serve", key, HashAlgorithmName.SHA256);
        req.CertificateExtensions.Add(new X509BasicConstraintsExtension(false, false, 0, true));
        req.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, true));
        req.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(new OidCollection { new Oid("1.3.6.1.5.5.7.3.1") }, false));
        using var made = req.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddYears(10));
        byte[] pfx = made.Export(X509ContentType.Pfx);
        File.WriteAllBytes(file, pfx);
        Private(file);
        return X509CertificateLoader.LoadPkcs12(pfx, null);
    }

    /// <summary>What a token pins: the first 16 bytes of the certificate's SHA-256, base64url.</summary>
    public static string Pin(X509Certificate cert) => Base64Url(SHA256.HashData(cert.GetRawCertData()).AsSpan(0, 16));

    internal static void Private(string file)
    {
        if (!OperatingSystem.IsWindows()) File.SetUnixFileMode(file, UnixFileMode.UserRead | UnixFileMode.UserWrite);
    }

    public static string Base64Url(ReadOnlySpan<byte> b) => Convert.ToBase64String(b).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    internal static byte[] FromBase64Url(string s)
    {
        s = s.Replace('-', '+').Replace('_', '/');
        s += new string('=', (4 - s.Length % 4) % 4);
        return Convert.FromBase64String(s);
    }
}

/// <summary>One invite: who may join and as what. Only the hash of its secret is kept.</summary>
public sealed class SessionInvite
{
    public string Id, Hash, Name, Made;
    public Role Role;
    public string[] Folders = Array.Empty<string>();
    public bool Revoked;
}

/// <summary>The server's invites (<c>.kettle/serve/invites.json</c>). Read again on every lookup, so
/// <c>kettle invite</c> works while <c>kettle serve</c> runs.</summary>
public sealed class SessionInvites
{
    readonly string file;
    public readonly string Pin;

    public SessionInvites(string projectRoot, string pin)
    {
        file = Path.Combine(SessionCertificate.Folder(projectRoot), "invites.json");
        Pin = pin;
    }

    public List<SessionInvite> Load()
    {
        var list = new List<SessionInvite>();
        if (!File.Exists(file)) return list;
        string text = Disk.ReadText(file, file);
        try
        {
            foreach (var v in Value.ParseJson(text).Get("invites").Items)
                list.Add(new SessionInvite
                {
                    Id = v.Get("id").AsString, Hash = v.Get("hash").AsString, Role = Enum.Parse<Role>(v.Get("role").AsString, true),
                    Name = v.Get("name") is { Kind: ValueKind.String } n ? n.AsString : null,
                    Made = v.Get("made") is { Kind: ValueKind.String } d ? d.AsString : null,
                    Folders = v.Get("folders") is { Kind: ValueKind.Array } f ? f.Items.Select(x => x.AsString).ToArray() : Array.Empty<string>(),
                    Revoked = v.Get("revoked") is { Kind: ValueKind.Bool } r && r.AsBool,
                });
        }
        catch (Exception e) when (Disk.Unreadable(e)) { throw new CommandError($"{file} can't be read ({e.Message}): delete it and invite everyone again"); }
        return list;
    }

    void Save(List<SessionInvite> list)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var v = Value.Object(("kettle", Value.Of("invites")), ("version", Value.Of(1)), ("invites", Value.Array(list.Select(i =>
        {
            var m = new List<(string, Value)> { ("id", Value.Of(i.Id)), ("hash", Value.Of(i.Hash)), ("role", Value.Of(i.Role.ToString().ToLowerInvariant())) };
            if (i.Name != null) m.Add(("name", Value.Of(i.Name)));
            if (i.Folders.Length > 0) m.Add(("folders", Value.Array(i.Folders.Select(Value.Of))));
            if (i.Made != null) m.Add(("made", Value.Of(i.Made)));
            if (i.Revoked) m.Add(("revoked", Value.True));
            return Value.Object(m.ToArray());
        }))));
        string tmp = file + ".tmp";
        try
        {
            File.WriteAllText(tmp, v.ToJson() + "\n");
            SessionCertificate.Private(tmp);
            Disk.Retry(() => { File.Move(tmp, file, overwrite: true); return true; });
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { throw Disk.Error(file, "written", e); }
    }

    /// <summary>The file to itself while one change is made: `kettle invite` and a running server (which writes its owner's
    /// invite and revokes used ones) are two processes, and a change read before the other's was saved would undo it.</summary>
    FileStream Alone()
    {
        Directory.CreateDirectory(Path.GetDirectoryName(file)!);
        var clock = System.Diagnostics.Stopwatch.StartNew();
        while (true)
        {
            try { return new FileStream(file + ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
            catch (IOException) when (clock.ElapsedMilliseconds < 10000) { Thread.Sleep(5); }
        }
    }

    /// <summary>A new invite; returns its token (shown once: only its hash is kept).</summary>
    public string Make(Role role, string name = null, string[] folders = null)
    {
        if (name != null && (name.Length == 0 || name.Any(char.IsWhiteSpace))) throw new ArgumentException("a name is one word");
        byte[] secret = RandomNumberGenerator.GetBytes(16);
        string hash = Convert.ToHexStringLower(SHA256.HashData(secret));
        using var alone = Alone();
        var list = Load();
        list.Add(new SessionInvite
        {
            Id = hash[..8], Hash = hash, Role = role, Name = name, Folders = folders ?? Array.Empty<string>(),
            Made = DateTime.UtcNow.ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture),
        });
        Save(list);
        return SessionCertificate.Base64Url(secret) + "." + Pin;
    }

    /// <summary>Revokes an invite by its id (or a unique start of it). Someone already in stays until they leave.</summary>
    public bool Revoke(string id)
    {
        using var alone = Alone();
        var list = Load();
        var hits = list.Where(i => i.Id.StartsWith(id, StringComparison.Ordinal) && !i.Revoked).ToList();
        if (hits.Count != 1) return false;
        hits[0].Revoked = true;
        Save(list);
        return true;
    }

    /// <summary>An invite as a link to show or send: kettle://join/ADDRESS/TOKEN (the token is URL-safe already).</summary>
    public static string Link(string address, string token) => $"kettle://join/{address}/{token}";

    /// <summary>A link's address and token (null when it isn't an invite link).</summary>
    public static (string address, string token)? ParseLink(string link)
    {
        const string start = "kettle://join/";
        if (link == null || !link.StartsWith(start, StringComparison.OrdinalIgnoreCase)) return null;
        var parts = link[start.Length..].TrimEnd('/').Split('/');
        return parts.Length == 2 && parts[0].Length > 0 && parts[1].Length > 0 ? (parts[0], parts[1]) : null;
    }

    /// <summary>The invite this token is (null when it's wrong, revoked or for another server).</summary>
    public SessionInvite Find(string token)
    {
        if (string.IsNullOrEmpty(token)) return null;
        int dot = token.IndexOf('.');
        if (dot < 0 || token[(dot + 1)..] != Pin) return null;
        byte[] secret;
        try { secret = SessionCertificate.FromBase64Url(token[..dot]); }
        catch (FormatException) { return null; }
        byte[] hash = SHA256.HashData(secret);
        foreach (var i in Load())
            if (!i.Revoked && CryptographicOperations.FixedTimeEquals(hash, Convert.FromHexString(i.Hash))) return i;
        return null;
    }
}

/// <summary>A wire that counts the bytes it carries (its messages' text, before TLS frames them).</summary>
public interface IWireMeter
{
    long BytesSent { get; }
    long BytesReceived { get; }
}

/// <summary>A wire over any stream (TLS here): one JSON object a line. A reader thread queues incoming lines,
/// refusing lines over <see cref="MaxLine"/> bytes; sends are written at once.</summary>
public sealed class StreamWire : IWire, IRemoteWire, IWireMeter
{
    long sent, received;
    public long BytesSent => Interlocked.Read(ref sent);
    public long BytesReceived => Interlocked.Read(ref received);
    readonly Socket socket;
    readonly Stream stream;
    readonly ConcurrentQueue<string> inbox = new();
    readonly object writeLock = new();
    volatile bool open = true;
    readonly int maxLine;
    public string Remote { get; }

    /// <summary>Set whenever any stream wire takes in a line or closes: a server loop waits on it instead of sleeping, so
    /// an edit is handled the moment it lands (Thread.Sleep(1) can rest 15 ms on Windows: a whole frame).</summary>
    public static readonly AutoResetEvent Arrived = new(false);

    public StreamWire(Socket socket, Stream stream, int maxLine = 256 << 20)
    {
        this.socket = socket; this.stream = stream; this.maxLine = maxLine;
        Remote = (socket.RemoteEndPoint as IPEndPoint)?.Address.ToString() ?? socket.RemoteEndPoint?.ToString();
        socket.SendTimeout = TcpWire.SendTimeoutMs;
        new Thread(Read) { IsBackground = true, Name = "kettle wire (tls)" }.Start();
    }

    void Read()
    {
        var line = new MemoryStream();
        var buf = new byte[16384];
        try
        {
            int n;
            while ((n = stream.Read(buf, 0, buf.Length)) > 0)
            {
                Interlocked.Add(ref received, n);
                int start = 0;
                for (int i = 0; i < n; i++)
                {
                    if (buf[i] != (byte)'\n') continue;
                    line.Write(buf, start, i - start);
                    if (line.Length > 0) { inbox.Enqueue(Encoding.UTF8.GetString(line.GetBuffer(), 0, (int)line.Length)); Arrived.Set(); }
                    line.SetLength(0);
                    start = i + 1;
                }
                line.Write(buf, start, n - start);
                if (line.Length > maxLine) break;   // a line that never ends: drop the link
            }
        }
        catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException or InvalidOperationException) { }
        open = false;
        Arrived.Set();
    }

    public bool Open => open || !inbox.IsEmpty;

    public void Send(Value message)
    {
        if (!open) return;
        var bytes = Encoding.UTF8.GetBytes(message.ToJson() + "\n");
        try { lock (writeLock) WireText.Send(stream, bytes); Interlocked.Add(ref sent, bytes.Length); }
        catch (Exception e) when (e is IOException or ObjectDisposedException or SocketException or InvalidOperationException) { open = false; }
    }

    public bool TryReceive(out Value message)
    {
        bool got = WireText.Next(inbox, out message, out bool bad);
        if (bad) Dispose();
        return got;
    }

    int disposed;

    public void Dispose()
    {
        if (Interlocked.Exchange(ref disposed, 1) == 1) return;
        open = false;
        try { socket.Shutdown(SocketShutdown.Both); } catch (SocketException) { } catch (ObjectDisposedException) { }
        stream.Dispose();
        socket.Dispose();
    }
}

/// <summary>Where <c>kettle serve</c> listens: plain TCP on loopback, or TLS (any address). Connections are accepted
/// and their TLS handshakes done on other threads; <see cref="Accept"/> hands over the ones that are ready.</summary>
public sealed class SessionListener : IDisposable
{
    readonly TcpListener listener;
    readonly X509Certificate2 certificate;
    readonly ConcurrentQueue<IWire> ready = new();
    volatile bool stopped;
    public int Port => ((IPEndPoint)listener.LocalEndpoint).Port;
    public IPAddress Address => ((IPEndPoint)listener.LocalEndpoint).Address;
    public bool Secure => certificate != null;
    /// <summary>Handshakes that failed (a client that isn't Kettle, or plain TCP to a TLS server).</summary>
    public int Failed;

    public SessionListener(IPEndPoint at, X509Certificate2 certificate = null)
    {
        this.certificate = certificate;
        listener = new TcpListener(at);
        if (at.AddressFamily == AddressFamily.InterNetworkV6 && at.Address.Equals(IPAddress.IPv6Any)) listener.Server.DualMode = true;
        listener.Start();
        new Thread(AcceptLoop) { IsBackground = true, Name = "kettle serve" }.Start();
    }

    void AcceptLoop()
    {
        while (!stopped)
        {
            TcpClient c = null;
            try
            {
                c = listener.AcceptTcpClient();
                c.NoDelay = true;
                if (certificate == null) ready.Enqueue(new TcpWire(c)); else _ = Handshake(c);
            }
            catch (Exception e) when (e is SocketException or IOException or InvalidOperationException)
            {
                // someone who was gone again before they were let in (a port scan): the next one is still welcome
                c?.Dispose();
                if (stopped) return;
                Interlocked.Increment(ref Failed);
                Thread.Sleep(10);
            }
        }
    }

    async Task Handshake(TcpClient c)
    {
        SslStream ssl = null;
        try
        {
            ssl = new SslStream(c.GetStream(), leaveInnerStreamOpen: false);
            using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(10));
            await ssl.AuthenticateAsServerAsync(new SslServerAuthenticationOptions
            {
                ServerCertificate = certificate, ClientCertificateRequired = false,
                EnabledSslProtocols = System.Security.Authentication.SslProtocols.Tls13 | System.Security.Authentication.SslProtocols.Tls12,
            }, cts.Token).ConfigureAwait(false);
            if (stopped) { ssl.Dispose(); c.Dispose(); return; }
            ready.Enqueue(new StreamWire(c.Client, ssl, maxLine: 16 << 20));
        }
        catch (Exception e) when (e is IOException or System.Security.Authentication.AuthenticationException or OperationCanceledException or SocketException or InvalidOperationException)
        {
            Interlocked.Increment(ref Failed);
            ssl?.Dispose();
            c.Dispose();
        }
    }

    public IWire Accept() => ready.TryDequeue(out var w) ? w : null;

    public void Dispose()
    {
        stopped = true;
        listener.Stop();
        while (ready.TryDequeue(out var w)) w.Dispose();
    }

    /// <summary><c>addr</c>, <c>addr:port</c>, <c>[v6]:port</c>, <c>localhost</c> or <c>any</c>.</summary>
    public static IPEndPoint ParseListen(string text, int defaultPort)
    {
        if (text is "any" or "*") return new IPEndPoint(IPAddress.Any, defaultPort);
        if (text == "localhost") return new IPEndPoint(IPAddress.Loopback, defaultPort);
        if (IPAddress.TryParse(text, out var bare)) return new IPEndPoint(bare, defaultPort);
        if (IPEndPoint.TryParse(text, out var ep)) return ep;
        int colon = text.LastIndexOf(':');
        if (colon > 0 && text[..colon] is var h && (h == "localhost" || h == "any")
            && int.TryParse(text[(colon + 1)..], NumberStyles.None, CultureInfo.InvariantCulture, out int port))
            return new IPEndPoint(h == "any" ? IPAddress.Any : IPAddress.Loopback, port);
        throw new ArgumentException($"--listen {text}: an address (and :port), localhost or any");
    }
}

/// <summary>Connecting to a session: TLS with an invite token, or plain TCP (loopback sessions without invites).</summary>
public static class SessionDial
{
    public static (string host, int port) Split(string address)
    {
        if (address.StartsWith('[') && address.IndexOf(']') is int close and > 0)
            return (address[1..close], close + 1 < address.Length && address[close + 1] == ':'
                ? int.Parse(address[(close + 2)..], CultureInfo.InvariantCulture) : SessionServer.DefaultPort);
        if (address.Count(c => c == ':') > 1) return (address, SessionServer.DefaultPort);   // a bare IPv6 address
        return TcpWire.Split(address);
    }

    /// <summary>Connects (and, with a token, does TLS, checking the server's certificate against the token's pin).
    /// Throws <see cref="IOException"/> when it can't.</summary>
    public static IWire Connect(string address, string token, int timeoutMs = 10000)
    {
        if (token == null) return TcpWire.Connect(address);
        int dot = token.IndexOf('.');
        if (dot < 0) throw new ArgumentException("that isn't an invite token (secret.pin)");
        string pin = token[(dot + 1)..];
        var (host, port) = Split(address);
        var c = new TcpClient();
        try
        {
            var connecting = c.ConnectAsync(host, port);
            if (!connecting.Wait(timeoutMs))
            {
                connecting.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);   // given up on: its late error is read here
                throw new IOException($"{address}: no answer in {timeoutMs / 1000} s");
            }
            c.NoDelay = true;
            string seen = null;
            var ssl = new SslStream(c.GetStream(), false, (_, cert, _, _) => cert != null && (seen = SessionCertificate.Pin(cert)) == pin);
            try
            {
                if (!ssl.AuthenticateAsClientAsync(new SslClientAuthenticationOptions
                    {
                        TargetHost = "kettle-serve",   // any valid DNS name (macOS refuses others): the certificate is checked by its pin
                        EnabledSslProtocols = System.Security.Authentication.SslProtocols.Tls13 | System.Security.Authentication.SslProtocols.Tls12,
                    }).Wait(timeoutMs))
                    throw new IOException($"{address}: the secure handshake took over {timeoutMs / 1000} s");
            }
            catch (AggregateException e) when (e.InnerException is System.Security.Authentication.AuthenticationException)
            {
                ssl.Dispose();
                throw new IOException(seen != null && seen != pin
                    ? $"{address} isn't the server this invite is for (its certificate doesn't match the token)"
                    : $"{address}: the secure handshake failed ({e.InnerException.Message})");
            }
            return new StreamWire(c.Client, ssl);
        }
        catch (AggregateException e) when (e.InnerException is SocketException or IOException)
        {
            c.Dispose();
            throw new IOException($"{address}: {e.InnerException.Message}", e.InnerException);
        }
        catch
        {
            c.Dispose();
            throw;
        }
    }
}
