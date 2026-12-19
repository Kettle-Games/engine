using System.Globalization;

namespace Kettle.Kernel;

/// <summary>What a person in a shared session may do.</summary>
public enum Role { Owner, Editor, Viewer, Agent }

/// <summary>
/// A shared editing session (<c>kettle serve</c>): holds the project and puts everyone's edits in one order. Each edit
/// gets the next number and goes to everyone, its sender included, who applies it in that order. The last write to a
/// property wins; an edit that can't apply where it lands is refused with a message. Undo is per person: it takes
/// back that person's latest edit, and is refused when someone else has since changed the same thing. Presence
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
    }

    readonly List<Person> people = new();
    readonly List<(IWire wire, long since)> waiting = new();   // connected, no hello yet
    readonly List<Op> ops = new();
    readonly Dictionary<ObjectId, Person> locks = new();
    public long Seq { get; private set; }
    public IReadOnlyList<Person> People => people;
    public IReadOnlyList<Op> Ops => ops;
    public int Refused { get; private set; }
    /// <summary>Connections sent away at hello (a wrong invite, a name already here).</summary>
    public int TurnedAway { get; private set; }
    public event Action<string> Said;

    public SessionServer(Kernel kernel, string owner = null) { Kernel = kernel; OwnerName = owner; }

    /// <summary>A new connection; it says hello next.</summary>
    public void Connect(IWire wire) => waiting.Add((wire, Environment.TickCount64));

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
            if (S(m, "t") == "hello") Hello(w, m);
            else { w.Send(Msg("bye", ("why", Value.Of("say hello first")))); w.Dispose(); }
        }
        foreach (var p in people.ToList())
        {
            if (p.Wire == null) continue;
            while (p.Wire != null && p.Wire.TryReceive(out var m)) { n++; p.Heard = now; Handle(p, m); }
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
        string[] folders = m.Get("folders") is { Kind: ValueKind.Array } f ? f.Items.Select(x => x.AsString).ToArray() : Array.Empty<string>();
        if (Invites != null)
        {
            invite = Invites.Find(S(m, "token"));
            if (invite == null) { Bye(w, "that invite isn't valid here (wrong or revoked): ask the owner for a new one"); Tell("refused a join with a wrong invite"); return; }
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
            p.Wire.Dispose();
            p.Wire = null;
        }
        if (invite == null)
        {
            OwnerName ??= name;
            if (role == Role.Owner && name != OwnerName) role = Role.Editor;
            if (name == OwnerName) role = Role.Owner;
        }
        if (p == null)
        {
            p = new Person { Id = name, Name = name };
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
        long since = m.Get("since") is { Kind: ValueKind.Number } s ? (long)s.AsNumber : -1;
        var welcome = new List<(string, Value)>
        {
            ("person", Value.Of(p.Id)), ("role", Value.Of(p.Role.ToString().ToLowerInvariant())), ("seq", Value.Of(Seq)),
            ("lastId", Value.Of(p.LastId)), ("name", Value.Of(p.Name)), ("project", Value.Of(Kernel.Project?.Name)),
        };
        if (since >= 0 && since <= Seq)
            welcome.Add(("ops", Value.Array(ops.Where(o => o.Seq > since).Select(OpMessage))));
        else
            welcome.Add(("scenes", Value.Object(Kernel.Workspace.Scenes.Values.Select(d => new KeyValuePair<string, Value>(d.Path, Value.Of(SceneFormat.Write(d.Data, Kernel.Workspace.Files.PathOf)))).ToList())));
        w.Send(Msg("welcome", welcome.ToArray()));
        Tell($"{p.Name} joined as {p.Role.ToString().ToLowerInvariant()}");
        SendPeople();
        SendLocks();
    }

    void Left(Person p, string why)
    {
        p.Wire?.Dispose();
        p.Wire = null;
        foreach (var k in locks.Where(x => x.Value == p).Select(x => x.Key).ToList()) locks.Remove(k);
        Tell($"{p.Name} left ({why})");
        SendPeople();
        SendLocks();
    }

    // ---- messages ----

    void Handle(Person p, Value m)
    {
        switch (S(m, "t"))
        {
            case "op": Edit(p, m); break;
            case "undo": UndoRedo(p, undo: true); break;
            case "redo": UndoRedo(p, undo: false); break;
            case "presence":
                p.Presence = m;
                Broadcast(Msg("presence", ("person", Value.Of(p.Id)), ("selection", m.Get("selection") ?? Value.Null), ("camera", m.Get("camera") ?? Value.Null), ("follow", m.Get("follow") ?? Value.Null)));
                break;
            case "lock": Lock(p, m, true); break;
            case "unlock": Lock(p, m, false); break;
            case "save":
                if (p.Role is Role.Viewer or Role.Agent) { p.Wire.Send(Msg("refused", ("id", Value.Of(-1)), ("why", Value.Of("only owners and editors save the shared project")))); break; }
                int files = Kernel.Save();
                Broadcast(Msg("saved", ("seq", Value.Of(Seq)), ("by", Value.Of(p.Id)), ("files", Value.Of(files))));
                break;
            case "beat": p.Wire.Send(Beat); break;
            case "ping": p.Wire.Send(Msg("pong", ("n", m.Get("n") ?? Value.Null), ("seq", Value.Of(Seq)))); break;
            case "bye": Left(p, "said bye"); break;
            default: p.Wire.Send(Msg("refused", ("id", Value.Of(-1)), ("why", Value.Of($"unknown message \"{S(m, "t")}\"")))); break;
        }
    }

    void Refuse(Person p, long id, string why)
    {
        Refused++;
        p.Wire?.Send(Msg("refused", ("id", Value.Of(id)), ("why", Value.Of(why))));
    }

    void Edit(Person p, Value m)
    {
        long id = (long)m.Get("id").AsNumber;
        if (id <= p.LastId) return;                  // a resend after a reconnect: already in the order
        p.LastId = id;
        string label = S(m, "label") ?? "edit";
        if (p.Role == Role.Viewer) { Refuse(p, id, "viewers don't edit"); return; }
        Command cmd;
        try { cmd = Command.FromValue(m.Get("cmd")); }
        catch (Exception x) when (x is FormatException or InvalidOperationException or KeyNotFoundException) { Refuse(p, id, "unreadable edit: " + x.Message); return; }
        if (Touches(cmd, x => x.Op.StartsWith("file-", StringComparison.Ordinal))) { Refuse(p, id, "file commands aren't shared yet: change files outside the session"); return; }
        Entry e;
        try { e = Kernel.ApplyShared(cmd, Who.Peer, $"{p.Name}: {label}"); }
        catch (CommandError ce) { Refuse(p, id, $"\"{label}\" can't apply: {ce.Message}"); return; }
        string why = Allowed(p, e);
        if (why != null)
        {
            Kernel.ApplyShared(e.Inverse, Who.Peer, "refused: " + label, timeline: false);
            Refuse(p, id, why);
            return;
        }
        var op = new Op { Seq = ++Seq, By = p, Id = id, Label = label, Name = label, Entry = e };
        ops.Add(op);
        p.Undo.Add(op); p.Redo.Clear();
        p.Edits++;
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
        }
        return null;
    }

    static bool Touches(Command c, Func<Command, bool> what) => what(c) || (c is Group g && g.Commands.Any(x => Touches(x, what)));

    void UndoRedo(Person p, bool undo)
    {
        var stack = undo ? p.Undo : p.Redo;
        if (stack.Count == 0) { Refuse(p, -1, undo ? "nothing of yours to undo" : "nothing of yours to redo"); return; }
        var target = stack[^1];
        // refused when someone else has since changed what it changed (an undo never takes back another's edit)
        var later = ops.Where(o => o.Seq > target.Seq && o.By != p && !o.TakenBack && o.Entry.Keys.Any(k => target.Entry.Keys.Any(k2 => Delta.Overlaps(k, k2)))).ToList();
        if (later.Count > 0)
        {
            Refuse(p, -1, $"can't {(undo ? "undo" : "redo")} \"{target.Name}\": {string.Join(", ", later.Select(o => o.By.Name).Distinct())} changed the same thing since");
            return;
        }
        Entry e;
        string label = (undo ? "undo " : "redo ") + target.Name;
        try { e = Kernel.ApplyShared(target.Entry.Inverse, Who.Peer, $"{p.Name}: {label}"); }
        catch (CommandError ce) { Refuse(p, -1, $"can't {(undo ? "undo" : "redo")} \"{target.Name}\": {ce.Message}"); return; }
        stack.RemoveAt(stack.Count - 1);
        target.TakenBack = true;
        // the op that undoes is itself what redo takes back (and the op that redoes, what undo takes back)
        var op = new Op { Seq = ++Seq, By = p, Id = -1, Label = label, Name = target.Name, Entry = e, UndoOf = target };
        ops.Add(op);
        (undo ? p.Redo : p.Undo).Add(op);
        Broadcast(OpMessage(op));
    }

    void Lock(Person p, Value m, bool on)
    {
        var id = ObjectId.Parse(m.Get("object").AsString);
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
        ("person", Value.Of(p.Id)), ("role", Value.Of(p.Role.ToString().ToLowerInvariant())), ("online", Value.Of(p.Online)), ("edits", Value.Of(p.Edits))))))));

    void SendLocks() => Broadcast(Msg("locks", ("locks", Value.Object(locks.Select(l => new KeyValuePair<string, Value>(l.Key.ToString(), Value.Of(l.Value.Id))).ToList()))));

    void Broadcast(Value m) { foreach (var p in people) p.Wire?.Send(m); }

    void Tell(string s) => Said?.Invoke(s);

    internal static Value Msg(string type, params (string, Value)[] fields)
    {
        var all = new (string, Value)[fields.Length + 1];
        all[0] = ("t", Value.Of(type));
        fields.CopyTo(all, 1);
        return Value.Object(all);
    }

    internal static string S(Value m, string key) => m.Get(key) is { Kind: ValueKind.String } v ? v.AsString : null;

    public string Describe() => string.Create(CultureInfo.InvariantCulture,
        $"{Seq} edits in order, {people.Count(p => p.Online)} here ({string.Join(", ", people.Where(p => p.Online).Select(p => $"{p.Name} {p.Role.ToString().ToLowerInvariant()}"))}), {locks.Count} locks, {Refused} refused");

    public void Dispose()
    {
        foreach (var p in people) { p.Wire?.Send(Msg("bye", ("why", Value.Of("the session ended")))); p.Wire?.Dispose(); p.Wire = null; }
        foreach (var (w, _) in waiting) w.Dispose();
    }
}
