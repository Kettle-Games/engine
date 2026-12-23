using System.Globalization;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace Kettle.Kernel;

/// <summary>
/// The command language: one command per line, for scripts, the command bar, checks and agents. Objects are named by
/// path (<c>World/Oak</c>, quoted if a name has spaces or dots), by ID (<c>#6f1c9a2be0d34a17</c>) or as <c>this</c>
/// (the selection). Fields: <c>Oak.Shape.color</c>, <c>Oak.Collider[1].size</c>, <c>Oak.Collider["feet"].size</c>.
/// Values: <c>1.5</c>, <c>(1, 2, 3)</c>, <c>#7DB35A</c>, <c>"text"</c>, <c>@Oak</c> (a reference), <c>asset:path</c>,
/// <c>true</c>, JSON (<c>[…]</c>, <c>{…}</c>), or a bare word (a string).
/// </summary>
public sealed partial class CommandText
{
    readonly Kernel k;
    public CommandText(Kernel kernel) { k = kernel; }

    public static readonly string Help = """
        edits:    create <name> [#id] [in <obj>] [at <n>] [with <Type> [as <name>] [k=v …] …] · delete <obj> · rename <obj> <name>
                  active <obj> on|off
                  reparent <obj> <parent|root> [at <n>] · add <obj> <Type> [as <name>] [k=v …] · remove <obj>.<Type>[i]
                  set <obj>.<Type>.<field> <value> · clear <obj>.<Type>.<field> · begin <label> … end
        files:    file create <path> [<text>] · file move <from> <to> · file rename <path> <name> · file duplicate <from> <to>
                  file delete <path> · file label <path> [labels …] · file set <path> <Obj.Type.field|key> <value> · file clear <path> <…>
        timeline: undo [mine] · redo [mine] · checkpoint <name> · back <name> · revert <#seq> · restore <#seq|"name"> · history · feed [n]
        playing:  pause · resume · step [n] · speed <x> · reset <obj>[.<Type>[.<field>]] · reset scene · restart scene|game · back to before
                  bookmark <name> · jump <name> · live <obj>[.<Type>[.<field>]] · live file "path" ADDRESS · diff [<obj>] · frame
                  now <obj>.<Type>.<field> <value> | now file "path" ADDRESS value (the running game only) · keep <obj>[.<Type>.<field>]|#id (live → start)
                  now create|place|delete|rename|active|reparent|add|remove … (the running game only; Stop takes it away)
        context:  select <obj …>|none · hover <obj>|none · point (x, y, z)|none · selection
        session:  lock <obj> · unlock <obj>   (a soft lock while dragging or typing; nothing outside a session)
        queries:  get <obj>[.<Type>[.<field>]] · find <path> · children <obj|root> · with <Type> · count objects|<Type>
                  files [name=…] [type=…] [label=…] · uses <path> · scene · open <scene> · memory (bytes allocated so far)
        prefabs:  place FILE [#id] [in OBJ] [at (x, y, z)] [as NAME]
        playback: play from (x, y, z)   (restart, put the project's player there, run)
        changes:  changes · changes save ["message"] (save checkpoint) · changes get (get latest) · changes share
                  changes branch|switch|merge <name> · changes branches · changes history <obj>[.<Type>[.<field>]]|<file>
                  changes restore <obj>|<file> from <checkpoint> · changes conflicts · changes resolve <obj>[.<Type>[.<field>]] ours|theirs
                  changes setup (merge driver, .gitattributes)
        terrain:  terrain <tool> <terrain> at|along (x, z) … [radius m] [strength s] [in "Layer"] · terrain layers <terrain>
                  terrain layer <terrain> "Name" add|hide|show|opacity n|rename "New"|move n|delete
                  terrain stroke <terrain> "Layer" n delete|to "Layer" [n]|strength s|radius m · terrain road <terrain> along (x, z) … [width m] [mask "picture"] · terrain river <terrain> along (x, z) … [width m] [depth m] [water "material"]
        view:     shot <name.png> · capture start [<name>] · capture stop · capture mark <label>   (into build/shots, build/captures)
                  capture clip [seconds] [no-ui] [mp4] [as <name>] · capture social vertical|square|wide [seconds] [no-ui] [mp4] [as <name>]   (into build/clips)
        other:    save · expect <query> == <value> (~= within 0.001) · help
        """;

    static readonly HashSet<string> Edits = new() { "create", "delete", "rename", "active", "reparent", "add", "remove", "set", "clear", "file", "terrain" };

