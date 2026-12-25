using System.Globalization;

namespace Kettle.Kernel;

/// <summary>
/// One person's side of a shared session: their own kernel (their own copy of the project, their own game), joined
/// to a <see cref="SessionServer"/>. Their edits apply at once and go to the server; edits that landed first are
/// slipped in underneath them (their pending edits are taken off, the others' applied, theirs put back on top), so
/// everyone ends in the server's order. Undo and redo go to the server and take back only this person's edits.
/// </summary>
public sealed class SessionClient : IDisposable
{
    public readonly Kernel Kernel;
    /// <summary>Who this is in the session (an invite with a name decides it).</summary>
    public string Name { get; private set; }
    public Role Role { get; private set; }
    readonly string[] folders;
    readonly string token, instance = Convert.ToHexStringLower(System.Security.Cryptography.RandomNumberGenerator.GetBytes(8));
    IWire wire;

    /// <summary>Makes a new link to the server (on another thread). When set, a dropped link is redialled by itself
    /// (after 0.25 s, doubling to 5 s) and the client catches up: the edits it missed come in and its own offline
    /// edits go out on top.</summary>
    public Func<IWire> Redial;
    Task<IWire> dialing;
    long nextDial, heard, beatSent;
    int dialDelay;
    bool leaving, everWelcomed;
    /// <summary>Links made again after a drop.</summary>
    public int Reconnects { get; private set; }
    /// <summary>Why the last redial failed (null once one works).</summary>
    public string DialError { get; private set; }
    /// <summary>How long the server may stay silent before the link is taken as dropped (it answers each beat).</summary>
    public int SilenceMs = 20000;
    public int BeatMs = 2000;
    /// <summary>The project the server holds, from its welcome.</summary>
    public string Project { get; private set; }
    /// <summary>The run of the session last welcomed by (a restarted host starts a new one).</summary>
    string epoch;
    /// <summary>Times this copy found the host had restarted the session.</summary>
    public int Restarts { get; private set; }

    // ---- what the person is told about the link (the editor shows these as they come) ----

    public const string LostLink = "Lost the link to the session: reconnecting. Your edits wait and go out once it's back";
    public const string HostStopped = "The host stopped the session: reconnecting when it's back. Your edits wait";
    public const string BackIn = "Back in the session";
    public const string HostRestarted = "The host restarted the session";
    /// <summary>The session went quiet (a sleeping laptop, a dead network): a message starting so.</summary>
    public const string WentQuiet = "The session went quiet";
    /// <summary>True for a message about the link itself (lost, quiet, back, restarted), which an editor shows plainly.</summary>
    public static bool AboutTheLink(string message) => message != null && (message.StartsWith(LostLink, StringComparison.Ordinal)
        || message.StartsWith(HostStopped, StringComparison.Ordinal) || message.StartsWith(BackIn, StringComparison.Ordinal)
        || message.StartsWith(HostRestarted, StringComparison.Ordinal) || message.StartsWith(WentQuiet, StringComparison.Ordinal));
    bool lostSaid;

    // Waits: a file command, which changes the disk; it applies here only once it comes back in its place (so files
    // aren't taken off and put back each time someone else's edit slips in underneath)
    /// <summary>An edit of this person's the server hasn't answered yet; or (<see cref="Control"/>) an undo, redo,
    /// checkpoint, back, revert or group: numbered with the edits, kept and sent again the same way, so a link that dies
    /// under one doesn't lose it, and the server skips one it already took.</summary>
    sealed class Pending { public long Id, Entry = -1; public Command Command, Inverse; public string Label; public bool Applied, Waits; public Value Control; }
    readonly List<Pending> pending = new();
    long nextId;

    /// <summary>The last number in the shared order this kernel has applied.</summary>
    public long Seq { get; private set; } = -1;
    /// <summary>This copy differed from where the session started, so it was sent the scenes in full.</summary>
    public bool StartedElsewhere { get; private set; }

    /// <summary>Whether this copy's scenes and files are as the session's were when it started (the hashes the welcome
    /// gives). Nothing pending here either: those edits were made on top of something else.</summary>
    bool AsStarted(Value start)
    {
        if (pending.Count > 0) return false;
        try
        {
            foreach (var (path, hash) in start.Get("scenes").Members)
            {
                if (Kernel.Workspace.Files.Get(path) == null && !Kernel.Workspace.Scenes.ContainsKey(path)) return false;
                var d = Kernel.Workspace.Scenes.TryGetValue(path, out var open) ? open : Kernel.Workspace.Open(path);
                if (SessionServer.SceneHash(Kernel, d) != hash.AsString) return false;
            }
            foreach (var (path, hash) in start.Get("files").Members)
                if (SessionServer.FileHash(Kernel, path) != hash.AsString) return false;
            return true;
        }
        catch (Exception e) when (Disk.Unreadable(e)) { return false; }
    }
    public bool Welcomed { get; private set; }
    public int PendingCount => pending.Count;
    /// <summary>Refusals and notices from the server, oldest first (the host shows and clears them).</summary>
    public readonly List<string> Messages = new();
    public readonly Dictionary<string, (Role role, bool online, int edits)> People = new();
    public readonly Dictionary<string, Value> Presence = new();
    public readonly Dictionary<ObjectId, string> Locks = new();
    /// <summary>The session's checkpoints: name → the place in the shared order it was set at.</summary>
    public readonly Dictionary<string, long> Checkpoints = new();
    /// <summary>Hard locks on files (Git LFS): path → who holds it.</summary>
    public readonly Dictionary<string, string> FileLocks = new();
    public string Ended { get; private set; }
    long pingSent, pongGot;

