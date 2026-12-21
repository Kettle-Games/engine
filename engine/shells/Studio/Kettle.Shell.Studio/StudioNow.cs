using System.Numerics;
using Kettle.Kernel;
using Kettle.UI;

namespace Kettle.Shells.Studio;

using Rect = Kettle.UI.Rect;

/// <summary>Running and Live edit (docs/EditorLook.md, fifth round; it replaced Start and Now). Stopped, the inspector
/// edits the scene. Running, it shows the running game's values; with Live edit on (the default) an edit changes the
/// running game and the scene both; off, the running game only, and Stop offers to keep them. A value the game moved
/// says what drives it under it (a gear and "Physics", "Walker"). Objects the game spawned are in the hierarchy, marked
/// runtime, with Keep.</summary>
public sealed partial class StudioShell
{
    /// <summary>A field where the running game differs from the scene.</summary>
    public sealed class NowField
    {
        public Value Live;
        /// <summary>What drives it ("Physics", "Player Controller"), null for a person's change.</summary>
        public string Driver;
        public bool ForNow;
    }

    /// <summary>The selected object's fields that differ, by component and field (remade a few times a second while
    /// it runs, not per frame).</summary>
    public Dictionary<(ObjectId comp, string field), NowField> NowFields { get; private set; } = new();
    /// <summary>How many of its values were changed by a person this run.</summary>
    public int ForNowCount;
    ObjectId nowOf;
    int nowSeen = -1, nowEditsSeen = -1, nowStamp;
    float nowLeft;
    long nowFrame = -1;
    object nowScene;
    bool nowRunning;

    /// <summary>The running scene (or, stopped, the scene held at its start), when there's one for the open scene.</summary>
    LiveScene LiveNow => k.Live?.Active;

    /// <summary>Remakes <see cref="NowFields"/> when the selection, the base or the run's changes change, and four
    /// times a second while the game runs. Stopped there's nothing to apply: the held scene is the base.</summary>
    void RefreshNow(ObjectId id, float dt)
    {
        var live = LiveNow;
        bool running = Running;
        nowLeft -= dt;
        int seen = k.History.Timeline.Count, edits = k.Live?.NowEdits.Version ?? -1;
        long frame = k.Live?.Runtime.Frame ?? -1;   // the game moved on (running, or stepped while paused)
        bool moved = frame != nowFrame && nowLeft <= 0;
        if (id == nowOf && seen == nowSeen && edits == nowEditsSeen && ReferenceEquals(nowScene, live) && running == nowRunning && !moved) return;
        // only the game moved: a field read as its own type and the same as last time keeps what it had
        bool onlyMoved = id == nowOf && seen == nowSeen && edits == nowEditsSeen && ReferenceEquals(nowScene, live) && running == nowRunning;
        if (!onlyMoved) rawSeen.Clear();
        nowOf = id; nowSeen = seen; nowEditsSeen = edits; nowScene = live; nowLeft = 0.25f; nowFrame = frame; nowRunning = running;
        // read into the spare, then keep it only if something differs: a still object's inspector isn't remade
        var next = nowSpare;
        next.Clear();
        int forNowCount = 0;
        var e = running ? live?.Find(id) : null;
        var o = k.ActiveScene != null && k.Scene.Contains(id) ? k.Scene.Get(id) : null;
        if (e != null && o != null)
            foreach (var c in o.Components)
            {
                var b = e.GetComponent(c.Id);
                if (b == null || b.isDestroyed) continue;
                foreach (var (name, saved) in StartValuesOf(c, b, seen))
                {
                    // a long list (a ScatterField's 17,736 trees) isn't read back from the game four times a second: the game
                    // doesn't move those, and reading it would make thousands of values each time
                    if (saved is { Kind: ValueKind.Array, Count: > LongList }) continue;
                    if (Unchanged(b, name, (c.Id, name)))
                    {
                        if (NowFields.TryGetValue((c.Id, name), out var kept)) { next[(c.Id, name)] = kept; if (kept.ForNow) forNowCount++; }
                        continue;
                    }
                    Value now;
                    try { now = live.Read(b, name); } catch (KeyNotFoundException) { continue; }
                    if (now == null || saved != null && (Value.Same(saved, now) || FieldBinding.Same(saved, now) || SameSwitch(saved, now) || SameAsFloats(saved, now))) continue;
                    bool forNow = k.Live.NowEdits.Has(live, id, c.Id, name);
                    if (forNow) forNowCount++;
                    next[(c.Id, name)] = NowFields.TryGetValue((c.Id, name), out var was) && was.ForNow == forNow && Value.Same(was.Live, now) ? was
                        : new NowField { Live = now, ForNow = forNow, Driver = forNow ? null : Driver(e, c.Type, name) };
                }
            }
        ForNowCount = forNowCount;
        bool same = next.Count == NowFields.Count;
        if (same) foreach (var (key, f) in next) if (!NowFields.TryGetValue(key, out var was) || !ReferenceEquals(was, f)) { same = false; break; }
        if (same) return;
        nowSpare = NowFields;
        NowFields = next;
        nowStamp++;
    }
    Dictionary<(ObjectId comp, string field), NowField> nowSpare = new();