    public Answer Run(string line, Who who)
    {
        line = line.Trim();
        if (line.Length == 0 || line.StartsWith('#') && !line.StartsWith("#!")) return Answer.Yes("");
        var s = new Scanner(line);
        string verb = s.Word();
        try
        {
            switch (verb)
            {
                case "create": return Create(s, who);
                case "place": return Place(s, who);
                case "play":
                {
                    if (s.AtEnd) { LiveOf().Play(who); return Answer.Yes("playing " + k.ActiveScene); }   // from its base (LiveRun.cs)
                    if (s.Word() != "from") throw new CommandError("play, or play from (x, y, z)");
                    var v = s.Value(k); s.End();
                    if (!v.TryVector3(out var at)) throw new CommandError("play from takes (x, y, z)");
                    var e = LiveOf().PlayFrom(k.ActiveScene, k.Project?.Player ?? "Player", at, who);
                    return Answer.Yes($"playing from {v.ToJson()} with {e.name}");
                }
                case "delete": { var o = Obj(s); s.End(); Do(new DeleteObject(k.ActiveScene, o.Id), who); return Answer.Yes($"deleted {o.Name}"); }
                case "active":
                {
                    var o = Obj(s);
                    string w = s.Word().ToLowerInvariant();
                    s.End();
                    bool on = w switch { "on" or "true" => true, "off" or "false" => false, _ => throw new CommandError("active <object> on|off") };
                    Do(new SetObjectActive(k.ActiveScene, o.Id, on), who);
                    return Answer.Yes($"{o.Name} switched {(on ? "on" : "off")}");
                }
                case "rename": { var o = Obj(s); string name = s.Text(); s.End(); Do(new RenameObject(k.ActiveScene, o.Id, name), who); return Answer.Yes($"renamed to {name}"); }
                case "reparent": return Reparent(s, who);
                case "move": return MoveToScene(s, who);
                case "open": return OpenScene(s, who);
                case "close": return CloseScene(s, who);
                case "add": return Add(s, who);
                case "remove": { var (o, c, f) = Address(s); s.End(); Need(c, "a component"); if (f != null) throw new CommandError("remove takes <obj>.<Type>, not a field"); Do(new RemoveComponent(k.ActiveScene, o.Id, c.Id), who); return Answer.Yes($"removed {c.Type} from {o.Name}"); }
                case "set": { var (o, c, f) = Address(s); Need(c, "a component"); Need(f, "a field"); if (s.TryChar('[')) return SetItemLine(s, o, c, f, who); var v = s.Value(k); s.End(); CheckSet(c, f, v); k.Do(new SetField(k.ActiveScene, o.Id, c.Id, f, v), who); return Answer.Yes($"set {o.Name}.{c.Type}.{f} {v.ToJson()}" + LiveNotes()); }
                case "stop": s.End(); LiveOf().Stop(who); return Answer.Yes("stopped: " + k.ActiveScene + " as it starts");
                case "pause": s.End(); LiveOf().Pause(who); return Answer.Yes("paused");
                case "resume": s.End(); LiveOf().Resume(who); return Answer.Yes("running");
                case "step": { int n = s.AtEnd ? 1 : int.Parse(s.Word(), CultureInfo.InvariantCulture); s.End(); LiveOf().Step(n, who); k.Frame = LiveOf().Runtime.Frame; return Answer.Yes($"frame {LiveOf().Runtime.Frame}"); }
                case "speed": { var v = s.Value(k); s.End(); if (v.Kind != ValueKind.Number) throw new CommandError("speed takes a number above 0 (1 = normal, 0.25 = slow motion)"); LiveOf().Speed((float)v.AsNumber, who); return Answer.Yes("speed " + v.ToJson()); }
                case "reset": return Reset(s, who);
                case "now" when Structure.Contains(s.Peek()): return RunNowStructure(s, who);
                case "now" when s.Peek() == "terrain": s.Word(); return Terrain(s, who, forNow: true);
                case "now": return Now(s, who);
                case "terrain": return Terrain(s, who, forNow: false);
                case "keep": return Keep(s, who);
                case "restart":
                {
                    string what = s.Word(); s.End();
                    if (what is "scene" or "game") LiveOf().KeepBefore(who);   // Restart can be undone: back to before
                    if (what == "scene") { LiveOf().RestartScene(k.ActiveScene, who); return Answer.Yes("restarted " + k.ActiveScene); }
                    if (what == "game") { LiveOf().RestartGame(who); return Answer.Yes("restarted the game"); }
                    throw new CommandError("restart scene or restart game");
                }
                case "bookmark": { string n = Unquote(s.Rest()); if (n.Length == 0) throw new CommandError("bookmark <name>"); LiveOf().SetBookmark(n, who); return Answer.Yes($"bookmark \"{n}\" at frame {LiveOf().Runtime.Frame}"); }
                case "jump": { string n = Unquote(s.Rest()); int edits = LiveOf().Jump(n, who); return Answer.Yes($"back at \"{n}\" with {edits} saved edit{(edits == 1 ? "" : "s")} applied"); }
                case "clear": { var (o, c, f) = Address(s); Need(c, "a component"); Need(f, "a field"); s.End(); CheckField(c, f); k.Do(new SetField(k.ActiveScene, o.Id, c.Id, f, null), who); return Answer.Yes($"cleared {o.Name}.{c.Type}.{f}"); }
                case "begin": { string label = s.Rest(); k.BeginGroup(label.Length > 0 ? Unquote(label) : "group", who); return Answer.Yes("begin " + label); }
                case "end": { s.End(); var e = k.EndGroup(); return Answer.Yes(e == null ? "empty group" : $"#{e.Seq} {e.Label} ({e.Deltas.Count} changes)"); }
                case "file": return File(s, who);
                case "undo" when s.Peek() == "mine": { s.Word(); s.End(); return UndoMine(who); }
                case "redo" when s.Peek() == "mine": { s.Word(); s.End(); return RedoMine(who); }
                case "undo": { s.End(); var e = k.Undo(who); return Answer.Yes(e.Label); }
                case "redo": { s.End(); var e = k.Redo(who); return Answer.Yes(e.Label); }
                case "checkpoint": { string n = Unquote(s.Rest()); k.Checkpoint(n, who); return Answer.Yes($"checkpoint \"{n}\""); }
                case "back" when s.Peek() == "to": return BackToBefore(s, who);
                case "back": { string n = Unquote(s.Rest()); var e = k.Back(n, who); return Answer.Yes(e.Label); }
                case "restore" when s.Peek() is { } r && (r.StartsWith('#') || r.StartsWith('"')): return Restore(s, who);
                case "restore":
                    throw new CommandError("restore takes #N or \"checkpoint\" (the whole project as it was); for one file or object it's `changes restore <file>|<obj> from <checkpoint>`, and `rewind <obj> to <when>` takes objects back in time");
                case "rewind": return Rewind(s, who);
                case "revert": { string t = s.Word().TrimStart('#'); s.End(); var e = k.Revert(long.Parse(t, CultureInfo.InvariantCulture), who); return Answer.Yes(e.Label); }
                case "select": return Select(s, who);
                case "lock" or "unlock":
                {
                    var o = Obj(s); s.End();
                    if (k.Session == null) return Answer.Yes("no session: nothing to " + verb);
                    if (verb == "lock") k.Session.Lock(o.Id); else k.Session.Unlock(o.Id);
                    return Answer.Yes($"{verb}ed {o.Name}");
                }
                case "hover": { if (s.Peek() == "none") { k.Hover(ObjectId.None, who); return Answer.Yes("hover none"); } var o = Obj(s); k.Hover(o.Id, who); return Answer.Yes("hover " + o.Name); }
                case "point": { if (s.Peek() == "none") { k.Point(null, who); return Answer.Yes("point none"); } var v = s.Value(k); if (!v.TryVector3(out var p)) throw new CommandError("point takes (x, y, z)"); k.Point(p, who); return Answer.Yes("point " + v.ToJson()); }
                case "changes": return ChangesLine(s, who);
                case "save" when s.Peek() == "checkpoint": { s.Word(); return ChangesSave(s); }
                case "save" when s.Peek() == "edits": { s.Word(); return SaveEdits(s, who); }
                case "share": { s.End(); return Answer.Yes("shared " + k.Changes.Share()); }
                case "save": { s.End(); int n = k.Save(); return Answer.Yes($"saved {n} file{(n == 1 ? "" : "s")}"); }
                case "help": return Answer.Yes(Help);
                case "shot" or "capture": return ViewLine(verb, s);
                case "expect": return Expect(s, who);
                default:
                    var q = QueryLine(verb, s);
                    return q ?? new Answer(false, $"unknown command \"{verb}\"{Nearest(verb, Verbs)}; help lists them", Unknown: true);
            }
        }
        // a value that isn't JSON, a file that can't be read or written: a refusal, as any other
        catch (Exception e) when (e is CommandError or FormatException or OverflowException or JsonException or System.IO.IOException or UnauthorizedAccessException)
        {
            string message = e.Message;
            if (e is CommandError { Syntax: true } && UsageOf(verb) is { Length: > 0 } usage) message += "; usage: " + usage;
            // a refused edit inside a group drops the whole group: groups are all or nothing
            if (k.InGroup && Edits.Contains(verb)) { k.CancelGroup(); return Answer.No(message + " (group cancelled; nothing changed)"); }
            return Answer.No(message);
        }
    }