    public SessionClient(Kernel kernel, IWire wire, string name, Role role = Role.Editor, string[] folders = null, string token = null)
    {
        Kernel = kernel; Name = name; Role = role; this.folders = folders ?? Array.Empty<string>(); this.token = token;
        Kernel.Through = Run;   // shells, scripts and the command bar all go through the session
        Kernel.Session = this;
        Connect(wire);
    }

    /// <summary>(Re)connects: says hello with what it has, and after the welcome resends what's still pending.</summary>
    public void Connect(IWire w)
    {
        wire?.Dispose();
        wire = w;
        Welcomed = false;
        heard = beatSent = Environment.TickCount64;
        var hello = new List<(string, Value)> { ("name", Value.Of(Name)), ("role", Value.Of(Role.ToString().ToLowerInvariant())), ("instance", Value.Of(instance)) };
        if (token != null) hello.Add(("token", Value.Of(token)));
        if (folders.Length > 0) hello.Add(("folders", Value.Array(folders.Select(Value.Of))));
        if (Seq >= 0) { hello.Add(("since", Value.Of(Seq))); hello.Add(("epoch", Value.Of(epoch))); }
        wire.Send(SessionServer.Msg("hello", hello.ToArray()));
    }

    public bool Connected => wire != null && wire.Open && Ended == null;

    /// <summary>Connected and welcomed on this link: what this person does may go out now. Before the welcome, an edit
    /// waits (the welcome sends what's pending, in order: one sent ahead would make the server skip the older ones as
    /// resends), and undo, redo and the like say they're offline.</summary>
    bool Ready => Connected && Welcomed;
    /// <summary>The link dropped and is being made again (edits made meanwhile wait and go out once back).</summary>
    public bool Offline => Ended == null && !leaving && (wire == null || !wire.Open);

    // ---- this person's lines ----

    /// <summary>Runs a command-language line in the session: edits apply here at once and go to the server; undo and
    /// redo go to the server; saving saves here (and, for owners and editors, the shared project).</summary>
    public Answer Run(string line, Who who)
    {
        string verb = line.TrimStart().Split(' ', 2)[0];
        switch (verb)
        {
            case "play" or "stop" when line.Trim() == verb:
                // the session's Play and Stop: everyone's game, not just this copy's
                if (Role == Role.Viewer) return Answer.No("viewers watch: they don't play or stop the session");
                if (!Ready) return Answer.No($"offline: {verb} needs the session (reconnecting)");
                SendPlay(verb == "play" ? "run" : "halt");
                return Answer.Yes($"{verb} sent (for everyone)");
            case "undo" or "redo":
                if (line.Trim() != verb && line.Trim() != verb + " mine") return Answer.No(verb + " takes nothing in a shared session (it is yours only already)");
                if (Role == Role.Viewer) return Answer.No("viewers don't edit");
                SendControl(verb);
                return Answer.Yes(Ready ? $"{verb} sent (yours only)" : $"{verb} waits for the session, after your edits (yours only)");
            case "checkpoint" or "back":
            {
                string name = line.TrimStart()[verb.Length..].Trim();
                if (name.Length >= 2 && name[0] == '"' && name[^1] == '"') name = name[1..^1];
                if (name.Length == 0) return Answer.No($"{verb} takes a checkpoint's name");
                if (Role == Role.Viewer) return Answer.No("viewers don't edit");
                if (!Ready) return Answer.No($"offline: {verb} needs the session (reconnecting)");
                SendControl(verb, ("name", Value.Of(name)));
                return Answer.Yes(verb == "back" ? $"back to \"{name}\" sent (your edits since it only)" : $"checkpoint \"{name}\" sent (for everyone)");
            }
            case "file" when line.TrimStart().Split(' ', 3) is [_, "lock" or "unlock", _]:
                return LockFile(line.TrimStart().Split(' ', 3));
            case "revert":
            {
                string t = line.TrimStart()[verb.Length..].Trim().TrimStart('#');
                if (!long.TryParse(t, NumberStyles.None, CultureInfo.InvariantCulture, out long seq)) return Answer.No("revert takes an edit's number in the session (#12)");
                if (Role == Role.Viewer) return Answer.No("viewers don't edit");
                if (!Ready) return Answer.No("offline: revert needs the session (reconnecting)");
                SendControl("revert", ("seq", Value.Of(seq)));
                return Answer.Yes($"revert #{seq} sent");
            }
            case "save":
            {
                if (line.Trim() != "save") break;   // `save checkpoint` is git's
                int n;
                try { n = Kernel.Save(); }
                catch (CommandError e) { return Answer.No(e.Message); }
                if (Role is Role.Owner or Role.Editor) wire.Send(SessionServer.Msg("save"));
                return Answer.Yes($"saved {n} file{(n == 1 ? "" : "s")} here" + (Role is Role.Owner or Role.Editor ? "; the shared project too" : ""));
            }
        }
        if (Role == Role.Viewer && IsEdit(verb)) return Answer.No("viewers don't edit");
        int before = Kernel.History.Timeline.Count;
        var a = Kernel.RunHere(line, who);
        for (int i = before; i < Kernel.History.Timeline.Count; i++)
        {
            var e = Kernel.History.Timeline[i];
            if (e.Kind != EntryKind.Do) continue;
            var p = new Pending { Id = ++nextId, Entry = e.Seq, Command = e.Forward, Inverse = e.Inverse, Label = e.Label, Applied = true };
            if (SessionServer.TouchesFiles(e.Forward))
            {
                // off again until it comes back in its place; a file another program has just opened can't be: it stays as
                // it is here, as any other edit does
                try
                {
                    Kernel.ApplyShared(e.Inverse, Who.Peer, "(waits) " + e.Label, timeline: false);
                    SaveFiles();
                    p.Applied = false; p.Waits = true;
                }
                catch (CommandError) { }
            }
            pending.Add(p);
            if (Ready) Send(p);   // else the welcome sends it, after the older ones
        }
        if (verb is "select") PresentSelection();
        return a;
    }