    // the last raw read of each field that reads as its own type (a float, a vector, a colour …), as four floats
    readonly Dictionary<(ObjectId comp, string field), Vector4> rawSeen = new();

    /// <summary>True when the field reads as its own type with no boxing (FieldBinding.TryRead) and is what it was at
    /// the last read: then nothing about it changed, and no <see cref="Value"/> is made for it.</summary>
    bool Unchanged(Behaviour b, string name, (ObjectId, string) key)
    {
        if (b is DataComponent || b.componentType?.Field(name) is not { } f) return false;
        Vector4 raw;
        var t = f.FieldType;
        if (t == typeof(float)) { f.TryRead(b, out float v); raw = new Vector4(v, 0, 0, 0); }
        else if (t == typeof(int)) { f.TryRead(b, out int v); raw = new Vector4(BitConverter.Int32BitsToSingle(v), 0, 0, 0); }
        else if (t == typeof(bool)) { f.TryRead(b, out bool v); raw = new Vector4(v ? 1 : 0, 0, 0, 0); }
        else if (t == typeof(Vector2)) { f.TryRead(b, out Vector2 v); raw = new Vector4(v, 0, 0); }
        else if (t == typeof(Vector3)) { f.TryRead(b, out Vector3 v); raw = new Vector4(v, 0); }
        else if (t == typeof(Vector4)) f.TryRead(b, out raw);
        else if (t == typeof(Quaternion)) { f.TryRead(b, out Quaternion v); raw = new Vector4(v.X, v.Y, v.Z, v.W); }
        else if (t == typeof(Color)) { f.TryRead(b, out Color v); raw = new Vector4(v.r, v.g, v.b, v.a); }
        else return false;
        if (rawSeen.TryGetValue(key, out var was) && was.Equals(raw)) return true;
        rawSeen[key] = raw;
        return false;
    }

    const int LongList = 256;

    // ---- a spawned object selected: what the game moves on it (R10Spawned's "Arrow Flight" under Position) ----

    readonly Dictionary<(ObjectId comp, string field), Value> spawnedWas = new();
    ObjectId spawnedNowOf;
    int spawnedNowVersion = -1;

    /// <summary>For a spawned object there's no saved value to differ from: a Transform field the game changed between
    /// two reads (not by a person's <c>now</c>) is driven, and stays marked while it's selected. Runs on each re-read
    /// of <see cref="LiveBridge.LiveObject"/> (four times a second at most), not per frame.</summary>
    void RefreshSpawnedNow(ObjectId id, ObjectData lo)
    {
        int version = k.Live.LiveObjectVersion;
        if (id == spawnedNowOf && version == spawnedNowVersion && nowOf == ObjectId.None) return;
        if (id != spawnedNowOf || nowOf != ObjectId.None) { spawnedWas.Clear(); NowFields.Clear(); ForNowCount = 0; nowOf = ObjectId.None; nowSeen = -1; }
        spawnedNowOf = id; spawnedNowVersion = version;
        var e = LiveNow?.Find(id);
        if (e == null) return;
        foreach (var c in lo.Components)
        {
            if (c.Type != "Transform") continue;
            foreach (var (name, v) in c.Fields)
            {
                var key = (c.Id, name);
                bool forNow = k.Live.NowEdits.Has(LiveNow, id, c.Id, name);
                if (spawnedWas.TryGetValue(key, out var was) && !forNow && !Value.Same(was, v) && !SameAsFloats(was, v) && !NowFields.ContainsKey(key))
                    NowFields[key] = new NowField { Live = v, Driver = Driver(e, c.Type, name) };
                spawnedWas[key] = v;
            }
        }
        nowStamp++;
    }