    // ---- edits ----

    Answer Create(Scanner s, Who who)
    {
        string name = s.Text();
        var parent = ObjectId.None;
        int index = -1;
        var snap = new Snapshot { Id = ObjectId.New(), Name = name };
        while (!s.AtEnd)
        {
            string w = s.Word();
            if (w == "in") parent = Obj(s).Id;
            else if (GivenId(w) is { } given) snap.Id = given;
            else if (w == "at")
            {
                string n = s.Word();
                if (!int.TryParse(n, NumberStyles.Integer, CultureInfo.InvariantCulture, out index))
                    throw new CommandError($"create … at takes a child index (0, 1, …), not \"{n}\"; to put it somewhere: create {name} with Transform localPosition=(x, y, z), or place a prefab at (x, y, z)");
            }
            else if (w == "with") { while (!s.AtEnd) snap.Components.Add(ComponentSpec(s, s.Word())); }
            else throw new CommandError($"create: unexpected \"{w}\" (expected in, at or with)");
        }
        if (!snap.Components.Any(c => c.Type == "Transform")) snap.Components.Insert(0, new ComponentData { Type = "Transform", Id = ObjectId.New() });
        Do(new CreateObject(k.ActiveScene, snap, parent, index), who);
        return Answer.Yes($"created {name} #{snap.Id}");
    }

    /// <summary><c>place FILE [#id] [in OBJ] [at (x, y, z)] [as NAME]</c>: a copy of a prefab file's object (with its
    /// children) as a new object, fresh IDs, its Transform moved to the point. A taken name gets a number.</summary>
    /// <summary>The key a placed prefab instance's root carries: the prefab file's path (the editor's picking reads it).</summary>
    public const string PrefabKey = "prefab";

    Answer Place(Scanner s, Who who)
    {
        string file = s.Text();
        var parent = ObjectId.None;
        Value at = null;
        string name = null;
        ObjectId? id = null;
        while (!s.AtEnd)
        {
            string w = s.Word();
            if (w == "in") parent = Obj(s).Id;
            else if (GivenId(w) is { } given) id = given;
            else if (w == "at")
            {
                at = s.Value(k);
                if (!at.TryVector3(out _)) throw new CommandError($"place … at takes (x, y, z), not {at.ToJson()}");
            }
            else if (w == "as") name = s.Text();
            else throw new CommandError($"place: unexpected \"{w}\" (expected in, at or as)");
        }
        if (k.Workspace.Files.Get(file) == null) throw NoFile(file);
        var snap = Prefab(file);
        if (id is { } own) snap.Id = own;
        snap.Name = Unique(name ?? snap.Name, parent);
        // the instance's root names its prefab: picking selects it as one unit, as Unity does
        snap.Extra.RemoveAll(kv => kv.Key == PrefabKey);
        snap.Extra.Add(new(PrefabKey, Value.Of(file)));
        if (at != null)
        {
            if (!at.TryVector3(out _)) throw new CommandError("place … at takes (x, y, z)");
            var t = snap.Components.FirstOrDefault(c => c.Type == "Transform");
            if (t == null) snap.Components.Insert(0, t = new ComponentData { Type = "Transform", Id = ObjectId.New() });
            t.Set("localPosition", at);
        }
        Do(new CreateObject(k.ActiveScene, snap, parent), who);
        return Answer.Yes($"placed {snap.Name} #{snap.Id} from {file}");
    }