    /// <summary>This copy's own number for its next edit: a burst that starts now begins there (<see cref="Group"/>).</summary>
    public long NextEdit => nextId + 1;

    /// <summary>Makes this person's edits from <paramref name="from"/> (a <see cref="NextEdit"/> taken earlier) one step
    /// in their undo, labelled: one undo takes the burst back. The server answers with a "grouped" message (or a refusal).</summary>
    public Answer Group(long from, string label)
    {
        if (Role == Role.Viewer) return Answer.No("viewers don't edit");
        if (!Ready) return Answer.No("offline: grouping needs the session (reconnecting)");
        if (from > nextId) return Answer.Yes("no edits since the group began: nothing to group");
        SendControl("squash", ("from", Value.Of(from)), ("label", Value.Of(label)));
        return Answer.Yes($"edits {from}–{nextId} of yours sent to be one step, \"{label}\"");
    }

    /// <summary><c>file lock PATH</c> / <c>file unlock PATH</c>: a hard lock through Git LFS in this copy (this person's
    /// own credentials), then shared with the session.</summary>
    Answer LockFile(string[] words)
    {
        bool on = words[1] == "lock";
        string path = words[2].Trim();
        if (path.Length >= 2 && path[0] == '"' && path[^1] == '"') path = path[1..^1];
        if (Role == Role.Viewer) return Answer.No("viewers don't lock");
        if (!Connected) return Answer.No($"offline: file {words[1]} needs the session (reconnecting)");
        string root = Kernel.Workspace.Root;
        if (root == null) return Answer.No("this copy has no folder");
        FileLocks.TryGetValue(path, out string holder);
        if (on)
        {
            if (holder != null && holder != Name) return Answer.No($"{path} is locked by {holder} (Git LFS)");
            if (!SessionLocks.Lockable(root, path)) return Answer.No($"{path} isn't in Git LFS: only binary files lock (text files merge); see .gitattributes");
            if (holder == null && SessionLocks.Lock(root, path) is { } why) return Answer.No($"git lfs lock {path}: {why}");
        }
        else
        {
            if (holder == null) return Answer.No($"{path} isn't locked");
            if (holder != Name && Role != Role.Owner) return Answer.No($"{path} is {holder}'s lock");
            if (holder == Name && SessionLocks.Unlock(root, path) is { } why) return Answer.No($"git lfs unlock {path}: {why}");
        }
        wire.Send(SessionServer.Msg("filelock", ("path", Value.Of(path)), ("on", Value.Of(on))));
        return Answer.Yes(on ? $"locked {path} (Git LFS): nobody else can change it until you unlock it" : $"unlocked {path}");
    }

    static bool IsEdit(string verb) => verb is "create" or "place" or "delete" or "rename" or "active" or "reparent" or "move" or "add" or "remove" or "set" or "clear" or "begin" or "end" or "file" or "restore";

    /// <summary>After a file command: saves, as a kernel does on its own (the index stays in step with the disk).</summary>
    void SaveFiles() => Kernel.SaveFiles();   // a file edit is on disk already: the index follows, the scenes aren't written

    void Send(Pending p) => wire.Send(p.Control ?? SessionServer.Msg("op", ("id", Value.Of(p.Id)), ("label", Value.Of(p.Label)), ("cmd", p.Command.ToValue())));

    /// <summary>Sends a session command (undo, redo, checkpoint …) numbered with the edits and kept until it's answered
    /// (an op, a checkpoint or grouped message, or a refusal, carrying its number).</summary>
    void SendControl(string verb, params (string, Value)[] fields)
    {
        var p = new Pending { Id = ++nextId, Label = verb, Waits = true };
        p.Control = SessionServer.Msg(verb, fields.Prepend(("id", Value.Of(p.Id))).ToArray());
        pending.Add(p);
        if (Ready) Send(p);
    }

    void Answered(Value m)
    {
        if (m.Get("id") is not { Kind: ValueKind.Number } n || SessionServer.S(m, "by") != Name) return;
        long id = (long)n.AsNumber;
        int i = pending.FindIndex(p => p.Id == id);
        if (i >= 0) pending.RemoveAt(i);   // a control: nothing of its own applied here
    }