    /// <summary>The same once both are floats, as the game holds them: the file's 152.47723 and the game's
    /// 152.477234 (lists and nested classes member by member, over the members both have; a switch's 0/1 as
    /// false/true).</summary>
    static bool SameAsFloats(Value saved, Value now)
    {
        if (saved.Kind == ValueKind.Number && now.Kind == ValueKind.Number) return (float)saved.AsNumber == (float)now.AsNumber;
        if (SameSwitch(saved, now)) return true;
        if (saved.Kind != now.Kind || saved.Kind == ValueKind.Array && saved.Count != now.Count) return Value.Same(saved, now);
        if (saved.Kind == ValueKind.Array)
        {
            for (int i = 0; i < saved.Count; i++) if (!SameAsFloats(saved[i], now[i])) return false;
            return true;
        }
        if (saved.Kind == ValueKind.Object && !saved.IsRef)
        {
            for (int i = 0; i < saved.Count; i++)
                if (now.Get(saved.KeyAt(i)) is { } n && !SameAsFloats(saved[i], n)) return false;   // a member the game can't read back (Bounds) isn't a change
            return true;
        }
        return Value.Same(saved, now);
    }

    /// <summary>A switch saved as Unity writes it (0 or 1) against the running game's true or false.</summary>
    static bool SameSwitch(Value saved, Value now) => saved.Kind == ValueKind.Number && now.Kind == ValueKind.Bool && (saved.AsNumber != 0) == now.AsBool
                                                       || saved.Kind == ValueKind.Bool && now.Kind == ValueKind.Number && (now.AsNumber != 0) == saved.AsBool;

    /// <summary>A component's authorable fields with their Start (the saved value, else the code's default).</summary>
    /// <summary><see cref="StartValues"/>, kept per component until the scene's history moves (the refresh four times a
    /// second makes nothing for them).</summary>
    List<(string name, Value saved)> StartValuesOf(ComponentData c, Behaviour b, int seen)
    {
        if (startValuesSeen != seen || startValues.Count > 64) { startValuesSeen = seen; startValues.Clear(); }
        if (startValues.TryGetValue(c, out var list) && list.b == b) return list.values;
        var values = new List<(string name, Value saved)>(StartValues(c, b));
        startValues[c] = (b, values);
        return values;
    }
    readonly Dictionary<ComponentData, (Behaviour b, List<(string name, Value saved)> values)> startValues = new(ReferenceEqualityComparer.Instance);
    int startValuesSeen = -1;

    IEnumerable<(string name, Value saved)> StartValues(ComponentData c, Behaviour b)
    {
        if (c.Type == "Transform")
        {
            foreach (var (name, d) in TransformDefaults) yield return (name, c.Get(name) ?? d);
            yield break;
        }
        if (b is DataComponent d2)
        {
            foreach (var (name, v) in d2.fields) if (name != LiveScene.EnabledKey) yield return (name, c.Get(name));
            yield break;
        }
        if (b.componentType == null) yield break;
        foreach (var f in b.componentType.Fields)
        {
            if (f.Hidden || f.Name == LiveScene.EnabledKey) continue;
            Value d = null;
            try { d = FieldBinding.ToValue(b.componentType.Default(f.Name), f.FieldType); }
            catch (Exception ex) when (ex is InvalidCastException or ArgumentException or NotSupportedException) { }
            yield return (f.Name, c.Get(f.Name) ?? d);
        }
    }


    /// <summary>What has taken a value over: a script's own field is that script; an object's place is Physics with a
    /// rigidbody, the Animator with one, else its first script ("Player Controller").</summary>
    static string Driver(Entity e, string type, string field)
    {
        if (type != "Transform") return Words(type, true);
        string script = null;
        foreach (var b in e.components)
        {
            if (b.isDestroyed) continue;
            string t = b.TypeName;
            if (t is "Rigidbody" or "Rigidbody2D" or "CharacterController") return "Physics";
            if (t == "Animator") return "Animator";
            if (script == null && b is not DataComponent && Moves(b.GetType())) script = t;
        }
        return script != null ? Words(script, true) : "the game";
    }

    static readonly Dictionary<Type, bool> moves = new();