    /// <summary>The prefab's one root object, with fresh IDs everywhere (references inside it follow).</summary>
    Snapshot Prefab(string file)
    {
        string text;
        text = Disk.ReadText(k.Workspace.Abs(file), file);
        var data = SceneFormat.Read(text, file);
        if (data.Roots.Count != 1) throw new CommandError($"{file} should hold one root object (it has {data.Roots.Count})");
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, "\"\\$id\": \"([0-9a-f]{16})\""))
            text = text.Replace("\"" + m.Groups[1].Value + "\"", "\"" + ObjectId.New() + "\"");
        data = SceneFormat.Read(text, file);
        return Snapshot.Take(data, data.Roots[0]);
    }

    string Unique(string wanted, ObjectId parent)
    {
        var scene = k.Scene;
        var siblings = scene.SiblingsOf(parent);
        bool Taken(string n) => nowLive != null ? LiveSiblings(parent).Any(e => e.name == n) : siblings.Any(id => scene.Get(id).Name == n);
        if (!Taken(wanted)) return wanted;
        string stem = wanted.TrimEnd('0', '1', '2', '3', '4', '5', '6', '7', '8', '9');
        if (stem.Length == 0) stem = wanted;
        for (int i = 2; ; i++) if (!Taken(stem + i)) return stem + i;
    }

    ComponentData ComponentSpec(Scanner s, string type)
    {
        if (type.Length == 0 || !char.IsUpper(type[0])) throw new CommandError($"\"{type}\" isn't a component type (types start with a capital)");
        KnownType(type);
        var c = new ComponentData { Type = type, Id = ObjectId.New() };
        while (!s.AtEnd)
        {
            string next = s.Peek();
            if (next == "as") { s.Word(); c.Name = s.Text(); continue; }
            int eq = next.IndexOf('=');
            if (eq <= 0) break; // the next component type
            string field = s.Until('=');
            s.Expect('=');
            var v = s.Value(k);
            CheckSet(c, field, v);
            c.Set(field, v);
        }
        return c;
    }

    Answer Reparent(Scanner s, Who who)
    {
        var o = Obj(s);
        if (s.Peek() == "to") s.Word();
        ObjectData p = null;
        if (s.Peek() == "root") s.Word(); else p = Obj(s);
        var parent = p?.Id ?? ObjectId.None;
        int index = -1;
        if (s.Peek() == "at") { s.Word(); index = int.Parse(s.Word(), CultureInfo.InvariantCulture); }
        s.End();
        Do(new ReparentObject(k.ActiveScene, o.Id, parent, index), who);
        return Answer.Yes($"moved {o.Name} under {(p == null ? "the root" : p.Name)}");
    }

    Answer Add(Scanner s, Who who)
    {
        var o = Obj(s);
        var c = ComponentSpec(s, s.Word());
        s.End();
        if (c.Type == "Transform" && o.GetComponent("Transform") != null)
            throw new CommandError($"{o.Name} already has a Transform (every object has one): set {k.Scene.PathOf(o.Id)}.Transform.<field> to change it");
        Do(new AddComponent(k.ActiveScene, o.Id, c), who);
        return Answer.Yes($"added {c.Type}{(c.Name != null ? $" \"{c.Name}\"" : "")} to {o.Name}");
    }

    Answer File(Scanner s, Who who)
    {
        string sub = s.Word();
        switch (sub)
        {
            case "create":
            {
                string path = s.Text();
                string body = s.AtEnd ? "" : s.Text();
                s.End();
                k.Do(new CreateFile(path, Encoding.UTF8.GetBytes(body)), who);
                return Answer.Yes("created " + path);
            }
            case "move": { string a = ExistingFile(s.Text()), b = s.Text(); s.End(); k.Do(new MoveFile(a, b), who); return Answer.Yes($"moved {a} to {b}"); }
            case "rename":
            {
                string a = ExistingFile(s.Text()), name = s.Text(); s.End();
                if (name.Contains('/')) throw new CommandError("rename takes a new name; use file move to change folders");
                string dir = Path.GetDirectoryName(a)?.Replace('\\', '/');
                string b = string.IsNullOrEmpty(dir) ? name : dir + "/" + name;
                k.Do(new MoveFile(a, b), who);
                return Answer.Yes($"renamed {a} to {name}");
            }
            case "duplicate": { string a = ExistingFile(s.Text()), b = s.Text(); s.End(); k.Do(new DuplicateFile(a, b), who); return Answer.Yes($"duplicated {a} as {b}"); }
            case "delete":
            {
                string a = s.Text(); s.End();
                var e = k.Workspace.Files.Get(a) ?? throw NoFile(a);
                var users = Query.Uses(k.Workspace, e.Id);
                k.Do(new DeleteFile(a), who);
                return Answer.Yes($"deleted {a}" + (users.Count == 0 ? "" : $"; still used by {string.Join(", ", users.Select(u => $"{u.Scene}: {u.Object}.{u.Component}.{u.Field}"))}"));
            }
            case "set": return FileSet(s, who, clear: false);
            case "clear": return FileSet(s, who, clear: true);
            case "label": { string a = ExistingFile(s.Text()); var labels = new List<string>(); while (!s.AtEnd) labels.Add(s.Text()); k.Do(new LabelFile(a, labels), who); return Answer.Yes($"labelled {a}: {string.Join(", ", labels)}"); }
            default: throw new CommandError($"file {sub}: expected create, move, rename, duplicate, delete, label, set or clear");
        }
    }

    Answer Select(Scanner s, Who who)
    {
        if (s.Peek() == "none") { s.Word(); s.End(); k.Select(Array.Empty<ObjectId>(), who); return Answer.Yes("selected nothing"); }
        var ids = new List<ObjectId>();
        // while it runs, what was made for now (Live edit off) can be selected too, by #id
        var was = nowFallback;
        if (k.Live is { Running: true } bridge) nowFallback ??= bridge.Active;
        try { while (!s.AtEnd) ids.Add(Obj(s).Id); }
        finally { nowFallback = was; }
        k.Select(ids, who);
        return Answer.Yes("selected " + string.Join(", ", ids.Select(k.NameOf)));
    }

    /// <summary><c>expect QUERY == VALUE</c> (exact) or <c>expect QUERY ~= VALUE</c> (numbers and vectors within
    /// 0.001, for live values that went through float arithmetic).</summary>
    Answer Expect(Scanner s, Who who)
    {
        string rest = s.Rest();
        int at = rest.LastIndexOf(" == ", StringComparison.Ordinal);
        bool near = false;
        int approx = rest.LastIndexOf(" ~= ", StringComparison.Ordinal);
        if (approx > at) { at = approx; near = true; }
        if (at < 0) throw new CommandError("expect <query> == <value> (or ~= for within 0.001)");
        string query = rest[..at], wanted = rest[(at + 4)..].Trim(), op = near ? "~=" : "==";
        var a = Run(query, who);
        if (!a.Ok) return Answer.No($"expect {query}: {a.Text}");
        bool same = !near && a.Text == wanted;
        if (!same)
            try
            {
                var got = new Scanner(a.Text).Value(k);
                var want = new Scanner(wanted).Value(k);
                same = near ? Near(got, want) : got.Equals(want);
            }
            catch (Exception) { }
        return same ? Answer.Yes($"ok: {query} {op} {wanted}") : Answer.No($"expected {query} {op} {wanted}, got {a.Text}");
    }

    static bool Near(Value a, Value b)
    {
        const double tolerance = 1e-3;
        if (a.Kind == ValueKind.Number && b.Kind == ValueKind.Number) return Math.Abs(a.AsNumber - b.AsNumber) <= tolerance;
        if (a.TryVector3(out var u) && b.TryVector3(out var v)) return System.Numerics.Vector3.Distance(u, v) <= tolerance;
        return a.Equals(b);
    }

    // ---- queries ----

    Answer? QueryLine(string verb, Scanner s)
    {
        if (k.ActiveScene == null && verb is "children" or "with" or "count") throw new CommandError("no scene is open");
        var scene = k.ActiveScene == null ? null : k.Scene;
        switch (verb)
        {
            case "get":
            {
                var (o, c, f) = Address(s);
                s.End();
                if (c == null) return Answer.Yes(Value.Object(("id", Value.Of(o.Id.ToString())), ("name", Value.Of(o.Name)), ("path", Value.Of(scene.PathOf(o.Id))),
                    ("components", Value.Array(o.Components.Select(x => Value.Of(x.Type + (x.Name != null ? $"[\"{x.Name}\"]" : "")))))).ToJson());
                if (f == null) return Answer.Yes(Value.Object(c.Fields).ToJson());
                CheckField(c, f);
                return Answer.Yes(c.Get(f)?.ToJson() ?? "(default)");
            }
            case "find": { var o = Obj(s); s.End(); return Answer.Yes(o.Id.ToString()); }
            case "children":
            {
                var list = s.Peek() == "root" ? scene.Roots : Obj(s).Children;
                return Answer.Yes(string.Join(", ", list.Select(i => scene.Get(i).Name)));
            }
            case "with": { string t = s.Word(); s.End(); KnownType(t); return Answer.Yes(string.Join(", ", Query.WithComponent(scene, t).Select(o => scene.PathOf(o.Id)))); }
            case "count":
            {
                string what = s.Word(); s.End();
                if (what != "objects") KnownType(what);
                int n = what == "objects" ? scene.Count : Query.WithComponent(scene, what).Count();
                return Answer.Yes(n.ToString(CultureInfo.InvariantCulture));
            }
            case "files":
            {
                string name = null, type = null, label = null;
                while (!s.AtEnd)
                {
                    string key = s.Until('='); s.Expect('='); string val = s.Text();
                    if (key == "name") name = val; else if (key == "type") type = val; else if (key == "label") label = val;
                    else throw new CommandError("files takes name=, type=, label=");
                }
                return Answer.Yes(string.Join(", ", Query.Files(k.Workspace, name, type, label).Select(e => e.Path)));
            }
            case "uses":
            {
                string path = s.Text(); s.End();
                var e = k.Workspace.Files.Get(path) ?? throw NoFile(path);
                var uses = Query.Uses(k.Workspace, e.Id);
                return Answer.Yes(uses.Count == 0 ? "nothing" : string.Join(", ", uses.Select(u => $"{u.Scene}: {u.Object}.{u.Component}.{u.Field}")));
            }
            case "history":
            {
                int most = int.MaxValue;
                if (!s.AtEnd && (!int.TryParse(s.Word(), NumberStyles.Integer, CultureInfo.InvariantCulture, out most) || most < 1))
                    throw new CommandError("history [N]: the last N entries (a number, 1 or more), or all of them");
                s.End();
                return Answer.Yes(string.Join("\n", k.History.Timeline.TakeLast(most).Select(e => e.ToString())));
            }
            case "outside":
            {
                // project files changed outside Kettle since it last looked: a step each (FileVersions.cs)
                s.End();
                int n = k.CheckOutside(all: true);
                return Answer.Yes(n == 0 ? "no file changed outside Kettle" : $"{n} file{(n == 1 ? "" : "s")} changed outside Kettle: a step each");
            }
            case "feed":
            {
                int n = 10;
                if (!s.AtEnd && (!int.TryParse(s.Word(), NumberStyles.Integer, CultureInfo.InvariantCulture, out n) || n < 1))
                    throw new CommandError("feed [N]: the last N changes (a number, 1 or more; 10 unless said)");
                s.End();
                return Answer.Yes(string.Join("\n", k.Feed.Recent.TakeLast(n).Select(e => e.ToString())));
            }
            case "selection":
            {
                // the selected objects' paths (ids for ones not in the active scene), or none
                var sel = k.Selection.Selected;
                if (sel.Count == 0) return Answer.Yes("none");
                return Answer.Yes(string.Join(", ", sel.Select(id => scene != null && scene.Contains(id) ? scene.PathOf(id) : "#" + id)));
            }
            case "live": return Live(s);
            case "diff":
            {
                var list = LiveOf().Diff(k.ActiveScene);
                if (!s.AtEnd) { var o = Obj(s); s.End(); list = list.Where(d => d.Object == o.Id).ToList(); }
                return Answer.Yes(list.Count == 0 ? "live matches saved" : string.Join("\n", list));
            }
            case "frame": s.End(); return Answer.Yes((k.Live?.Runtime.Frame ?? k.Frame).ToString(CultureInfo.InvariantCulture));
            case "memory":
                // what's been allocated so far (a script reads it before and after some frames: the difference over the
                // frames is what a frame allocates); `memory zones` from now on, `memory zones?` says where it went
                if (s.Peek() == "zones") { s.Word(); s.End(); Kettle.Platform.Profiler.StartStats(); return Answer.Yes("zones timed from now"); }
                if (s.Peek() == "types") { s.Word(); s.End(); AllocationTypes.Start(); return Answer.Yes("allocated types sampled from now (one sample in about 100 KB)"); }
                if (s.Peek() == "types?") { s.Word(); s.End(); return Answer.Yes(AllocationTypes.Report()); }
                if (s.Peek() == "zones?") { s.Word(); s.End(); var report = Kettle.Platform.Profiler.StatsReport("zones since `memory zones` (totals: no frames are counted here)", 400); Kettle.Platform.Profiler.StopStats(); return Answer.Yes(report); }
                s.End();
                return Answer.Yes(string.Create(CultureInfo.InvariantCulture,
                    $"frame {k.Live?.Runtime.Frame ?? k.Frame} · main thread {GC.GetAllocatedBytesForCurrentThread()} B · all threads {GC.GetTotalAllocatedBytes(precise: true)} B · collections {GC.CollectionCount(0)}/{GC.CollectionCount(1)}/{GC.CollectionCount(2)}"));
            case "scene": return Answer.Yes(k.ActiveScene ?? "(none)");
            case "scenes": { s.End(); return Answer.Yes(string.Join("\n", k.Workspace.OpenScenes.Select(p => p == k.ActiveScene ? p + " (active)" : p))); }
            default: return null;
        }
    }

    // ---- the live game ----

    LiveBridge LiveOf() => k.Live ?? throw new CommandError("no game is running (play first)");

    string LiveNotes() => k.Live is { Notes.Count: > 0 } l ? "; " + string.Join("; ", l.Notes) : "";

    Answer Reset(Scanner s, Who who)
    {
        var live = LiveOf();
        if (s.Peek() == "scene") { s.Word(); s.End(); live.RestartScene(k.ActiveScene, who); return Answer.Yes("restarted " + k.ActiveScene); }
        var (o, c, f) = Address(s);
        s.End();
        if (c == null) { live.ResetObject(k.ActiveScene, o.Id, who); return Answer.Yes($"reset {o.Name}"); }
        if (f != null) { live.ResetField(k.ActiveScene, o.Id, c.Id, f, who); return Answer.Yes($"reset {o.Name}.{c.Type}.{f}"); }
        var lb = live.Active?.Component(o.Id, c.Id) ?? throw new CommandError("that component isn't live");
        var names = lb is DataComponent d ? d.fields.Select(x => x.Key).Concat(c.Fields.Select(x => x.Key)).Distinct().ToList() : lb.componentType.Fields.Select(x => x.Name).ToList();
        foreach (var n in names) live.ResetField(k.ActiveScene, o.Id, c.Id, n, who);
        return Answer.Yes($"reset {o.Name}.{c.Type} ({names.Count} fields)");
    }

    /// <summary><c>live obj[.Type[i]][.field]</c>: the running game's value. Objects a script spawned are found by
    /// their live path.</summary>
    Answer Live(Scanner s)
    {
        if (s.Peek() == "file")
        {
            // live file "path" ADDRESS: a data asset's field as the running game has it (`now file` may have changed it)
            s.Word();
            string path = s.Text(), address = s.Word();
            s.End();
            return Answer.Yes(LiveOf().Runtime.GetAssetField(path, LiveBridge.AssetField(address))?.ToJson()
                              ?? throw new CommandError($"nothing running has loaded {path} (or it has no {address})"));
        }
        var scene = LiveOf().Active ?? throw new CommandError(k.ActiveScene + " isn't running");
        string token = s.ObjectToken();
        Entity e;
        if (token == "this") e = k.Selection.Selected.Count > 0 ? scene.Find(k.Selection.Selected[0]) : throw new CommandError("nothing is selected");
        else if (token.StartsWith('#') && ObjectId.TryParse(token.AsSpan(1), out var id)) e = scene.Find(id);
        else e = (k.Scene.FindPath(token) is { } so ? scene.Find(so.Id) : null) ?? scene.Find(token);
        // not in the open scene: another running one (what the game moved to DontDestroyOnLoad, its player say)
        if (e == null && token != "this" && !token.StartsWith('#'))
            foreach (var other in LiveOf().Runtime.Scenes) if (other != scene && other.Find(token) is { } found) { e = found; break; }
        if (e == null) throw k.Scene.FindPath(token) == null && !token.StartsWith('#') && token != "this" ? NoObject(token)
            : new CommandError($"\"{token}\" isn't running (it's saved, but not in the game now: play first, or it was removed while playing)");
        if (!s.TryChar('.'))
        {
            s.End();
            return Answer.Yes(Value.Object(("id", Value.Of(e.id.ToString())), ("name", Value.Of(e.name)), ("path", Value.Of(e.path)), ("spawned", Value.Of(e.spawned)),
                ("components", Value.Array(e.components.Where(b => !b.isDestroyed).Select(b => Value.Of(b.TypeName + (b.componentName != null ? $"[\"{b.componentName}\"]" : "")))))).ToJson());
        }
        string type = s.Identifier();
        int index = 0; string cname = null;
        if (s.TryChar('['))
        {
            if (s.PeekChar() == '"') cname = s.Text(); else index = int.Parse(s.Until(']'), CultureInfo.InvariantCulture);
            s.Expect(']');
        }
        Behaviour b = null;
        int seen = 0;
        foreach (var x in e.components)
        {
            if (x.isDestroyed || x.TypeName != type) continue;
            if (cname != null ? x.componentName == cname : seen++ == index) { b = x; break; }
        }
        if (b == null) throw new CommandError($"{e.name} has no live {type}{(cname != null ? $"[\"{cname}\"]" : index > 0 ? $"[{index}]" : "")}");
        if (!s.TryChar('.'))
        {
            s.End();
            var fields = b is DataComponent d ? d.fields : b.componentType.Fields.Select(f => new KeyValuePair<string, Value>(f.Name, f.Get(b))).ToList();
            return Answer.Yes(Value.Object(fields).ToJson());
        }
        string field = s.Identifier();
        s.End();
        try { return Answer.Yes(scene.Read(b, field)?.ToJson() ?? "(none)"); }
        catch (KeyNotFoundException ex) { throw new CommandError(ex.Message); }
    }

    // ---- addresses ----

    static void Need(object x, string what) { if (x == null) throw new CommandError("expected " + what); }

    ObjectData Obj(Scanner s)
    {
        var scene = k.Scene;
        string token = s.ObjectToken();
        if (token == "this")
        {
            if (k.Selection.Selected.Count == 0) throw new CommandError("nothing is selected");
            var first = k.Selection.Selected[0];
            if (scene.Get(first) is { } selected) return selected;
            if (nowLive == null && nowFallback == null) throw new CommandError("what's selected only runs (made for now): use `now`");
            return LiveObj(nowLive ?? nowFallback, "#" + first);
        }
        if (nowLive != null) return LiveObj(nowLive, token);
        if (token.StartsWith('#') && ObjectId.TryParse(token.AsSpan(1), out var id))
            return scene.Get(id) ?? (nowFallback != null && nowFallback.Find(id) != null ? LiveObj(nowFallback, token) : null)
                   ?? throw new CommandError($"no object {token} in {k.ActiveScene}");
        // while it runs, what the game spawned (or was made for now) by its path too: `select "NetworkPlayer (Offline)"`
        return scene.FindPath(token) ?? (nowFallback?.Find(token) is { destroyed: false } ? LiveObj(nowFallback, token) : null)
               ?? throw NoObject(token);
    }

    /// <summary><c>obj[.Type[[i]|["name"]][.field]]</c></summary>
    (ObjectData o, ComponentData c, string field) Address(Scanner s)
    {
        var o = Obj(s);
        if (!s.TryChar('.')) return (o, null, null);
        string type = s.Identifier();
        ComponentData c;
        if (s.TryChar('['))
        {
            if (s.PeekChar() == '"') { string name = s.Text(); s.Expect(']'); c = o.GetComponentNamed(type, name) ?? throw new CommandError($"{o.Name} has no {type} named \"{name}\""); }
            else { int i = int.Parse(s.Until(']'), CultureInfo.InvariantCulture); s.Expect(']'); c = o.GetComponent(type, i) ?? throw new CommandError($"{o.Name} has no {type}[{i}]"); }
        }
        else c = o.GetComponent(type) ?? throw new CommandError($"{o.Name} has no {type}{Nearest(type, o.Components.Select(x => x.Type))}; it has {string.Join(", ", o.Components.Select(x => x.Type).Distinct())}");
        if (!s.TryChar('.')) return (o, c, null);
        return (o, c, s.Identifier());
    }

    static string Unquote(string t)
    {
        t = t.Trim();
        return t.Length >= 2 && t[0] == '"' && t[^1] == '"' ? JsonSerializer.Deserialize<string>(t, KernelJson.Default.String) : t;
    }

    /// <summary>A tiny scanner over one line.</summary>
    sealed class Scanner
    {
        readonly string t;
        int i;
        public Scanner(string text) { t = text; }
        public bool AtEnd { get { Skip(); return i >= t.Length; } }
        void Skip() { while (i < t.Length && char.IsWhiteSpace(t[i])) i++; }
        public char PeekChar() { Skip(); return i < t.Length ? t[i] : '\0'; }
        public void End() { if (!AtEnd) throw new CommandError($"unexpected \"{t[i..]}\"") { Syntax = true }; }
        public string Rest() { Skip(); string r = t[i..].Trim(); i = t.Length; return r; }

        public string Word()
        {
            Skip();
            int start = i;
            while (i < t.Length && !char.IsWhiteSpace(t[i])) i++;
            return t[start..i];
        }

        public string Peek() { int save = i; string w = Word(); i = save; return w; }
        public bool TryChar(char c) { if (i < t.Length && t[i] == c) { i++; return true; } return false; }
        public void Expect(char c) { if (!TryChar(c)) throw new CommandError($"expected '{c}' at \"{(i < t.Length ? t[i..] : "the end")}\"") { Syntax = true }; }

        public string Until(char c)
        {
            Skip();
            int start = i;
            while (i < t.Length && t[i] != c && !char.IsWhiteSpace(t[i])) i++;
            return t[start..i];
        }

        public string Identifier()
        {
            int start = i;
            while (i < t.Length && (char.IsLetterOrDigit(t[i]) || t[i] == '_')) i++;
            if (i == start) throw new CommandError($"expected a name at \"{(i < t.Length ? t[i..] : "the end")}\"") { Syntax = true };
            return t[start..i];
        }

        /// <summary>A quoted JSON string or a bare word.</summary>
        public string Text()
        {
            Skip();
            if (i < t.Length && t[i] == '"') return JsonSerializer.Deserialize<string>(QuotedRaw(), KernelJson.Default.String);
            string w = Word();
            if (w.Length == 0) throw new CommandError("expected a name or \"text\"") { Syntax = true };
            return w;
        }

        string QuotedRaw()
        {
            int start = i++;
            while (i < t.Length && t[i] != '"') { if (t[i] == '\\') i++; i++; }
            if (i >= t.Length) throw new CommandError("unclosed quote") { Syntax = true };
            i++;
            return t[start..i];
        }

        /// <summary>An object: #id, "quoted/path", or a bare path up to '.', whitespace or '='.</summary>
        public string ObjectToken()
        {
            Skip();
            if (i < t.Length && t[i] == '"') return JsonSerializer.Deserialize<string>(QuotedRaw(), KernelJson.Default.String);
            int start = i;
            while (i < t.Length && t[i] != '.' && !char.IsWhiteSpace(t[i]) && t[i] != '=') i++;
            if (i == start) throw new CommandError("expected an object (a path, #id or this)") { Syntax = true };
            return t[start..i];
        }

        static readonly Regex Number = new(@"\G-?(0|[1-9]\d*)(\.\d+)?([eE][+-]?\d+)?(?=[\s,)\]}]|$)", RegexOptions.Compiled);
        static readonly Regex Colour = new(@"\G#([0-9a-fA-F]{6}|[0-9a-fA-F]{8})(?=[\s,)\]}]|$)", RegexOptions.Compiled);

        public Value Value(Kernel k)
        {
            Skip();
            if (i >= t.Length) throw new CommandError("expected a value: a number, (x, y, z), #RRGGBB, true, \"text\" …");
            char c = t[i];
            if (c == '(')
            {
                i++;
                var items = new List<Value>();
                while (true)
                {
                    Skip();
                    if (TryChar(')')) break;
                    items.Add(Value(k));
                    Skip();
                    if (TryChar(',')) continue;
                    Expect(')');
                    break;
                }
                return Kettle.Value.Array(items);
            }
            if (c == '[' || c == '{')
            {
                int start = i, depth = 0;
                bool inString = false;
                for (; i < t.Length; i++)
                {
                    char x = t[i];
                    if (inString) { if (x == '\\') i++; else if (x == '"') inString = false; continue; }
                    if (x == '"') inString = true;
                    else if (x == '[' || x == '{') depth++;
                    else if ((x == ']' || x == '}') && --depth == 0) { i++; break; }
                }
                return Kettle.Value.ParseJson(t[start..i]);
            }
            if (c == '"') return Kettle.Value.Of(JsonSerializer.Deserialize<string>(QuotedRaw(), KernelJson.Default.String));
            if (c == '@')
            {
                i++;
                var obj = ObjectToken();
                var scene = k.Scene;
                var o = obj.StartsWith('#') && ObjectId.TryParse(obj.AsSpan(1), out var id) ? scene.Get(id) : scene.FindPath(obj);
                if (o == null) throw new CommandError($"no object \"{obj}\" to refer to");
                return Kettle.Value.Ref(o.Id, scene.PathOf(o.Id));
            }
            var m = Number.Match(t, i);
            if (m.Success) { i += m.Length; return Kettle.Value.Number(m.Value); }
            m = Colour.Match(t, i);
            if (m.Success) { i += m.Length; return Kettle.Value.Of(m.Value.ToUpperInvariant()); }
            int s0 = i;
            while (i < t.Length && !char.IsWhiteSpace(t[i]) && t[i] != ',' && t[i] != ')') i++;
            string w = t[s0..i];
            if (w.StartsWith("asset:", StringComparison.Ordinal))
            {
                string path = w[6..];
                var e = k.Workspace.Files.Get(path) ?? throw new CommandError($"no file {path}; files lists them");
                return Kettle.Value.Asset(e.Id, e.Path);
            }
            return w switch { "true" => Kettle.Value.True, "false" => Kettle.Value.False, "null" => throw new CommandError("use clear to go back to the default"), _ => Kettle.Value.Of(w) };
        }
    }
}

[System.Text.Json.Serialization.JsonSerializable(typeof(string))]
partial class KernelJson : System.Text.Json.Serialization.JsonSerializerContext { }