    /// <summary>Shares what this person has selected, where their camera is and whom they follow; and, if given, their
    /// pointer (a ray or a hit point), the field they're editing (<see cref="Editing"/>) and an agent's working area (a
    /// box or object ids). The shapes of camera, pointer and area are the editor's: they're passed on as they are.
    /// Send it when something changes, not every frame.</summary>
    public void Present(Value camera = null, string follow = null, Value pointer = null, Value editing = null, Value area = null,
        string scene = null, string mode = null, string doing = null, double? progress = null)
    {
        presented = (camera, follow, pointer, editing, area, scene, mode, doing, progress);
        var m = SessionServer.Msg("presence", ("selection", Value.Array(Kernel.Selection.Selected.Select(id => Value.Of(id.ToString())))),
            ("camera", camera ?? Value.Null), ("follow", Value.Of(follow)), ("pointer", pointer ?? Value.Null), ("editing", editing ?? Value.Null),
            ("area", area ?? Value.Null), ("scene", Value.Of(scene)), ("mode", Value.Of(mode)), ("doing", Value.Of(doing)),
            ("progress", progress is double d ? Value.Of(d) : Value.Null));
        // at most PresenceEveryMs apart: a newer one replaces one still waiting, and Pump sends it when it's due
        presenceWaiting = m;
        SendPresence(Environment.TickCount64);
    }

    (Value camera, string follow, Value pointer, Value editing, Value area, string scene, string mode, string doing, double? progress) presented;

    /// <summary>The selection changed by a command line: shared with the rest as it was last presented (the camera an
    /// editor shared a moment ago stays; a tool reading this person's context still sees where they look).</summary>
    void PresentSelection()
    {
        var p = presented;
        Present(p.camera, p.follow, p.pointer, p.editing, p.area, p.scene, p.mode, p.doing, p.progress);
    }

    /// <summary>The least time between two presences sent (newer ones replace a waiting one; the last always goes).
    /// 0 (the default): each goes at once, for an app that paces its own (the editor's shell shares at most 10 a second).</summary>
    public int PresenceEveryMs;
    Value presenceWaiting;
    long presenceSent = long.MinValue / 2;

    void SendPresence(long now)
    {
        if (presenceWaiting == null || wire == null || !wire.Open || now - presenceSent < PresenceEveryMs) return;
        wire.Send(presenceWaiting);
        presenceWaiting = null;
        presenceSent = now;
    }

    // ---- playing together ----

    /// <summary>The session's play state, as the server last said (see <see cref="PlayChanged"/>).</summary>
    public bool Paused { get; private set; }
    public string PausedBy { get; private set; }
    /// <summary>Who drives the player (a single-player game): null, or a person's name.</summary>
    public string InputOwner { get; private set; }
    public bool HasInput => InputOwner == Name;
    /// <summary>Raised from <see cref="Pump"/> when the play state changes: (action, by, previous). The editor acts on
    /// it: "pause"/"resume"/"step" (this copy's game has already followed: the event is for a toast);
    /// "take"/"release": the input moved (previous: who had it); "state": the state on joining; "run"/"halt": someone pressed Play or Stop (this copy's game has already followed,
    /// through the kernel's own play and stop: the shell reads the state from the kernel; the event is for a toast,
    /// "Mira stopped"). A toast can name <c>by</c>.</summary>
    public event Action<string, string, string> PlayChanged;

    /// <summary>Play for everyone: every member's open scene starts from its base and runs.</summary>
    public void PlayGame() => SendPlay("run");
    /// <summary>Stop for everyone: every member's open scene back as it starts, held.</summary>
    public void StopGame() => SendPlay("halt");
    /// <summary>The session is running (someone pressed Play) or stopped, and who did it last; null until the first
    /// Play or Stop (each copy runs as it opened).</summary>
    public bool? Running { get; private set; }
    public string RunBy { get; private set; }
    /// <summary>Pause for everyone; stopped, the next Play starts paused on its first frame.</summary>
    public void Pause() => SendPlay("pause");
    /// <summary>Resume for everyone; stopped, lets go of a Pause pressed before Play.</summary>
    public void Resume() => SendPlay("resume");
    /// <summary>Step (F3) for everyone: one frame, pausing first; refused while stopped.</summary>
    public void Step() => SendPlay("step");
    /// <summary>Drive the player: the first to press Play, or a take-over from whoever has it.</summary>
    public void TakeInput() => SendPlay("take");
    public void ReleaseInput() => SendPlay("release");
    void SendPlay(string action, params (string, Value)[] more)
    {
        if (!Connected) return;
        // Play carries where this person's objects start (their "save play mode edits" preference): the run is everyone's
        if (action == "run" && Kernel.Live is { } live) more = [.. more, ("savesByDefault", Value.Of(live.SaveEditsByDefault))];
        wire.Send(SessionServer.Msg("play", [("action", Value.Of(action)), .. more]));
    }

    /// <summary>One object's "save play mode edits" for the session's run (the setting is the session's, as Play is).</summary>
    internal void SendSaveEdits(ObjectId obj, bool on) =>
        SendPlay("saves", ("object", Value.Of(obj.ToString())), ("on", Value.Of(on)));

    /// <summary>Owners: stops someone (an agent at work): sent away, and their invite revoked.</summary>
    public void Stop(string person) { if (Connected) wire.Send(SessionServer.Msg("stop", ("person", Value.Of(person)))); }

    readonly Dictionary<long, long> sessionSeq = new();
    /// <summary>The session's number for a history entry (what <c>revert #n</c> takes), or -1 when it isn't a shared
    /// edit (or hasn't come back from the server yet).</summary>
    public long SessionSeqOf(Entry e) => e != null && sessionSeq.TryGetValue(e.Seq, out long n) ? n : -1;

    /// <summary>The field being edited, for <see cref="Present"/>.</summary>
    public static Value Editing(ObjectId obj, string component, string field)
        => Value.Object(("object", Value.Of(obj.ToString())), ("component", Value.Of(component)), ("field", Value.Of(field)));