    /// <summary>Whether a behaviour runs each frame (its own Update, FixedUpdate or LateUpdate): a script that can move
    /// things, not a renderer or a collider.</summary>
    static bool Moves(Type t)
    {
        if (moves.TryGetValue(t, out bool m)) return m;
        const System.Reflection.BindingFlags own = System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.Public
            | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.DeclaredOnly;
        for (var x = t; x != null && x != typeof(Behaviour) && !m; x = x.BaseType)
            m = x.GetMethod("Update", own, Type.EmptyTypes) != null || x.GetMethod("FixedUpdate", own, Type.EmptyTypes) != null
                || x.GetMethod("LateUpdate", own, Type.EmptyTypes) != null;
        return moves[t] = m;
    }

    /// <summary>A copy of the object with the running game's values, for the inspector while running.</summary>
    ObjectData LiveCopy(ObjectId id)
    {
        var e = LiveNow?.Find(id);
        if (e == null) return null;
        var o = k.Scene.Get(id);
        var copy = new ObjectData { Id = o.Id, Name = o.Name, Parent = o.Parent, Active = o.Active };
        copy.Extra.AddRange(o.Extra);
        foreach (var c in o.Components)
        {
            var cc = c.Clone();
            foreach (var ((comp, field), nf) in NowFields)
                if (comp == c.Id) cc.Set(field, nf.Live);
            copy.Components.Add(cc);
        }
        return copy;
    }

    /// <summary>Preferences › Save play mode edits: where every object starts each run (off unless changed); the host
    /// keeps the choice. While running, each object has its own setting (the inspector's Save play mode edits, Ctrl L).</summary>
    public bool SaveEditsByDefault
    {
        get => saveEditsByDefault;
        set { saveEditsByDefault = value; if (k.Live != null) k.Live.SaveEditsByDefault = value; }
    }
    bool saveEditsByDefault;
    /// <summary>The preference was changed (the host keeps the choice).</summary>
    public event Action<bool> SaveEditsChosen;

    public void ChooseSaveEditsByDefault(bool on) { SaveEditsByDefault = on; SaveEditsChosen?.Invoke(on); }

    /// <summary>Whether an edit to <paramref name="obj"/> reaches the scene now: always stopped; running, its setting.</summary>
    bool Saves(ObjectId obj) => k.Live?.SavesEdits(obj) ?? true;
    /// <summary>Running, where this run's objects started (for edits with no one object: data assets, terrain, what you make).</summary>
    bool SavesByDefault => !Running || k.Live.RunSavesEditsByDefault;

    /// <summary>The verb the inspector's edits are sent with: the scene's base (set; the running game follows it), or while
    /// running for an object that doesn't save its edits, the running game only (now).</summary>
    string SetVerb => Saves(Selected()) ? "set" : "now";

    /// <summary>Ctrl L, or the inspector's switch: flips Save play mode edits for the selection (while running).</summary>
    public void ToggleSaveEdits()
    {
        if (!Running) return;
        var sel = k.Selection.Selected;
        if (sel.Count == 0) return;
        ObjectId first = default;
        foreach (var id in sel) if (k.Live.CanSaveEdits(id)) { first = id; break; }
        if (first.IsNone) return;
        string to = Saves(first) ? "off" : "on";
        foreach (var id in sel) if (k.Live.CanSaveEdits(id)) Commands.Send($"save edits #{id} {to}");
    }

    const float DriverLineH = 15;

    /// <summary>Whether a field has a line under it saying what drives it (the game moved it, running).</summary>
    bool DrivenLine(ComponentData comp, FieldModel f) =>
        f != null && Running && NowFields.Count > 0 && NowFields.TryGetValue((comp.Id, f.F.name), out var nf) && nf.Driver != null;

    /// <summary>Under a value the game moved while running: a gear and what drives it ("Physics", "Walker").</summary>
    void DriverLine(Rect edit, ComponentData comp, FieldModel f)
    {
        if (!Running || NowFields.Count == 0 || !NowFields.TryGetValue((comp.Id, f.F.name), out var nf) || nf.Driver == null) return;
        var c = ui.Canvas;
        float gy = edit.Bottom + 3;
        Gear(c, new Vector2(edit.X + 5, gy + 6), Theme.Dim);
        c.Text(edit.X + 15, gy, nf.Driver, Theme.Dim, TextSize.Small);
    }

    // ---- Stop with Live edit off: your changes from the run, offered to keep ----

