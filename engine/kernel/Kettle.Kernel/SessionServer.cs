using System.Globalization;

namespace Kettle.Kernel;

/// <summary>What a person in a shared session may do.</summary>
public enum Role { Owner, Editor, Viewer, Agent }

/// <summary>
/// A shared editing session (<c>kettle serve</c>): holds the project and puts everyone's edits in one order. Each edit
/// gets the next number and goes to everyone, its sender included, who applies it in that order. The last write to a
/// property wins; an edit that can't apply where it lands is refused with a message. Undo is per person: it takes
/// back that person's latest edit; when someone else has since changed the same thing, it is put back over theirs all
/// the same and the undoer is told who (as the kernel's <c>undo mine</c>). Presence
/// (selection, camera, who you follow) and soft locks are shared; only saved data is (each person runs their own
/// game). Messages are JSON objects with a "t" (type); see <see cref="SessionClient"/> for the other side.
/// </summary>
public sealed class SessionServer : IDisposable
{
    public const int DefaultPort = 7777;
    public readonly Kernel Kernel;
    /// <summary>The name that joins as owner (the first to join if none).</summary>
    public string OwnerName;
    /// <summary>When set, joining needs an invite token, and the role (and name, if the invite has one) come from it.
    /// Null: names and roles are taken on trust (loopback sessions).</summary>
    public SessionInvites Invites;
    /// <summary>How long a link may stay silent before the person is taken as gone (clients beat every 2 s).</summary>
    public int SilenceMs = 20000;
    /// <summary>How long a new connection has to say hello.</summary>
    public int HelloMs = 15000;
    /// <summary>Wrong invites an address may send in a row before it has to wait (secure sessions).</summary>
    public int FreeTries = 3;
    /// <summary>The first wait after those; each wrong invite after it doubles the wait, up to <see cref="MaxWaitMs"/>.</summary>
    public int FirstWaitMs = 1000, MaxWaitMs = 5 * 60 * 1000;
    /// <summary>The time in milliseconds (checks set their own).</summary>
    public Func<long> Clock = () => Environment.TickCount64;

    // wrong invites in a row per address, and until when it's turned away
    readonly Dictionary<string, (int wrong, long until)> strikes = new();
    /// <summary>Connections turned away at once because their address sent too many wrong invites.</summary>
    public int Throttled { get; private set; }

    public sealed class Person
    {
        public string Id, Name;
        public Role Role;
        public string[] Folders = Array.Empty<string>();
        public string Invite;        // the invite they joined with (secure sessions): only it can come back as them
        internal string Instance;    // the client program's own id: the same client reconnecting replaces its old link
        internal long Heard;         // when their last message arrived
        internal IWire Wire;
        public bool Online => Wire != null;
        internal readonly List<Op> Undo = new(), Redo = new();
        public Value Presence = Value.Null;
        public long LastId;          // the last op id received from them (resends after a reconnect are skipped)
        public int Edits;
        long sentBefore, heardBefore;   // over links that have ended
        /// <summary>Bytes the server has sent them and heard from them, over every link (wires that count: TLS).</summary>
        public long BytesSent => sentBefore + ((Wire as IWireMeter)?.BytesSent ?? 0);
        public long BytesHeard => heardBefore + ((Wire as IWireMeter)?.BytesReceived ?? 0);

        /// <summary>Ends their link (its bytes kept in the totals).</summary>
        internal void Unwire()
        {
            if (Wire is IWireMeter m) { sentBefore += m.BytesSent; heardBefore += m.BytesReceived; }
            Wire?.Dispose();
            Wire = null;
        }
    }

    /// <summary>One edit in the shared order.</summary>
    public sealed class Op
    {
        public long Seq;
        public Person By;
        public long Id;               // the sender's own number for it (-1 for undo and redo)
        public string Label;          // as shown: "set Oak.Shape.color", "undo set Oak.Shape.color"
        public string Name;           // what it is about, without undo/redo
        public Entry Entry;
        public bool TakenBack;        // undone (by its person)
        public Op UndoOf;             // for an undo: the op it took back
        public bool Undid;            // an undo (of UndoOf alone): its redo is UndoOf's edit again
        public List<Op> Parts;        // a burst made one step (squash): the edits it stands for, in order
    }

    readonly List<Person> people = new();
    readonly List<(IWire wire, long since)> waiting = new();   // connected, no hello yet
    readonly List<Op> ops = new();
    readonly Dictionary<ObjectId, Person> locks = new();
    readonly Dictionary<string, long> checkpoints = new();
    readonly SortedDictionary<string, Person> fileLocks = new(StringComparer.Ordinal);   // hard locks (Git LFS), by path
    /// <summary>Who holds each file's hard lock (taken with Git LFS in their own copy; see <see cref="SessionLocks"/>).</summary>
    public IReadOnlyDictionary<string, Person> FileLocks => fileLocks;               // name → the last op before it
    readonly SortedSet<string> filesTouched = new(StringComparer.Ordinal); // paths file commands changed (late joiners get them)
    /// <summary>Shared checkpoints: each name is the place in the order (the last op's number) it was set at.</summary>
    public IReadOnlyDictionary<string, long> Checkpoints => checkpoints;
    public long Seq { get; private set; }
    public IReadOnlyList<Person> People => people;
    public IReadOnlyList<Op> Ops => ops;
    public int Refused { get; private set; }
    /// <summary>Connections sent away at hello (a wrong invite, a name already here).</summary>
    public int TurnedAway { get; private set; }
    public event Action<string> Said;

    public SessionServer(Kernel kernel, string owner = null)
    {
        Kernel = kernel; OwnerName = owner;
        RememberStarts();
        LoadResends();
    }

    // ---- a restart: a new order, and the edits it already has ----