    /// <summary>Owners only, in a secure session: asks the server for a new invite. The answer lands in
    /// <see cref="Invites"/> ("kettle join ADDRESS TOKEN") or, refused, in <see cref="Messages"/>.</summary>
    public void RequestInvite(Role role = Role.Editor, string name = null, string[] folders = null)
        => wire.Send(SessionServer.Msg("invite", ("role", Value.Of(role.ToString().ToLowerInvariant())), ("name", Value.Of(name)),
            ("folders", folders == null ? Value.Null : Value.Array(folders.Select(Value.Of)))));

    /// <summary>The address others dial to join (shown in invites); the app sets it to what it connected to.</summary>
    public string Address = "<host:port>";
    /// <summary>Invites this owner asked for, newest last: "kettle join ADDRESS TOKEN", and the same as a link
    /// (<see cref="SessionInvites.Link"/>: kettle://join/ADDRESS/TOKEN) in <see cref="InviteLinks"/>.</summary>
    public readonly List<string> Invites = new(), InviteLinks = new();
    /// <summary>Each person's folders (an agent's: the scene paths it may edit; empty: everywhere).</summary>
    public readonly Dictionary<string, string[]> Folders = new();

    readonly Dictionary<long, string> madeBy = new();
    /// <summary>Who made a history entry that came from the session (<see cref="Who.Peer"/>), or null.</summary>
    /// Asked from inside <c>Feed.Changed</c> while that edit is being applied, it already names the person.
    public string MadeBy(Entry e) => e == null ? null : madeBy.TryGetValue(e.Seq, out var person) ? person : e.Who == Who.Peer ? applyingBy : null;
    string applyingBy;   // the person whose edit is being applied right now (before its entry is recorded)

    /// <summary>A soft lock while dragging or typing: others' edits to the object are refused until unlocked.</summary>
    public void Lock(ObjectId id) => wire.Send(SessionServer.Msg("lock", ("object", Value.Of(id.ToString()))));
    public void Unlock(ObjectId id) => wire.Send(SessionServer.Msg("unlock", ("object", Value.Of(id.ToString()))));

    /// <summary>Asks the server to answer once it has handled everything sent so far.</summary>
    public long Ping() { wire.Send(SessionServer.Msg("ping", ("n", Value.Of(++pingSent)))); return pingSent; }
    /// <summary>True once the server has answered every ping and nothing of ours is waiting for its place.</summary>
    public bool Settled => Welcomed && pongGot == pingSent && pending.Count == 0;

    public void Leave() { leaving = true; wire?.Send(SessionServer.Msg("bye")); wire?.Dispose(); }

    /// <summary>Drops the link as a network fault would (checks), without saying bye.</summary>
    public void Drop() => wire?.Dispose();

    // ---- the server's messages ----

    public int Pump()
    {
        int n = 0;
        long now = Environment.TickCount64;
        while (wire != null && wire.TryReceive(out var m)) { n++; heard = now; Handle(m); }
        SendPresence(now);
        if (Ended != null || leaving || wire == null) return n;
        if (!wire.Open && !everWelcomed)
        {
            // never got in: no point redialling (a secure session closes a plain link, or one without a valid invite)
            Ended = token == null ? "the server closed the link before welcoming us (a secure session needs an invite: --token)" : "the server closed the link before welcoming us";
            Messages.Add(Ended);
            return n;
        }
        if (wire.Open)
        {
            if (now - heard > SilenceMs)
            {
                Messages.Add($"{WentQuiet} for {(now - heard + 500) / 1000} s: reconnecting. Your edits wait and go out once it's back");
                lostSaid = true;
                wire.Dispose();
            }
            else if (now - beatSent >= BeatMs) { beatSent = now; wire.Send(Beat); }
        }
        if (!wire.Open && Redial != null) n += Redialling(now);
        else if (!wire.Open)
        {
            // dropped (the server let us go after a silence, or the link broke) with no way to dial again: say so, or
            // edits would go nowhere without a word
            Ended = "the link to the session dropped (and this copy can't dial it again)";
            Messages.Add(Ended);
        }
        return n;
    }

    static readonly Value Beat = SessionServer.Msg("beat");

    int Redialling(long now)
    {
        if (dialing == null)
        {
            if (now < nextDial) return 0;
            if (dialDelay == 0 && !lostSaid) Messages.Add(LostLink);
            lostSaid = true;
            var redial = Redial;
            dialing = Task.Run(redial);
            // a dial still going when this client is let go fails unseen: its error is read here, not on the finalizer
            dialing.ContinueWith(static t => _ = t.Exception, TaskContinuationOptions.OnlyOnFaulted);
            return 0;
        }
        if (!dialing.IsCompleted) return 0;
        var d = dialing;
        dialing = null;
        if (d.IsCompletedSuccessfully && d.Result != null)
        {
            Reconnects++;
            dialDelay = 0;
            DialError = null;
            Connect(d.Result);
            return 1;
        }
        DialError = d.Exception?.InnerException?.Message ?? "no link";
        dialDelay = Math.Clamp(dialDelay * 2, 250, 5000);
        nextDial = now + dialDelay;
        return 0;
    }