    /// <summary>Stop's offer: the lines that would keep your changes from the run (`set …`, `file set …`).</summary>
    readonly List<string> unkept = new();
    /// <summary>And the data assets' fields: each `file set "path" ADDRESS ` prefix with the value you gave it last.</summary>
    readonly List<(string prefix, string value)> runOnlyFiles = new();
    object runOnlyOf;
    Action keepThem;
    /// <summary>The `file set` prefixes of data assets' fields (the library's pane), which `now file` can reach.</summary>
    readonly HashSet<string> dataPrefixes = new();

    void NewRun() { if (!ReferenceEquals(runOnlyOf, LiveNow)) { runOnlyFiles.Clear(); runOnlyOf = LiveNow; } }

    /// <summary>Sends an edit (the kernel remembers what reached the running game only, for Stop's offer; not a drag's
    /// <c>now</c> on an object that saves its edits).</summary>
    bool SendEdit(string verb, string address, string value) => Commands.Send($"{verb} {address} {value}");

    /// <summary>What you gave a data asset's field for this run only (Live off), shown in place of the file's.</summary>
    string RunFileValue(string prefix)
    {
        if (prefix == null || runOnlyFiles.Count == 0 || !Running || !ReferenceEquals(runOnlyOf, LiveNow)) return null;
        foreach (var (p, v) in runOnlyFiles) if (p == prefix) return v;
        return null;
    }

    /// <summary>A data asset's field (<c>file set</c> prefix and value): with Live off while running, the running game's
    /// copy only (<c>now file</c>), remembered for Stop; otherwise the file (the running game follows it).</summary>
    bool SendFileEdit(string prefix, string value)
    {
        if (!(Running && !SavesByDefault && dataPrefixes.Contains(prefix))) return Commands.Send(prefix + value);
        bool ok = Commands.Send("now file " + prefix["file set ".Length..] + value);
        if (ok)
        {
            NewRun();
            int at = runOnlyFiles.FindIndex(p => p.prefix == prefix);
            if (at >= 0) runOnlyFiles[at] = (prefix, value); else runOnlyFiles.Add((prefix, value));
        }
        return ok;
    }

    /// <summary>A structure edit made for this run only: no toast (edits never toast, EditorSpec 4.10); Stop offers it.</summary>
    static void SaidForNow(string answer) { }

    /// <summary>Before Stop: your changes this run that only reached the running game, with their values now (the kernel's).</summary>
    void NoteUnkept()
    {
        unkept.Clear();
        if (k.Live != null) unkept.AddRange(k.Live.UnkeptLines());
        runOnlyFiles.Clear();
    }

    /// <summary>After Stop: "N changes from this run weren't kept · Keep them" (one undo step).</summary>
    void OfferUnkept()
    {
        Toasts.ExpireKey("for this run only");   // the run is over: Stop's toast says what wasn't kept
        if (unkept.Count == 0) return;
        var lines = unkept.ToArray();
        keepThem = () =>
        {
            Commands.Send($"begin {Lines.Quote($"keep {lines.Length} change{(lines.Length == 1 ? "" : "s")} from the run")}");
            foreach (var line in lines) Commands.Send(line);
            Commands.Send("end");
        };
        Toasts.Offer(lines.Length == 1 ? "Stopped · 1 change from this run wasn't kept" : $"Stopped · {lines.Length} changes from this run weren't kept",
            lines.Length == 1 ? "Keep it" : "Keep them", keepThem, Who.Mouse, Icon.Stop, lines.Length == 1 ? "1 change" : $"{lines.Length} changes");
        unkept.Clear();
    }

    static void Gear(UiCanvas c, Vector2 at, Color ink)
    {
        c.RoundFill(new Rect(at.X - 4, at.Y - 4, 8, 8), 4, ink);
        for (int i = 0; i < 4; i++)
        {
            float a = i * MathF.PI / 4;
            var d = new Vector2(MathF.Cos(a), MathF.Sin(a)) * 5f;
            c.Line(at - d, at + d, ink, 2);
        }
        c.RoundFill(new Rect(at.X - 1.5f, at.Y - 1.5f, 3, 3), 1.5f, Theme.Panel with { a = 1 });
    }

    // ---- running, the handles are on the running object, and a drag moves it there only ----