    /// <summary>This run of the session. A client coming back says which run it last saw: the same, and it gets the
    /// edits since; another (the host restarted), and it starts again from where this run started, as a newcomer.</summary>
    public readonly string Epoch = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8));

    /// <summary>Each person's last op id and client instance, kept across a restart: a client that sent an edit just
    /// before the host stopped or crashed, and never heard it was taken, sends it again to the restarted session, which
    /// then knows it already has it. A clean stop writes <c>.kettle/serve/people.json</c>; while the session runs, each
    /// taken edit's id is appended to <c>people.log</c> beside it, flushed before anyone hears of the edit, so the record
    /// survives the host being killed (the edit itself survives in the kernel's command log, written before it).</summary>
    readonly Dictionary<string, (string instance, long lastId)> resends = new();
    StreamWriter takenLog;

    // beside the certificate and invites, which `kettle share` keeps when it refreshes the session's copy
    string ServeFolder => Kernel.Workspace.Root == null ? null : SessionCertificate.Folder(Kernel.Workspace.Root);
    string ResendsFile => ServeFolder is { } d ? Path.Combine(d, "people.json") : null;
    string TakenFile => ServeFolder is { } d ? Path.Combine(d, "people.log") : null;

    void LoadResends()
    {
        try
        {
            if (ResendsFile is { } file && File.Exists(file))
                foreach (var (name, v) in Value.ParseJson(File.ReadAllText(file)).Members)
                    if (v.Get("instance") is { Kind: ValueKind.String } i && v.Get("lastId") is { Kind: ValueKind.Number } id)
                        resends[name] = (i.AsString, (long)id.AsNumber);
            // what a run that didn't stop cleanly took after that (a torn last line, from a kill mid-write, is skipped)
            if (TakenFile is { } log && File.Exists(log))
                foreach (var line in CommandLog.SharedLines(log))
                {
                    var f = line.Split('\t');
                    if (f.Length == 3 && long.TryParse(f[2], System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out long id))
                        resends[f[0]] = (f[1], id);
                }
        }
        catch (Exception e) when (Disk.Unreadable(e)) { }
    }

    /// <summary>Notes that this person's edit <paramref name="id"/> is in (before it is sent to anyone).</summary>
    void Taken(Person p, long id)
    {
        if (p.Instance == null || TakenFile is not { } file) return;
        try
        {
            if (takenLog == null)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                takenLog = new StreamWriter(new FileStream(file, FileMode.Append, FileAccess.Write, FileShare.ReadWrite | FileShare.Delete)) { AutoFlush = true };
            }
            takenLog.Write(p.Name); takenLog.Write('\t'); takenLog.Write(p.Instance); takenLog.Write('\t'); takenLog.Write(id); takenLog.Write('\n');
        }
        catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    void SaveResends()
    {
        if (ResendsFile is not { } file) return;
        foreach (var p in people) if (p.Instance != null) resends[p.Name] = (p.Instance, p.LastId);
        try
        {
            takenLog?.Dispose();
            takenLog = null;
            if (resends.Count > 0)
            {
                Directory.CreateDirectory(Path.GetDirectoryName(file)!);
                File.WriteAllText(file, Value.Object(resends.Select(r => new KeyValuePair<string, Value>(r.Key,
                    Value.Object(("instance", Value.Of(r.Value.instance)), ("lastId", Value.Of(r.Value.lastId))))).ToList()).ToJson());
            }
            if (TakenFile is { } log && File.Exists(log)) File.Delete(log);   // all in people.json now
        }
        catch (IOException) { } catch (UnauthorizedAccessException) { }
    }

    // ---- where the session started ----
    // A newcomer whose copy is as the session started (the usual case: everyone has the same commit) is sent the ops
    // since then instead of every open scene in full: kilobytes instead of megabytes. The server keeps a hash of each
    // scene as it was when first opened here, and of each file before the first file op changed it; the newcomer
    // checks its own against them and asks for everything ("full") if any differs.

    readonly Dictionary<string, string> startScenes = new(StringComparer.Ordinal), startFiles = new(StringComparer.Ordinal);
    /// <summary>Newcomers sent the ops since the start rather than the scenes (most at once: beyond it, scenes).</summary>
    public int MaxOpsInWelcome = 20_000;

    internal static string Hash(byte[] bytes) => Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(bytes), 0, 16);
    internal static string SceneHash(Kernel k, SceneDoc d) => Hash(System.Text.Encoding.UTF8.GetBytes(SceneFormat.Write(d.Data, k.Workspace.Files.PathOf)));
    /// <summary>A file's hash; "-" when it isn't there or can't be read (a copy that differs is sent everything).</summary>
    internal static string FileHash(Kernel k, string path)
    {
        if (k.Workspace.Root == null || !File.Exists(k.Workspace.Abs(path))) return "-";
        try { return Hash(Disk.Read(k.Workspace.Abs(path), path)); }
        catch (CommandError) { return "-"; }
    }

    /// <summary>Notes the start of any scene opened since (call before an edit applies).</summary>
    void RememberStarts()
    {
        foreach (var d in Kernel.Workspace.Scenes.Values)
            if (!startScenes.ContainsKey(d.Path)) startScenes[d.Path] = SceneHash(Kernel, d);
    }

    /// <summary>Notes the start of each file a file command names (its path, from or to), before it applies.</summary>
    void RememberFiles(Value v)
    {
        if (v == null) return;
        if (v.Kind == ValueKind.Array) { foreach (var x in v.Items) RememberFiles(x); return; }
        if (v.Kind != ValueKind.Object) return;
        foreach (var (key, x) in v.Members)
        {
            if (key is "path" or "from" or "to" && x.Kind == ValueKind.String)
            {
                if (!startFiles.ContainsKey(x.AsString) && !x.AsString.Contains("..", StringComparison.Ordinal)) startFiles[x.AsString] = FileHash(Kernel, x.AsString);
            }
            else RememberFiles(x);
        }
    }

    Value Starts() => Value.Object(new List<KeyValuePair<string, Value>>
    {
        new("scenes", Value.Object(startScenes.Select(kv => new KeyValuePair<string, Value>(kv.Key, Value.Of(kv.Value))).ToList())),
        new("files", Value.Object(startFiles.Select(kv => new KeyValuePair<string, Value>(kv.Key, Value.Of(kv.Value))).ToList())),
    });

    /// <summary>A new connection; it says hello next.</summary>
    public void Connect(IWire wire)
    {
        if (Invites != null && Waiting(wire) is long ms and > 0)
        {
            Throttled++;
            wire.Send(Msg("bye", ("why", Value.Of($"too many wrong invites from your address: try again in {(ms + 999) / 1000} s"))));
            wire.Dispose();
            return;
        }
        waiting.Add((wire, Environment.TickCount64));
    }

    static string AddressOf(IWire w) => (w as IRemoteWire)?.Remote ?? "this machine";

    /// <summary>How long this wire's address must still wait (0: it may try).</summary>
    long Waiting(IWire w) => strikes.TryGetValue(AddressOf(w), out var s) ? Math.Max(0, s.until - Clock()) : 0;

    /// <summary>A wrong invite from this wire's address: past the free tries, the address waits, twice as long each time.</summary>
    void Strike(IWire w)
    {
        string at = AddressOf(w);
        var (wrong, _) = strikes.GetValueOrDefault(at);
        wrong++;
        long wait = wrong <= FreeTries ? 0 : Math.Min(MaxWaitMs, (long)FirstWaitMs << Math.Min(20, wrong - FreeTries - 1));
        strikes[at] = (wrong, wait > 0 ? Clock() + wait : 0);
        Tell(wait > 0
            ? $"refused a wrong invite from {at} ({wrong} in a row): it waits {wait / 1000.0:0.#} s before trying again"
            : $"refused a wrong invite from {at} ({wrong} in a row)");
    }

    /// <summary>Handles every message that has arrived. Returns how many.</summary>
    public int Pump()
    {
        int n = 0;
        long now = Environment.TickCount64;
        for (int i = waiting.Count - 1; i >= 0; i--)
        {
            var (w, since) = waiting[i];
            if (!w.TryReceive(out var m))
            {
                if (!w.Open || now - since > HelloMs) { w.Dispose(); waiting.RemoveAt(i); }
                continue;
            }
            n++;
            waiting.RemoveAt(i);
            long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
            if (S(m, "t") == "hello") { Hello(w, m); Timed(t0, "hello", null); }
            else { w.Send(Msg("bye", ("why", Value.Of("say hello first")))); w.Dispose(); }
        }
        for (int i = 0; i < people.Count; i++)   // by index: no list made each pump (Handle doesn't add people)
        {
            var p = people[i];
            if (p.Wire == null) continue;
            while (p.Wire != null && p.Wire.TryReceive(out var m))
            {
                n++; p.Heard = now;
                long t0 = System.Diagnostics.Stopwatch.GetTimestamp();
                Handle(p, m);
                Timed(t0, Handled, HandledLabel);
            }
            if (p.Wire != null && !p.Wire.Open) Left(p, "connection lost");
            else if (p.Wire != null && now - p.Heard > SilenceMs) Left(p, "silent for " + SilenceMs / 1000 + " s");
        }
        return n;
    }

    // ---- joining ----

    void Bye(IWire w, string why) { TurnedAway++; w.Send(Msg("bye", ("why", Value.Of(why)))); w.Dispose(); }

    void Hello(IWire w, Value m)
    {
        string name = S(m, "name"), instance = S(m, "instance");
        Role role;
        SessionInvite invite = null;
        string[] folders = m.Get("folders") is { Kind: ValueKind.Array } f ? Strings(f) : Array.Empty<string>();
        if (Invites != null)
        {
            try { invite = Invites.Find(S(m, "token")); }
            catch (CommandError e) { Tell(e.Message); Bye(w, "the host can't check invites just now: try again later"); return; }
            if (Waiting(w) is long ms and > 0) { Throttled++; Bye(w, $"too many wrong invites from your address: try again in {(ms + 999) / 1000} s"); return; }
            if (invite == null) { Strike(w); Bye(w, "that invite isn't valid here (wrong or revoked): ask the owner for a new one"); return; }
            strikes.Remove(AddressOf(w));    // a good invite: its address starts afresh
            role = invite.Role;
            if (invite.Name != null) name = invite.Name;
            folders = invite.Folders;
        }
        else if (!Enum.TryParse<Role>(S(m, "role") ?? "editor", ignoreCase: true, out role)) role = Role.Editor;
        if (string.IsNullOrWhiteSpace(name) || name.Any(char.IsWhiteSpace)) { Bye(w, "a name is one word"); return; }
        var p = people.FirstOrDefault(x => x.Name == name);
        if (p != null && invite != null && p.Invite != null && p.Invite != invite.Id) { Bye(w, $"{name} joined with another invite"); return; }
        if (p != null && p.Online)
        {
            // the same client coming back over a new link (the old one died without us noticing): the new one wins
            if (instance == null || p.Instance != instance) { Bye(w, name + " is already here"); return; }
            p.Unwire();
        }
        // a new client program under a name seen before (the old one was killed, or quit, and the person joined again):
        // it numbers its edits from 1 again, so what it sends isn't taken for resends of the old one's
        if (p != null && instance != null && p.Instance != null && p.Instance != instance) p.LastId = 0;
        if (invite == null)
        {
            OwnerName ??= name;
            if (role == Role.Owner && name != OwnerName) role = Role.Editor;
            if (name == OwnerName) role = Role.Owner;
        }
        if (p == null)
        {
            p = new Person { Id = name, Name = name };
            // the same client program as before a restart: the edits it sent then are in already
            if (instance != null && resends.TryGetValue(name, out var before) && before.instance == instance) p.LastId = before.lastId;
            people.Add(p);
        }
        p.Role = role;
        p.Invite = invite?.Id;
        p.Instance = instance;
        p.Heard = Environment.TickCount64;
        p.Folders = folders.Select(x => x.TrimEnd('/') + "/").ToArray();
        if (role == Role.Agent && p.Folders.Length == 0) p.Folders = new[] { "" };
        p.Wire = w;
        // catching up: the ops after what they have, if we still have them; else the saved data as it is now
        // (the edits since are only theirs to have from this run of the session: after a restart the numbers start again)
        long since = m.Get("since") is { Kind: ValueKind.Number } s && S(m, "epoch") == Epoch ? (long)s.AsNumber : -1;
        var welcome = new List<(string, Value)>
        {
            ("person", Value.Of(p.Id)), ("role", Value.Of(p.Role.ToString().ToLowerInvariant())), ("seq", Value.Of(Seq)),
            ("lastId", Value.Of(p.LastId)), ("name", Value.Of(p.Name)), ("project", Value.Of(Kernel.Project?.Name)),
            ("epoch", Value.Of(Epoch)),
        };
        welcome.Add(("checkpoints", Value.Object(checkpoints.Select(c => new KeyValuePair<string, Value>(c.Key, Value.Of(c.Value))).ToList())));
        if (since >= 0 && since <= Seq)
            welcome.Add(("ops", Value.Array(ops.Where(o => o.Seq > since).Select(OpMessage))));
        else if (m.Get("full") is not { Kind: ValueKind.Bool, AsBool: true } && ops.Count <= MaxOpsInWelcome)
        {
            // everything since the start, if their copy is as it started (they check, and ask for it all if not)
            welcome.Add(("start", Starts()));
            welcome.Add(("ops", Value.Array(ops.Select(OpMessage))));
        }
        else Everything(welcome);
        w.Send(Msg("welcome", welcome.ToArray()));
        Tell($"{p.Name} joined as {p.Role.ToString().ToLowerInvariant()}");
        SendPeople();
        SendLocks();
        SendFileLocks();
        // where everyone else is looking and what they have, for the newcomer
        foreach (var other in people) if (other != p && other.Online && other.Presence.Kind == ValueKind.Object) w.Send(other.Presence);
        w.Send(PlayState("state", null));
    }

    /// <summary>What a person shares about where they are, passed on whole (the members are the editor's: selection,
    /// camera, follow, pointer, editing, area, scene, mode, doing, progress…), stamped with who it is. Kept small: a
    /// presence over <see cref="MaxPresenceBytes"/> is dropped.</summary>
    static Value PresenceOf(Person p, Value m)
    {
        var members = new List<KeyValuePair<string, Value>> { new("t", Value.Of("presence")), new("person", Value.Of(p.Id)) };
        foreach (var kv in m.Members) if (kv.Key is not ("t" or "person")) members.Add(kv);
        return Value.Object(members);
    }

    public const int MaxPresenceBytes = 4096;

    // ---- playing together: the session's Play, Stop and Pause, and who drives the player ----

    /// <summary>The session's play state: paused (and by whom), and who has the game's input (in a single-player game, one person drives the player).</summary>
    public bool Paused { get; private set; }
    public string PausedBy { get; private set; }
    public string InputOwner { get; private set; }
    /// <summary>Running (someone pressed Play) or stopped (Stop); who did it last. Null until the first Play or Stop:
    /// each copy then runs as it opened (a kernel on its own runs from the start; the editor opens stopped).</summary>
    public bool? Running { get; private set; }
    public string RunBy { get; private set; }

    /// <summary>The run's "save play mode edits": where every object started (the preference of whoever pressed Play), and
    /// the objects switched apart from it since (by id).</summary>
    public bool SavesByDefault { get; private set; }
    readonly Dictionary<string, bool> saves = new(StringComparer.Ordinal);

    Value PlayState(string action, Person by, string previous = null) => Msg("play", ("action", Value.Of(action)), ("by", Value.Of(by?.Id)),
        ("paused", Value.Of(Paused)), ("pausedBy", Value.Of(PausedBy)), ("input", Value.Of(InputOwner)),
        ("previous", Value.Of(previous)), ("running", Running is bool run ? Value.Of(run) : Value.Null), ("runBy", Value.Of(RunBy)),
        ("savesByDefault", Value.Of(SavesByDefault)),
        ("saves", Value.Object(saves.Select(x => (x.Key, Value.Of(x.Value))).ToArray())));

    /// <summary>run (Play: everyone's open scene starts from its base and runs; with the session paused before, it
    /// takes its first frame and holds), halt (Stop: back as it starts, held), pause, resume (stopped: Pause pressed
    /// before Play, or let go), step (one frame for everyone, pausing first), take (this person drives the player: the
    /// first to play, or a take-over), release.</summary>
    void Play(Person p, Value m)
    {
        string action = S(m, "action");
        if (p.Role == Role.Viewer && action is not ("take" or "release")) { Refuse(p, -1, "viewers watch: they don't play, stop or pause the session"); return; }
        string previous = null;
        if (Running == false && action is "step") { Refuse(p, -1, "stopped: play first"); return; }
        switch (action)
        {
            case "run":
                if (Running == true) { Refuse(p, -1, "already running (stop first)"); return; }
                Running = true; RunBy = p.Id;   // paused before Play: everyone's run takes its first frame and holds
                SavesByDefault = m.Get("savesByDefault") is { Kind: ValueKind.Bool } d && d.AsBool;
                saves.Clear();
                break;
            case "saves":
            {
                if (Running != true) { Refuse(p, -1, "stopped: every edit is to the scene (the setting is for a run)"); return; }
                if (S(m, "object") is not { Length: > 0 } obj || m.Get("on") is not { Kind: ValueKind.Bool } on) { Refuse(p, -1, "saves takes an object and on"); return; }
                if (on.AsBool == SavesByDefault) saves.Remove(obj); else saves[obj] = on.AsBool;
                break;
            }
            case "halt":
                if (Running == false) { Refuse(p, -1, "already stopped"); return; }
                Running = false; RunBy = p.Id; Paused = false; PausedBy = null;
                saves.Clear();
                previous = InputOwner;
                InputOwner = null;   // nobody drives a stopped game
                break;
            case "pause": Paused = true; PausedBy = p.Id; break;
            case "resume": Paused = false; PausedBy = null; break;
            case "step": Paused = true; PausedBy = p.Id; break;
            case "take":
                if (p.Role == Role.Viewer) { Refuse(p, -1, "viewers watch: they don't take the player"); return; }
                if (InputOwner == p.Id) return;
                previous = InputOwner;
                InputOwner = p.Id;
                break;
            case "release":
                if (InputOwner != p.Id) return;
                InputOwner = null;
                break;
            default: Refuse(p, -1, $"no play action \"{action}\""); return;
        }
        if (action is "run") Tell($"{p.Name} played");
        else if (action is "halt") Tell($"{p.Name} stopped");
        else if (action is "pause" or "resume" or "step") Tell($"{p.Name}: {action}");
        Broadcast(PlayState(action, p, previous));
    }

    /// <summary>An owner stops someone (an agent at work, or anyone): they're sent away, and the invite they came with
    /// is revoked so they can't come back with it.</summary>
    void Stop(Person p, Value m)
    {
        var who = people.FirstOrDefault(x => x.Id == S(m, "person"));
        string why = p.Role != Role.Owner ? "only an owner stops someone"
            : who == null ? $"nobody called {S(m, "person")}"
            : who == p ? "you can't stop yourself (leave instead)"
            : who.Role == Role.Owner ? "owners can't stop each other"
            : null;
        if (why != null) { Refuse(p, -1, why); return; }
        if (who.Invite != null)
            try { Invites?.Revoke(who.Invite); }
            catch (Exception e) when (e is CommandError or IOException or UnauthorizedAccessException) { Refuse(p, -1, $"{who.Name}'s invite wasn't revoked: {e.Message}"); }
        who.Wire?.Send(Msg("bye", ("why", Value.Of($"{p.Name} stopped you"))));
        Left(who, $"stopped by {p.Name}");
    }

    /// <summary>An owner asks for a new invite (secure sessions only): the token comes back to them alone.</summary>
    /// <summary>The address others join at (this machine's on its network, as <c>kettle serve</c> shows it), sent with
    /// each invite made in a session: the owner may have joined by loopback, which is no use to anyone else.</summary>
    public string JoinAddress;

    void Invite(Person p, Value m)
    {
        bool known = Enum.TryParse<Role>(S(m, "role") ?? "editor", true, out var role);
        string name = S(m, "name");
        string why = p.Role != Role.Owner ? "only an owner invites people"
            : Invites == null ? "this session takes no invites (start it with kettle serve to have them)"
            : !known ? $"no role \"{S(m, "role")}\""
            : name != null && (name.Length == 0 || name.Any(char.IsWhiteSpace)) ? "a name is one word"
            : null;
        if (why != null) { p.Wire.Send(Msg("invited", ("why", Value.Of(why)))); return; }
        string[] folders = m.Get("folders") is { Kind: ValueKind.Array } f ? Strings(f) : null;
        string token;
        try { token = Invites.Make(role, name, folders); }
        catch (Exception e) when (e is CommandError or IOException or UnauthorizedAccessException) { p.Wire.Send(Msg("invited", ("why", Value.Of(e.Message)))); return; }
        Tell($"{p.Name} made an invite for {(name ?? "anyone")} as {role.ToString().ToLowerInvariant()}");
        p.Wire.Send(Msg("invited", ("token", Value.Of(token)), ("role", Value.Of(role.ToString().ToLowerInvariant())), ("name", Value.Of(name)), ("at", Value.Of(JoinAddress))));
    }

    void Left(Person p, string why)
    {
        p.Unwire();
        foreach (var k in locks.Where(x => x.Value == p).Select(x => x.Key).ToList()) locks.Remove(k);
        Tell($"{p.Name} left ({why})");
        SendPeople();
        SendLocks();
        if (InputOwner == p.Id) { InputOwner = null; Broadcast(PlayState("release", p)); }
    }

    // ---- messages ----

    /// <summary>The kind of the last message handled, and an edit's label.</summary>
    public string Handled, HandledLabel;
    /// <summary>The slowest message handled so far (for --stats): its time in Stopwatch ticks, kind and an edit's label.</summary>
    public long SlowestTicks;
    public string SlowestKind, SlowestLabel;

    void Timed(long t0, string kind, string label)
    {
        long dt = System.Diagnostics.Stopwatch.GetTimestamp() - t0;
        if (dt <= SlowestTicks) return;
        SlowestTicks = dt; SlowestKind = kind; SlowestLabel = label;
    }

    void Handle(Person p, Value m)
    {
        Handled = S(m, "t"); HandledLabel = null;
        switch (Handled)
        {
            case "op": Edit(p, m); break;
            case "undo" or "redo" or "checkpoint" or "back" or "squash" or "revert":
            {
                // numbered with the person's edits (a client keeps and resends them like edits): one already taken is skipped
                long id = m.Get("id") is { Kind: ValueKind.Number } n ? (long)n.AsNumber : -1;
                if (id > 0)
                {
                    if (id <= p.LastId) break;
                    p.LastId = id;
                }
                acting = id;
                try
                {
                    switch (Handled)
                    {
                        case "undo": UndoRedo(p, undo: true); break;
                        case "redo": UndoRedo(p, undo: false); break;
                        case "checkpoint": Checkpoint(p, m); break;
                        case "back": Back(p, m); break;
                        case "squash": Squash(p, m); break;
                        case "revert": Revert(p, m); break;
                    }
                }
                finally { acting = -1; }
                if (id > 0) Taken(p, id);
                break;
            }
            case "presence":
                var presence = PresenceOf(p, m);
                if (presence.ToJson().Length > MaxPresenceBytes) { Refuse(p, -1, $"presence over {MaxPresenceBytes} bytes: keep it small"); break; }
                p.Presence = presence;
                Broadcast(p.Presence);
                break;
            case "invite": Invite(p, m); break;
            case "play": Play(p, m); break;
            case "stop": Stop(p, m); break;
            case "filelock": FileLock(p, m); break;
            case "lock": Lock(p, m, true); break;
            case "unlock": Lock(p, m, false); break;
            case "save":
                if (p.Role is Role.Viewer or Role.Agent) { p.Wire.Send(Msg("refused", ("id", Value.Of(-1)), ("why", Value.Of("only owners and editors save the shared project")))); break; }
                int files;
                try { files = Kernel.Save(); }
                catch (CommandError e) { Refuse(p, -1, "the shared project couldn't be saved: " + e.Message); break; }
                Broadcast(Msg("saved", ("seq", Value.Of(Seq)), ("by", Value.Of(p.Id)), ("files", Value.Of(files))));
                break;
            case "beat": p.Wire.Send(Beat); break;
            case "ping": p.Wire.Send(Msg("pong", ("n", m.Get("n") ?? Value.Null), ("seq", Value.Of(Seq)))); break;
            case "bye": Left(p, "said bye"); break;
            case "full": Full(p); break;
            default: p.Wire.Send(Msg("refused", ("id", Value.Of(-1)), ("why", Value.Of($"unknown message \"{S(m, "t")}\"")))); break;
        }
    }

    /// <summary>The number of the session command being handled (undo, redo …), or -1: its refusal, op or answer carries it.</summary>
    long acting = -1;

    void Refuse(Person p, long id, string why)
    {
        if (id < 0) id = acting;
        Refused++;
        p.Wire?.Send(Msg("refused", ("id", Value.Of(id)), ("why", Value.Of(why))));
    }

    void Edit(Person p, Value m)
    {
        if (m.Get("id") is not { Kind: ValueKind.Number } number) { Refuse(p, -1, "unreadable edit: it has no number"); return; }
        long id = (long)number.AsNumber;
        if (id <= p.LastId) return;                  // a resend after a reconnect: already in the order
        p.LastId = id;
        string label = S(m, "label") ?? "edit";
        HandledLabel = label;
        if (p.Role == Role.Viewer) { Refuse(p, id, "viewers don't edit"); return; }
        Command cmd;
        try { cmd = Command.FromValue(m.Get("cmd")); }
        catch (Exception x) when (Disk.Unreadable(x)) { Refuse(p, id, "unreadable edit: " + x.Message); return; }
        OpenScenes(Kernel, m.Get("cmd"));
        RememberStarts();
        if (TouchesFiles(cmd)) RememberFiles(m.Get("cmd"));
        Entry e;
        try { e = Kernel.ApplyShared(cmd, Who.Peer, $"{p.Name}: {label}"); }
        catch (CommandError ce) { Refuse(p, id, $"\"{label}\" can't apply: {ce.Message}"); return; }
        string why = Allowed(p, e);
        if (why != null)
        {
            try { Kernel.ApplyShared(e.Inverse, Who.Peer, "refused: " + label, timeline: false); }
            catch (CommandError ce) { Kettle.Log.Error($"\"{label}\" by {p.Name} was refused ({why}) but couldn't be taken back here: {ce.Message}"); }
            Refuse(p, id, why);
            return;
        }
        AfterApply(e);
        var op = new Op { Seq = ++Seq, By = p, Id = id, Label = label, Name = label, Entry = e };
        ops.Add(op);
        p.Undo.Add(op); p.Redo.Clear();
        p.Edits++;
        Taken(p, id);   // on disk before anyone hears of it: a host killed now still knows it has this edit
        Broadcast(OpMessage(op));
    }

    /// <summary>Why this person may not make this edit (null if they may): another's lock, or an agent's folders.</summary>
    string Allowed(Person p, Entry e)
    {
        foreach (var d in e.Deltas)
        {
            if (!d.Object.IsNone && locks.TryGetValue(d.Object, out var holder) && holder != p)
                return $"{Kernel.Workspace.Scenes.GetValueOrDefault(d.Scene)?.Data.PathOf(d.Object) ?? d.Object.ToString()} is being edited by {holder.Name}";
            if (p.Role == Role.Agent && d.Scene != null && !p.Folders.Any(f => d.Scene.StartsWith(f, StringComparison.Ordinal)))
                return $"{p.Name} may only edit in {string.Join(", ", p.Folders)}";
            if (IsFile(d) && (LockedByOther(p, d.Path) ?? LockedByOther(p, d.OldPath)) is { } locked)
                return locked;
            if (p.Role == Role.Agent && IsFile(d) && !(In(p, d.Path) && (d.OldPath == null || In(p, d.OldPath))))
                return $"{p.Name} may only change files in {string.Join(", ", p.Folders)}";
        }
        return null;
    }

    string LockedByOther(Person p, string path) => path != null && fileLocks.TryGetValue(path, out var holder) && holder != p
        ? $"{path} is locked by {holder.Name} (Git LFS)" : null;

    /// <summary>A person took (or gave back) a file's hard lock in their own copy; the session shares it and refuses
    /// others' file commands on it. Locks stay when their holder leaves: they live in Git LFS.</summary>
    void FileLock(Person p, Value m)
    {
        string path = S(m, "path");
        bool on = m.Get("on") is { Kind: ValueKind.Bool } b && b.AsBool;
        if (p.Role == Role.Viewer) { Refuse(p, -1, "viewers don't lock"); return; }
        if (string.IsNullOrEmpty(path)) { Refuse(p, -1, "which file?"); return; }
        fileLocks.TryGetValue(path, out var holder);
        if (on)
        {
            if (holder != null && holder != p) { Refuse(p, -1, $"{path} is locked by {holder.Name} (Git LFS)"); return; }
            fileLocks[path] = p;
            Tell($"{p.Name} locked {path}");
        }
        else
        {
            if (holder != p && !(holder != null && p.Role == Role.Owner)) { Refuse(p, -1, holder == null ? $"{path} isn't locked" : $"{path} is {holder.Name}'s lock"); return; }
            fileLocks.Remove(path);
            Tell($"{p.Name} unlocked {path}");
        }
        SendFileLocks();
    }

    static bool In(Person p, string path) => p.Folders.Any(f => path.StartsWith(f, StringComparison.Ordinal));
    static bool IsFile(Delta d) => d.Kind is DeltaKind.FileCreated or DeltaKind.FileDeleted or DeltaKind.FileMoved;
    static bool Overlap(Op a, Op b) => a.Entry.Keys.Any(k => b.Entry.Keys.Any(k2 => Delta.Overlaps(k, k2)));
    internal static bool TouchesFiles(Command c) => Touches(c, x => x.Op.StartsWith("file-", StringComparison.Ordinal));

    /// <summary>File commands change the disk at once: the server saves right after (as a kernel does on its own, which
    /// keeps the index in step with the disk), and remembers the paths so late joiners get those files.</summary>
    void AfterApply(Entry e)
    {
        bool files = false;
        foreach (var d in e.Deltas)
        {
            if (!IsFile(d)) continue;
            files = true;
            filesTouched.Add(d.Path);
            if (d.OldPath != null) filesTouched.Add(d.OldPath);
        }
        if (files) Kernel.SaveFiles();   // the index; the scenes aren't written (megabytes on a big one)
    }

    /// <summary>The files the session's file commands changed, as they are now (for a joiner who gets a snapshot).</summary>
    /// <summary>The saved data as it is now: the files file commands touched, and every open scene in full.</summary>
    void Everything(List<(string, Value)> welcome)
    {
        welcome.Add(("files", FilesNow()));
        welcome.Add(("scenes", Value.Object(Kernel.Workspace.Scenes.Values.Select(d => new KeyValuePair<string, Value>(d.Path, Value.Of(SceneFormat.Write(d.Data, Kernel.Workspace.Files.PathOf)))).ToList())));
    }

    /// <summary>A newcomer whose copy didn't start where the session did: everything, as a welcome of its own.</summary>
    void Full(Person p)
    {
        FullWelcomes++;
        var welcome = new List<(string, Value)>
        {
            ("person", Value.Of(p.Id)), ("role", Value.Of(p.Role.ToString().ToLowerInvariant())), ("seq", Value.Of(Seq)),
            ("lastId", Value.Of(p.LastId)), ("name", Value.Of(p.Name)), ("project", Value.Of(Kernel.Project?.Name)),
            ("epoch", Value.Of(Epoch)),
            ("checkpoints", Value.Object(checkpoints.Select(c => new KeyValuePair<string, Value>(c.Key, Value.Of(c.Value))).ToList())),
        };
        Everything(welcome);
        p.Wire.Send(Msg("welcome", welcome.ToArray()));
    }

    /// <summary>Newcomers whose copy differed from the session's start, so were sent everything.</summary>
    public int FullWelcomes { get; private set; }

    Value FilesNow()
    {
        var w = Kernel.Workspace;
        var list = new List<Value>();
        foreach (var path in filesTouched)
        {
            if (w.Files.Get(path) is not { } f) { list.Add(Value.Object(("path", Value.Of(path)), ("exists", Value.Of(false)))); continue; }
            byte[] bytes;
            try { bytes = Disk.Read(w.Abs(path), path); }
            catch (CommandError e) { Tell($"a newcomer goes without {path}: {e.Message}"); continue; }   // theirs stays as it is
            list.Add(Value.Object(("path", Value.Of(path)), ("exists", Value.Of(true)), ("id", Value.Of(f.Id.ToString())),
                ("labels", Value.Array(f.Labels.Select(Value.Of))), ("bytes", Value.Of(Convert.ToBase64String(bytes)))));
        }
        return Value.Array(list);
    }

    /// <summary>Opens the project's scenes an edit names that aren't open here yet: each person edits the scene they have
    /// open, and the server (or another's copy) may have only the start scene open. Only scenes in the project's file
    /// index: an edit can't make anyone open a path of its choosing.</summary>
    internal static void OpenScenes(Kernel k, Value v)
    {
        if (v == null) return;
        if (v.Kind == ValueKind.Array) { foreach (var x in v.Items) OpenScenes(k, x); return; }
        if (v.Kind != ValueKind.Object) return;
        foreach (var (key, x) in v.Members)
        {
            if (key == "scene" && x.Kind == ValueKind.String)
            {
                string path = x.AsString;
                if (k.Workspace.Scenes.ContainsKey(path) || k.Workspace.Files.Get(path) == null) continue;
                try { k.Workspace.Open(path); }
                catch (Exception e) when (e is CommandError or FormatException) { Kettle.Log.Warn($"{path} can't be opened: {e.Message}"); }   // the edit is then refused: it isn't open
            }
            else OpenScenes(k, x);
        }
    }

    static bool Touches(Command c, Func<Command, bool> what) => what(c) || (c is Group g && g.Commands.Any(x => Touches(x, what)));

    void UndoRedo(Person p, bool undo)
    {
        var stack = undo ? p.Undo : p.Redo;
        if (stack.Count == 0) { Refuse(p, -1, undo ? "nothing of yours to undo" : "nothing of yours to redo"); return; }
        var target = stack[^1];
        // as the kernel's undo mine: when someone else has since changed what it changed, yours is put back over theirs
        // all the same (a normal edit in the order, which they see), and you're told who had changed it since
        var later = ops.Where(o => o.Seq > target.Seq && o.By != p && !o.TakenBack && Overlap(o, target)).Select(o => o.By.Name).Distinct().ToList();
        Entry e;
        string label = (undo ? "undo " : "redo ") + target.Name;
        // redoing an undo is the edit it undid, again (so yours comes back even if others changed it in between)
        var command = !undo && target.Undid ? target.UndoOf.Entry.Forward : target.Entry.Inverse;
        try { e = Kernel.ApplyShared(command, Who.Peer, $"{p.Name}: {label}"); }
        catch (CommandError ce) { Refuse(p, -1, $"can't {(undo ? "undo" : "redo")} \"{target.Name}\": {ce.Message}"); return; }
        AfterApply(e);
        stack.RemoveAt(stack.Count - 1);
        target.TakenBack = true;
        if (target.Parts != null) foreach (var part in target.Parts) part.TakenBack = undo;
        // the op that undoes is itself what redo takes back (and the op that redoes, what undo takes back)
        var op = new Op { Seq = ++Seq, By = p, Id = acting, Label = label, Name = target.Name, Entry = e, UndoOf = target, Undid = undo };
        ops.Add(op);
        (undo ? p.Redo : p.Undo).Add(op);
        Broadcast(OpMessage(op));
        if (later.Count > 0) p.Wire?.Send(Msg("note", ("text", Value.Of($"{label} · {string.Join(" and ", later)} had changed it since"))));
    }

    /// <summary>A burst of one person's edits made one step (a voice or AI tool's "rounder… a bit more… no, back"):
    /// their edits since their own op number <c>from</c>, at the top of their undo, become one entry there, so one undo
    /// takes them all back and one redo puts them back. Nothing is applied again: the order everyone has stays as it is.
    /// Refused when an undo or redo of theirs came in between (those stay steps of their own).</summary>
    void Squash(Person p, Value m)
    {
        long from = m.Get("from") is { Kind: ValueKind.Number } first ? (long)first.AsNumber : 0;
        string label = S(m, "label") is { Length: > 0 } l ? l : "edits";
        if (p.Role == Role.Viewer) { Refuse(p, -1, "viewers don't edit"); return; }
        // where the burst starts in the order: their first edit from `from` on (it may since have been undone; redo
        // and undo ops carry no edit number of their own, so the order, not the number, finds what's after it)
        long start = long.MaxValue;
        foreach (var o in ops) if (o.By == p && o.Id >= from) { start = o.Seq; break; }
        int i = start == long.MaxValue ? -1 : p.Undo.FindIndex(o => o.Seq >= start);
        if (i < 0) { Refuse(p, -1, $"nothing of yours to make one step since your edit {from}"); return; }
        var parts = p.Undo.GetRange(i, p.Undo.Count - i);
        if (parts.Any(o => o.UndoOf != null || o.Parts != null))
        {
            Refuse(p, -1, "an undo, redo or group of yours came in between: group only plain edits (start the group after it)");
            return;
        }
        if (parts.Count < 2)
        {
            // one edit is one step already: renamed, and answered (to them) so the request is done
            parts[0].Name = label;
            p.Wire?.Send(Msg("grouped", ("by", Value.Of(p.Id)), ("label", Value.Of(label)), ("count", Value.Of(1)),
                ("from", Value.Of(parts[0].Seq)), ("to", Value.Of(parts[0].Seq)), ("parts", Value.Array(new[] { Value.Of(parts[0].Seq) })), ("id", Value.Of(acting))));
            return;
        }
        var e = new Entry
        {
            Seq = parts[^1].Entry.Seq, Kind = EntryKind.Shared, Who = Who.Peer, Label = label, Time = parts[^1].Entry.Time,
            Forward = new Group(label, parts.Select(o => o.Entry.Forward).ToList()),
            Inverse = new Group(label, parts.AsEnumerable().Reverse().Select(o => o.Entry.Inverse).ToList()),
            Deltas = parts.SelectMany(o => o.Entry.Deltas).ToList(),
            Keys = parts.SelectMany(o => o.Entry.Keys ?? []).ToHashSet(),
        };
        e.Reverse = e.Inverse;
        var op = new Op { Seq = parts[0].Seq, By = p, Id = parts[^1].Id, Label = label, Name = label, Entry = e, Parts = parts };
        p.Undo.RemoveRange(i, parts.Count);
        p.Undo.Add(op);
        p.Redo.Clear();   // as any new step does
        // the server's own feed: the parts are one line there too
        var entries = parts.Select(o => o.Entry).ToHashSet();
        Kernel.Feed.Fold(entries.Contains, _ => new Entry
        {
            Seq = e.Seq, Kind = EntryKind.Do, Who = e.Who, Label = $"{p.Name}: {label}", Time = e.Time, Forward = e.Forward,
            Deltas = e.Deltas, Keys = e.Keys,
        });
        Broadcast(Msg("grouped", ("by", Value.Of(p.Id)), ("label", Value.Of(label)), ("count", Value.Of(parts.Count)),
            ("from", Value.Of(parts[0].Seq)), ("to", Value.Of(parts[^1].Seq)),
            ("parts", Value.Array(parts.Select(o => Value.Of(o.Seq)))), ("id", Value.Of(acting))));
    }

    // ---- checkpoints, back and revert ----

    /// <summary>A named place in the shared order, for everyone. Setting a name again moves it.</summary>
    void Checkpoint(Person p, Value m)
    {
        string name = S(m, "name");
        if (p.Role == Role.Viewer) { Refuse(p, -1, "viewers don't set checkpoints"); return; }
        if (string.IsNullOrWhiteSpace(name)) { Refuse(p, -1, "a checkpoint needs a name"); return; }
        checkpoints[name] = Seq;
        Tell($"{p.Name} set checkpoint \"{name}\" at #{Seq}");
        Broadcast(Msg("checkpoint", ("name", Value.Of(name)), ("seq", Value.Of(Seq)), ("by", Value.Of(p.Id)), ("id", Value.Of(acting))));
    }

    /// <summary>Takes back every edit of this person's since the checkpoint, as one op (one redo puts them all back).
    /// Like undo it never takes back another's edit, and is refused when someone else has since changed the same thing.</summary>
    void Back(Person p, Value m)
    {
        string name = S(m, "name");
        if (p.Role == Role.Viewer) { Refuse(p, -1, "viewers don't edit"); return; }
        if (name == null || !checkpoints.TryGetValue(name, out long at)) { Refuse(p, -1, $"no checkpoint \"{name}\" in this session"); return; }
        int from = p.Undo.FindIndex(o => o.Seq > at);      // the stack is in order, so the rest are all after it
        if (from < 0) { Refuse(p, -1, $"nothing of yours to take back since \"{name}\""); return; }
        var targets = p.Undo.GetRange(from, p.Undo.Count - from);
        var later = ops.Where(o => o.By != p && !o.TakenBack && targets.Any(t => o.Seq > t.Seq && Overlap(o, t))).ToList();
        if (later.Count > 0)
        {
            Refuse(p, -1, $"can't go back to \"{name}\": {string.Join(", ", later.Select(o => o.By.Name).Distinct())} changed the same thing since");
            return;
        }
        var inverses = new List<Command>(targets.Count);
        for (int i = targets.Count - 1; i >= 0; i--) inverses.Add(targets[i].Entry.Inverse);
        string label = $"back to \"{name}\"";
        Entry e;
        try { e = Kernel.ApplyShared(new Group(label, inverses), Who.Peer, $"{p.Name}: {label}"); }
        catch (CommandError ce) { Refuse(p, -1, $"can't go back to \"{name}\": {ce.Message}"); return; }
        AfterApply(e);
        p.Undo.RemoveRange(from, targets.Count);
        foreach (var t in targets) t.TakenBack = true;
        var op = new Op { Seq = ++Seq, By = p, Id = acting, Label = $"{label} ({targets.Count} edit{(targets.Count == 1 ? "" : "s")})", Name = label, Entry = e, UndoOf = targets[^1] };
        ops.Add(op);
        p.Redo.Add(op);
        Broadcast(OpMessage(op));
    }

    /// <summary>Takes back one earlier op (by its number in the shared order) and keeps the later ones, as a new op that
    /// undo takes back. Yours, or anyone's for the owner; refused when a later op changed the same thing.</summary>
    void Revert(Person p, Value m)
    {
        long seq = m.Get("seq") is { Kind: ValueKind.Number } n ? (long)n.AsNumber : -1;
        if (p.Role == Role.Viewer) { Refuse(p, -1, "viewers don't edit"); return; }
        var target = ops.FirstOrDefault(o => o.Seq == seq);
        if (target == null) { Refuse(p, -1, $"#{seq} isn't an edit in this session"); return; }
        var author = target.By;
        if (author != p && p.Role != Role.Owner) { Refuse(p, -1, $"#{seq} is {author.Name}'s: only they or the owner revert it"); return; }
        int at = author.Undo.IndexOf(target);
        if (at < 0) { Refuse(p, -1, $"#{seq} isn't in effect (it was undone or reverted)"); return; }
        var later = ops.Where(o => o.Seq > seq && !o.TakenBack && Overlap(o, target)).ToList();
        if (later.Count > 0)
        {
            Refuse(p, -1, $"#{seq} can't be reverted alone: later edit{(later.Count == 1 ? "" : "s")} {string.Join(", ", later.Select(o => "#" + o.Seq))} changed the same thing");
            return;
        }
        string label = $"revert #{seq} ({target.Name})";
        Entry e;
        try { e = Kernel.ApplyShared(target.Entry.Inverse, Who.Peer, $"{p.Name}: {label}"); }
        catch (CommandError ce) { Refuse(p, -1, $"can't revert #{seq}: {ce.Message}"); return; }
        AfterApply(e);
        author.Undo.RemoveAt(at);
        target.TakenBack = true;
        var op = new Op { Seq = ++Seq, By = p, Id = acting, Label = label, Name = label, Entry = e, UndoOf = target };
        ops.Add(op);
        p.Undo.Add(op); p.Redo.Clear();
        p.Edits++;
        Broadcast(OpMessage(op));
    }

    void Lock(Person p, Value m, bool on)
    {
        if (!ObjectId.TryParse(S(m, "object"), out var id)) { Refuse(p, -1, "which object?"); return; }
        if (on)
        {
            if (p.Role is Role.Viewer) { Refuse(p, -1, "viewers don't lock"); return; }
            if (locks.TryGetValue(id, out var holder) && holder != p) { Refuse(p, -1, $"already being edited by {holder.Name}"); return; }
            locks[id] = p;
        }
        else if (locks.TryGetValue(id, out var holder) && holder == p) locks.Remove(id);
        SendLocks();
    }

    // ---- sending ----

    static readonly Value Beat = Msg("beat");

    static Value OpMessage(Op o) => Msg("op", ("seq", Value.Of(o.Seq)), ("by", Value.Of(o.By.Id)), ("id", Value.Of(o.Id)),
        ("label", Value.Of(o.Label)), ("cmd", o.Entry.Forward.ToValue()));

    void SendPeople() => Broadcast(Msg("people", ("people", Value.Array(people.Select(p => Value.Object(
        ("person", Value.Of(p.Id)), ("role", Value.Of(p.Role.ToString().ToLowerInvariant())), ("online", Value.Of(p.Online)), ("edits", Value.Of(p.Edits)),
        ("folders", Value.Array(p.Folders.Select(Value.Of)))))))));

    void SendLocks() => Broadcast(Msg("locks", ("locks", Value.Object(locks.Select(l => new KeyValuePair<string, Value>(l.Key.ToString(), Value.Of(l.Value.Id))).ToList()))));

    void SendFileLocks() => Broadcast(Msg("filelocks", ("locks", Value.Object(fileLocks.Select(l => new KeyValuePair<string, Value>(l.Key, Value.Of(l.Value.Id))).ToList()))));

    void Broadcast(Value m) { foreach (var p in people) p.Wire?.Send(m); }

    void Tell(string s) => Said?.Invoke(s);

    internal static Value Msg(string type, params (string, Value)[] fields)
    {
        var all = new (string, Value)[fields.Length + 1];
        all[0] = ("t", Value.Of(type));
        fields.CopyTo(all, 1);
        return Value.Object(all);
    }

    static string[] Strings(Value list) => list.Items.Where(x => x.Kind == ValueKind.String).Select(x => x.AsString).ToArray();

    internal static string S(Value m, string key) => m.Get(key) is { Kind: ValueKind.String } v ? v.AsString : null;

    public string Describe() => string.Create(CultureInfo.InvariantCulture,
        $"{Seq} edits in order, {people.Count(p => p.Online)} here ({string.Join(", ", people.Where(p => p.Online).Select(p => $"{p.Name} {p.Role.ToString().ToLowerInvariant()}"))}), {locks.Count} locks, {Refused} refused");

    public void Dispose()
    {
        SaveResends();
        // "again": the host may start it again, so clients keep trying (quietly) rather than give up
        foreach (var p in people) { p.Wire?.Send(Msg("bye", ("why", Value.Of("the host stopped the session")), ("again", Value.Of(true)))); p.Unwire(); }
        foreach (var (w, _) in waiting) w.Dispose();
    }
}