    void Handle(Value m)
    {
        switch (SessionServer.S(m, "t"))
        {
            case "welcome": Welcome(m); break;
            case "op": Op(m); break;
            case "refused":
            {
                long id = (long)m.Get("id").AsNumber;
                string why = SessionServer.S(m, "why");
                Messages.Add("refused: " + why);
                int i = pending.FindIndex(p => p.Id == id);
                if (i >= 0) Underneath(() => pending.RemoveAt(i));
                break;
            }
            case "people":
                People.Clear();
                Folders.Clear();
                foreach (var p in m.Get("people").Items)
                {
                    People[p.Get("person").AsString] = (Enum.Parse<Role>(p.Get("role").AsString, true), p.Get("online").AsBool, (int)p.Get("edits").AsNumber);
                    Folders[p.Get("person").AsString] = p.Get("folders") is { Kind: ValueKind.Array } f ? f.Items.Select(x => x.AsString).ToArray() : Array.Empty<string>();
                }
                break;
            case "play":
            {
                string action = SessionServer.S(m, "action");
                Paused = m.Get("paused").AsBool;
                PausedBy = SessionServer.S(m, "pausedBy");
                InputOwner = SessionServer.S(m, "input");
                bool? running = m.Get("running") is { Kind: ValueKind.Bool } rv ? rv.AsBool : null;
                RunBy = SessionServer.S(m, "runBy");
                // Play and Stop are the session's: this copy's game follows (on joining too), the kernel's own way
                if (running is bool run && Kernel.Live is { } live && (run != live.Running || action == "run"))
                {
                    if (run) live.Runtime.Paused = Paused;   // paused before Play: the run takes its first frame and holds
                    try { if (run) live.Play(Who.Peer); else live.Stop(Who.Peer); }
                    catch (CommandError ce) { Messages.Add($"{(run ? "play" : "stop")} here: {ce.Message}"); }
                }
                // Pause, Resume and Step are the session's too (stopped, Pause is pressed before Play)
                if (Kernel.Live is { } held)
                {
                    try
                    {
                        if (action == "step") held.Step(1, Who.Peer);
                        else if (Paused != held.Paused) { if (Paused) held.Pause(Who.Peer); else held.Resume(Who.Peer); }
                    }
                    catch (CommandError ce) { Messages.Add($"{action} here: {ce.Message}"); }
                }
                // each object's "save play mode edits" for the run is the session's
                if (running == true && Kernel.Live is { } saving && m.Get("savesByDefault") is { Kind: ValueKind.Bool } byDefault)
                {
                    var choices = new List<KeyValuePair<ObjectId, bool>>();
                    if (m.Get("saves") is { Kind: ValueKind.Object } saves)
                        for (int i = 0; i < saves.Count; i++)
                            if (ObjectId.TryParse(saves.KeyAt(i), out var id)) choices.Add(new(id, saves[i].AsBool));
                    saving.FollowSaveEdits(byDefault.AsBool, choices);
                }
                Running = running;
                PlayChanged?.Invoke(action, SessionServer.S(m, "by"), SessionServer.S(m, "previous"));
                break;
            }
            case "invited":
                if (SessionServer.S(m, "token") is { } token)
                {
                    // where others reach the server (it says, when it knows); else where this copy joined
                    string at = SessionServer.S(m, "at") ?? Address;
                    Invites.Add($"kettle join {at} {token}");
                    InviteLinks.Add(SessionInvites.Link(at, token));
                }
                else Messages.Add("no invite: " + SessionServer.S(m, "why"));
                break;
            case "presence": Presence[m.Get("person").AsString] = m; break;
            case "locks":
                Locks.Clear();
                foreach (var (k, v) in m.Get("locks").Members) Locks[ObjectId.Parse(k)] = v.AsString;
                break;
            case "checkpoint":
                Checkpoints[m.Get("name").AsString] = (long)m.Get("seq").AsNumber;
                // on this copy's timeline too, so History shows it and restore "name" finds it
                sessionSeq[Kernel.Checkpoint(m.Get("name").AsString, Who.Peer).Seq] = (long)m.Get("seq").AsNumber;
                Messages.Add($"{m.Get("by").AsString} set checkpoint \"{m.Get("name").AsString}\"");
                Answered(m);
                break;
            case "filelocks":
                FileLocks.Clear();
                foreach (var (k, v) in m.Get("locks").Members) FileLocks[k] = v.AsString;
                break;
            case "note": Messages.Add(SessionServer.S(m, "text")); break;
            case "grouped":
                Messages.Add((long)m.Get("count").AsNumber == 1
                    ? $"{m.Get("by").AsString}: one edit, already one step, now \"{SessionServer.S(m, "label")}\" (#{(long)m.Get("from").AsNumber})"
                    : $"{m.Get("by").AsString}: {(long)m.Get("count").AsNumber} edits are one step, \"{SessionServer.S(m, "label")}\" (#{(long)m.Get("from").AsNumber}–#{(long)m.Get("to").AsNumber})");
                FoldFeed(m);
                Answered(m);
                break;
            case "saved": Messages.Add($"{m.Get("by").AsString} saved the shared project"); break;
            case "beat": break;
            case "pong": pongGot = Math.Max(pongGot, (long)m.Get("n").AsNumber); break;
            case "bye":
                // a host stopping may start the session again: keep trying, quietly, with what's waiting kept
                if (m.Get("again") is { Kind: ValueKind.Bool, AsBool: true } && Redial != null && !leaving)
                {
                    Messages.Add(HostStopped);
                    lostSaid = true;
                    wire.Dispose();
                    break;
                }
                Ended = SessionServer.S(m, "why") ?? "the session ended"; Messages.Add(Ended);
                break;
        }
    }