    /// <summary>The running object the handles hold: while running, the selection's live copy; stopped, null (the base).</summary>
    Entity HandleLive(ObjectId id) => Running && !ItemOf(id) && LiveNow?.Find(id) is { transform: not null } e ? e : null;
    /// <summary>Where the selected object's handles are on screen (their centre: the move tool's ground square), or null.</summary>
    public Vector2? HandleOnScreen() => Selected() is { IsNone: false } id ? ScreenOf(HandleWorld(id).Translation) : null;

    Matrix4x4 HandleWorld(ObjectId id) => ItemOf(id) ? ItemWorld() : HandleLive(id) is { } e ? e.transform.localToWorldMatrix : Placement.World(k.Scene, id);
    Matrix4x4 HandleParentWorld(ObjectId id) => ItemOf(id) ? Placement.World(k.Scene, id) : HandleLive(id) is { } e
        ? e.parent?.transform?.localToWorldMatrix ?? Matrix4x4.Identity
        : Placement.ParentWorld(k.Scene, id);

    // ---- runtime objects: what the game spawned, in the hierarchy with Keep ----

    readonly List<Entity> runtimeRows = new();
    int runtimeSeenFrame = -1;

    /// <summary>The running scene's spawned objects that aren't in the scene (top-level ones: their children go
    /// with them), remade a few times a second.</summary>
    IReadOnlyList<Entity> RuntimeObjects()
    {
        var live = LiveNow;
        if (live == null)
        {
            runtimeRows.Clear();
            if (runtimeHash != 0) { runtimeHash = 0; runtimeVersion++; }
            return runtimeRows;
        }
        int frame = (int)(k.Live.Runtime.Frame / 15);
        if (frame == runtimeSeenFrame && ReferenceEquals(runtimeOf, live)) return runtimeRows;
        bool sameScene = ReferenceEquals(runtimeOf, live);
        runtimeSeenFrame = frame; runtimeOf = live;
        // which of them there are, without allocating (the scene's entities are a dictionary's values): only when that
        // set changes are the rows, their paths and their texts made again
        int hash = 0, count = 0;
        if (live.Entities is Dictionary<ObjectId, Entity>.ValueCollection all)
        {
            foreach (var e in all) if (Listed(e)) { hash += e.id.GetHashCode() * 16777619; count++; }
        }
        else foreach (var e in live.Entities) if (Listed(e)) { hash += e.id.GetHashCode() * 16777619; count++; }
        hash = hash * 31 + count;
        if (sameScene && hash == runtimeHash && count == runtimeRows.Count) return runtimeRows;
        runtimeRows.Clear();
        runtimePaths.Clear();
        foreach (var e in live.Entities) if (Listed(e)) runtimePaths.Add((e.path, e));
        runtimePaths.Sort((x, y) => string.CompareOrdinal(x.path, y.path));
        runtimeTexts.Clear();
        foreach (var (path, e) in runtimePaths)
        {
            runtimeRows.Add(e);
            runtimeTexts.Add(("runtime " + path, "keep " + path, "select #" + e.id, e.name));
        }
        // the hierarchy remakes its rows only when the set changed
        if (hash != runtimeHash || !sameScene) { runtimeHash = hash; runtimeVersion++; }
        return runtimeRows;
    }

    bool Listed(Entity e) => e.spawned && !e.destroyed && !k.Scene.Contains(e.id) && (e.parent == null || !e.parent.spawned || k.Scene.Contains(e.parent.id));
    readonly List<(string path, Entity e)> runtimePaths = new();
    LiveScene runtimeOf;
    int runtimeHash, runtimeVersion;
    readonly List<(string rowId, string keepId, string selectLine, string label)> runtimeTexts = new();

    /// <summary>A spawned object's row (one of <see cref="RuntimeObjects"/>, at <paramref name="i"/>): like any row, with
    /// a "spawned" tag (EditorSpec 4.1, R10RunEditor). They go at Stop: no Keep.</summary>
    void RuntimeRow(Rect row, int depth, int i)
    {
        var rows = runtimeRows;
        if (i >= rows.Count || i >= runtimeTexts.Count) return;
        var (rowId, _, selectLine, label) = runtimeTexts[i];
        var sel = k.Selection.Selected;
        bool on = sel.Count == 1 && sel[0] == rows[i].id;
        if (ObjectRow(row, depth, false, false, Icon.Object, label, on, rows[i].activeSelf, false, rowId, null, "spawned") == 2 && !on)
            Commands.Send(selectLine);
    }
}