    void Welcome(Value m)
    {
        // the ops since the session started: only if this copy is as it started, else ask for everything
        if (m.Get("start") is { Kind: ValueKind.Object } start && !AsStarted(start))
        {
            StartedElsewhere = true;
            wire.Send(SessionServer.Msg("full"));
            return;
        }
        // another run of the session (the host restarted it): its numbers start again, so this copy's do too
        string runOf = SessionServer.S(m, "epoch");
        bool restarted = epoch != null && runOf != epoch;
        if (restarted) { Restarts++; Seq = -1; sessionSeq.Clear(); }
        epoch = runOf;
        bool coming = everWelcomed;
        Role = Enum.Parse<Role>(m.Get("role").AsString, true);
        if (m.Get("name") is { Kind: ValueKind.String } named) Name = named.AsString;
        if (m.Get("project") is { Kind: ValueKind.String } project) Project = project.AsString;
        long lastId = (long)m.Get("lastId").AsNumber;
        // after a restart, edits of ours the host took just before it stopped (we never heard back) are in its copy now:
        // they stay applied here and aren't sent again
        if (restarted)
        {
            // a file edit of ours waiting for its place, which the host took (and wrote) before it stopped: it applies
            // here now, as it would have on coming back in its place
            foreach (var w in pending.Where(p => p.Id <= lastId && !p.Applied && p.Control == null).ToList())
                Underneath(() =>
                {
                    pending.Remove(w);
                    try { Kernel.ApplyShared(w.Command, Who.Peer, $"{Name}: {w.Label}"); }
                    catch (CommandError e) { Messages.Add($"out of step: \"{w.Label}\" didn't apply here ({e.Message})"); }
                    if (SessionServer.TouchesFiles(w.Command)) SaveFiles();
                });
            pending.RemoveAll(p => p.Id <= lastId && (p.Applied || p.Control != null));
        }
        if (m.Get("checkpoints") is { Kind: ValueKind.Object } cps)
        {
            Checkpoints.Clear();
            foreach (var (name, at) in cps.Members) Checkpoints[name] = (long)at.AsNumber;
        }
        if (m.Get("scenes") is { Kind: ValueKind.Object } scenes)
        {
            // the saved data as the session has it now, under whatever is still pending here
            Underneath(() =>
            {
                if (m.Get("files") is { Kind: ValueKind.Array } files) SyncFiles(files);
                foreach (var (path, text) in scenes.Members)
                {
                    var theirs = SceneFormat.Read(text.AsString, path);
                    if (!Kernel.Workspace.Scenes.ContainsKey(path))
                        try { Kernel.Workspace.Open(path); }
                        catch (Exception e) when (e is CommandError or FormatException)
                        {
                            // this copy hasn't got it (made since its last pull), or it can't be read here: the session's it is
                            Messages.Add($"{path} is the session's: {e.Message}");
                            Kernel.Workspace.Add(path, theirs);
                            continue;
                        }
                    SceneDiff.Apply(Kernel, path, theirs, Who.Peer, "join the session");
                }
            });
            Seq = (long)m.Get("seq").AsNumber;
        }
        // edits of ours the server already has come back in the catch-up as ours; the rest are sent again
        int caughtUp = 0;
        if (m.Get("ops") is { Kind: ValueKind.Array } ops) foreach (var o in ops.Items) { if (SessionServer.S(o, "by") != Name) caughtUp++; Op(o); }
        Seq = (long)m.Get("seq").AsNumber;   // every op up to the welcome came with it (none at all: an empty run)
        Welcomed = everWelcomed = true;
        int resent = 0;
        foreach (var p in pending) if (p.Id > lastId) { Send(p); resent++; }
        if (coming)
        {
            string theirs = caughtUp == 0 ? "nothing missed" : $"caught up with {caughtUp} edit{(caughtUp == 1 ? "" : "s")}";
            if (m.Get("scenes") is { Kind: ValueKind.Object }) theirs = "caught up with the session as it is now";
            string mine = resent == 0 ? "" : $"; {resent} of yours sent";
            Messages.Add(restarted ? $"{HostRestarted}: {theirs}{mine}. Undo starts afresh from here" : $"{BackIn}: {theirs}{mine}");
            lostSaid = false;
        }
        // a ping that went out on the old link may never be answered: ask again (the answer covers all before it)
        if (pongGot < pingSent) wire.Send(SessionServer.Msg("ping", ("n", Value.Of(pingSent))));
    }

    void Op(Value m)
    {
        long seq = (long)m.Get("seq").AsNumber;
        if (seq <= Seq) return;
        string by = m.Get("by").AsString;
        long id = (long)m.Get("id").AsNumber;
        if (by == Name && id > 0)
        {
            // ours, in its place: everything before it is already underneath
            int i = pending.FindIndex(p => p.Id == id);
            if (i == 0 && pending[0].Applied) { if (pending[0].Entry >= 0) sessionSeq[pending[0].Entry] = seq; pending.RemoveAt(0); Seq = seq; return; }
            if (i >= 0) { if (pending[i].Entry >= 0) sessionSeq[pending[i].Entry] = seq; Underneath(() => { pending.RemoveAt(i); Apply(m, by); }); Seq = seq; return; }
        }
        Underneath(() => Apply(m, by));
        Seq = seq;
    }

    /// <summary>A grouped burst is one line in this copy's feed too: the parts' entries become one, labelled as the
    /// person named it, where the last of them was.</summary>
    void FoldFeed(Value m)
    {
        if (m.Get("parts") is not { Kind: ValueKind.Array } ps) return;
        var seqs = new HashSet<long>(ps.Items.Select(x => (long)x.AsNumber));
        string by = m.Get("by").AsString, label = SessionServer.S(m, "label");
        Kernel.Feed.Fold(e => sessionSeq.TryGetValue(e.Seq, out long n) && seqs.Contains(n), parts =>
        {
            var last = parts[^1];
            var one = new Entry
            {
                Seq = last.Seq, Kind = EntryKind.Do, Who = parts[0].Who, Time = last.Time, Frame = last.Frame,
                Label = by == Name ? label : $"{by}: {label}",
                Deltas = parts.SelectMany(e => e.Deltas).ToList(),
                Keys = parts.Where(e => e.Keys != null).SelectMany(e => e.Keys).ToHashSet(),
                Forward = new Group(label, parts.Select(e => e.Forward).Where(c => c != null).ToList()),
            };
            madeBy[one.Seq] = by;
            return one;
        });
    }

    void Apply(Value m, string by)
    {
        string label = $"{by}: {SessionServer.S(m, "label")}";
        Command cmd;
        try { cmd = Command.FromValue(m.Get("cmd")); }
        catch (Exception e) when (Disk.Unreadable(e)) { Messages.Add($"out of step: \"{label}\" can't be read here ({e.Message})"); return; }   // a host of another version
        SessionServer.OpenScenes(Kernel, m.Get("cmd"));   // another's scene, not open in this copy yet
        applyingBy = by;
        try { if (Kernel.ApplyShared(cmd, Who.Peer, label) is { } e) { madeBy[e.Seq] = by; sessionSeq[e.Seq] = (long)m.Get("seq").AsNumber; } }
        catch (CommandError e) { Messages.Add($"out of step: \"{label}\" didn't apply here ({e.Message})"); }
        finally { applyingBy = null; }
        if (SessionServer.TouchesFiles(cmd)) SaveFiles();
    }

    /// <summary>Joining with a snapshot: makes the files the session's file commands changed match the server's (made,
    /// moved, rewritten, relabelled or deleted here), keeping their IDs.</summary>
    void SyncFiles(Value files)
    {
        var w = Kernel.Workspace;
        var kept = new HashSet<ObjectId>();
        foreach (var f in files.Items) if (f.Get("exists").AsBool) kept.Add(ObjectId.Parse(f.Get("id").AsString));
        foreach (var f in files.Items)
        {
            string path = f.Get("path").AsString;
            try
            {
                var there = w.Files.Get(path);
                if (!f.Get("exists").AsBool)
                {
                    if (there != null && !kept.Contains(there.Id)) Join(new DeleteFile(path));
                    continue;
                }
                var id = ObjectId.Parse(f.Get("id").AsString);
                byte[] bytes = Convert.FromBase64String(f.Get("bytes").AsString);
                var labels = f.Get("labels").Items.Select(x => x.AsString).ToList();
                if (there != null && there.Id != id) { Join(new DeleteFile(path)); there = null; }   // another file sits there
                var mine = w.Files.Get(id);
                if (mine != null && mine.Path != path) { Join(new MoveFile(mine.Path, path)); }
                mine = w.Files.Get(id);
                if (mine == null) { Join(new CreateFile(path, bytes, id, labels)); continue; }
                if (!File.ReadAllBytes(w.Abs(path)).AsSpan().SequenceEqual(bytes)) { Join(new DeleteFile(path)); Join(new CreateFile(path, bytes, id, labels)); continue; }
                if (!mine.Labels.SequenceEqual(labels)) Join(new LabelFile(path, labels));
            }
            catch (Exception e) when (Disk.Unreadable(e)) { Messages.Add($"out of step: {path} didn't match the session's ({e.Message})"); }
        }
        SaveFiles();
    }

    void Join(Command c) => Kernel.ApplyShared(c, Who.Peer, "join the session: " + c.Describe(Kernel.Workspace));

    /// <summary>Takes this person's pending edits off, runs <paramref name="change"/>, and puts them back on top
    /// (an edit that no longer applies stays off until the server says what became of it).</summary>
    void Underneath(Action change)
    {
        for (int i = pending.Count - 1; i >= 0; i--)
        {
            var p = pending[i];
            if (!p.Applied) continue;
            try { Kernel.ApplyShared(p.Inverse, Who.Peer, "(under) " + p.Label, timeline: false); }
            catch (CommandError e) { Messages.Add($"out of step: \"{p.Label}\" couldn't be moved after the others' edits ({e.Message})"); }
            p.Applied = false;
        }
        try { change(); }
        finally
        {
            foreach (var p in pending)
            {
                if (p.Waits) continue;
                try
                {
                    var e = Kernel.ApplyShared(p.Command, Who.Peer, "(over) " + p.Label, timeline: false);
                    p.Inverse = e.Inverse;
                    p.Applied = true;
                }
                catch (CommandError) { p.Applied = false; }
            }
        }
    }

    public string Describe() => string.Create(CultureInfo.InvariantCulture,
        $"{Name} ({Role.ToString().ToLowerInvariant()}): at {Seq}, {pending.Count} pending, {People.Count(p => p.Value.online)} here, {Locks.Count} locks");

    public void Dispose()
    {
        if (Kernel.Through == (Func<string, Who, Answer>)Run) Kernel.Through = null;
        if (Kernel.Session == this) Kernel.Session = null;
        leaving = true;
        wire?.Dispose();
        if (dialing is { IsCompletedSuccessfully: true, Result: { } late }) late.Dispose();
    }
}
