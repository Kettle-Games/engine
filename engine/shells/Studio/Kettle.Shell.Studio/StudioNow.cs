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
    public readonly Dictionary<(ObjectId comp, string field), NowField> NowFields = new();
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
        nowOf = id; nowSeen = seen; nowEditsSeen = edits; nowScene = live; nowLeft = 0.25f; nowFrame = frame; nowRunning = running;
        int before = NowFields.Count;
        NowFields.Clear();
        ForNowCount = 0;
        var e = running ? live?.Find(id) : null;
        var o = k.ActiveScene != null && k.Scene.Contains(id) ? k.Scene.Get(id) : null;
        if (e == null || o == null) { if (before > 0) nowStamp++; return; }
        foreach (var c in o.Components)
        {
            var b = e.GetComponent(c.Id);
            if (b == null || b.isDestroyed) continue;
            foreach (var (name, saved) in StartValues(c, b))
            {
                // a long list (a ScatterField's 17,736 trees) isn't read back from the game four times a second: the game
                // doesn't move those, and reading it would make thousands of values each time
                if (saved is { Kind: ValueKind.Array, Count: > LongList }) continue;
                Value now;
                try { now = live.Read(b, name); } catch (KeyNotFoundException) { continue; }
                if (now == null || saved != null && (Value.Same(saved, now) || FieldBinding.Same(saved, now) || SameSwitch(saved, now) || SameAsFloats(saved, now))) continue;
                bool forNow = k.Live.NowEdits.Has(live, id, c.Id, name);
                if (forNow) ForNowCount++;
                NowFields[(c.Id, name)] = new NowField
                {
                    Live = now, ForNow = forNow,
                    Driver = forNow ? null : Driver(e, c.Type, name),
                };
            }
        }
        nowStamp++;
    }

    const int LongList = 256;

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

    /// <summary>Live edit (one editor-wide setting, kept per person, on by default): while running, your edits change the
    /// running game and are kept in the scene too, as stopped (History records them). Off, they last until Stop, and
    /// Stop offers to keep them.</summary>
    public bool LiveEdit = true;
    /// <summary>The Live edit switch was flipped (the host keeps the choice).</summary>
    public event Action<bool> LiveEditChosen;

    /// <summary>The verb a field's edit is sent with: the scene's base (set; the running game follows it), or with Live
    /// edit off while running, the running game only (now).</summary>
    string SetVerb => Running && !LiveEdit ? "now" : "set";

    /// <summary>Live edit (Ctrl L, or the run control's last part): flips it; the host keeps the choice. The pen on the
    /// run control says which (its tooltip says what it means).</summary>
    public void ToggleLive()
    {
        LiveEdit = !LiveEdit;
        LiveEditChosen?.Invoke(LiveEdit);
    }

    const string RunOnlyKey = "for this run only";

    /// <summary>Live edit off, an edit while running: one quiet toast, "For this run only · Walk speed 3.2 → 4.0 · Keep"
    /// (edits in quick succession update it); Keep keeps that change in the scene (EditorSpec 4.10).</summary>
    void SayRunOnly(string label, string before, string after, string keepLine, Action forget)
    {
        string text = before != null && before != after ? $"For this run only · {label} {before} → {after}" : $"For this run only · {label} {after}";
        Toasts.OfferOnce(RunOnlyKey, text, "Keep", () => { forget(); Commands.Send(keepLine); }, icon: Icon.LiveEditOff);
    }

    static string PlainOf(string json)
    {
        try { return Lines.Plain(Value.ParseJson(json)); }
        catch (Exception e) when (e is FormatException or System.Text.Json.JsonException or InvalidOperationException) { return json; }
    }

    static string FieldLabel(string address)
    {
        int dot = address.LastIndexOf('.');
        return Words(dot < 0 ? address : address[(dot + 1)..], true);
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
    /// <summary>What you changed this run in the running game only (Live edit off): the addresses, in order.</summary>
    readonly List<string> runOnly = new();
    /// <summary>And the data assets' fields: each `file set "path" ADDRESS ` prefix with the value you gave it last.</summary>
    readonly List<(string prefix, string value)> runOnlyFiles = new();
    object runOnlyOf;
    Action keepThem;
    /// <summary>The `file set` prefixes of data assets' fields (the library's pane), which `now file` can reach.</summary>
    readonly HashSet<string> dataPrefixes = new();

    void NewRun() { if (!ReferenceEquals(runOnlyOf, LiveNow)) { runOnly.Clear(); runOnlyFiles.Clear(); runOnlyOf = LiveNow; } }

    /// <summary>Sends an edit; one that only reaches the running game (Live edit off) is remembered for Stop.</summary>
    bool SendEdit(string verb, string address, string value)
    {
        bool runOnlyEdit = verb == "now" && !LiveEdit;   // with Live edit on the scene has it already
        string before = runOnlyEdit && k.Run("live " + address, Who.Check) is { Ok: true } was ? PlainOf(was.Text) : null;
        bool ok = Commands.Send($"{verb} {address} {value}");
        if (ok && runOnlyEdit)
        {
            NewRun();
            address = IdAddress(address);   // a path breaks once the object is renamed or moved for now
            if (!runOnly.Contains(address)) runOnly.Add(address);
            string after = k.Run("live " + address, Who.Check) is { Ok: true } now ? now.Text : value;
            SayRunOnly(FieldLabel(address), before, PlainOf(after), $"set {address} {after}", () => runOnly.Remove(address));
        }
        return ok;
    }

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
        if (!(Running && !LiveEdit && dataPrefixes.Contains(prefix))) return Commands.Send(prefix + value);
        bool ok = Commands.Send("now file " + prefix["file set ".Length..] + value);
        if (ok)
        {
            NewRun();
            int at = runOnlyFiles.FindIndex(p => p.prefix == prefix);
            if (at >= 0) runOnlyFiles[at] = (prefix, value); else runOnlyFiles.Add((prefix, value));
            string field = prefix.TrimEnd();
            SayRunOnly(FieldLabel(field[(field.LastIndexOf(' ') + 1)..]), null, value, prefix + value,
                       () => runOnlyFiles.RemoveAll(p => p.prefix == prefix));
        }
        return ok;
    }

    /// <summary>An address with its object as <c>#id</c> (<c>Player.Walker.speed</c> → <c>#ab12….Walker.speed</c>).</summary>
    string IdAddress(string address)
    {
        int dot = address.IndexOf('.');
        if (dot <= 0 || address[0] == '#') return address;
        return k.Scene.FindPath(address[..dot]) is { } o ? "#" + o.Id + address[dot..] : address;
    }

    /// <summary>The object an <c>#id.…</c> address is on.</summary>
    static ObjectId AddressObject(string address)
    {
        int dot = address.IndexOf('.');
        return address.Length > 1 && address[0] == '#' && dot > 1 && ObjectId.TryParse(address[1..dot], out var id) ? id : default;
    }

    /// <summary>A structure edit made for this run only (Live edit off): said, with no Keep (Stop offers them all).</summary>
    void SaidForNow(string answer)
    {
        const string tail = " for now (Stop takes it away)";
        if (answer.EndsWith(tail, StringComparison.Ordinal)) answer = answer[..^tail.Length];
        if (answer.Length > 0) answer = char.ToUpperInvariant(answer[0]) + answer[1..];
        Toasts.OfferOnce("for this run only", "For this run only · " + Lines.Short(answer, 70), null, null, Who.Mouse, Icon.LiveEditOff);
    }

    /// <summary>Before Stop: your changes this run that only reached the running game, with their values now.</summary>
    void NoteUnkept()
    {
        unkept.Clear();
        // what was made, moved or taken away for now, first (field changes may be on those objects)
        if (LiveNow is { } running) unkept.AddRange(k.Live.NowStructure.Lines(running));
        if (!ReferenceEquals(runOnlyOf, LiveNow)) { runOnly.Clear(); runOnlyFiles.Clear(); return; }
        foreach (var address in runOnly)
        {
            if (LiveNow is { } live && AddressObject(address) is { IsNone: false } obj && k.Live.NowStructure.Deletes(live, obj)) continue;   // gone for now
            if (k.Run("live " + address, Who.Check) is { Ok: true } a) unkept.Add($"set {address} {a.Text}");
        }
        foreach (var (prefix, value) in runOnlyFiles) unkept.Add(prefix + value);
        runOnly.Clear();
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
            lines.Length == 1 ? "Keep it" : "Keep them", keepThem, Who.Mouse, Icon.Stop);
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
        if (live == null) { runtimeRows.Clear(); return runtimeRows; }
        int frame = (int)(k.Live.Runtime.Frame / 15);
        if (frame == runtimeSeenFrame && ReferenceEquals(runtimeOf, live)) return runtimeRows;
        runtimeSeenFrame = frame; runtimeOf = live;
        runtimeRows.Clear();
        foreach (var e in live.Entities)
            if (e.spawned && !e.destroyed && !k.Scene.Contains(e.id) && (e.parent == null || !e.parent.spawned || k.Scene.Contains(e.parent.id)))
                runtimeRows.Add(e);
        runtimeRows.Sort((x, y) => string.CompareOrdinal(x.path, y.path));
        runtimeTexts.Clear();
        foreach (var e in runtimeRows) runtimeTexts.Add(("runtime " + e.path, "keep " + e.path, "keep #" + e.id, e.parent != null ? e.parent.name + " › " + e.name : e.name));
        return runtimeRows;
    }
    LiveScene runtimeOf;
    readonly List<(string rowId, string keepId, string keepCommand, string label)> runtimeTexts = new();
    static readonly Color RuntimeInk = new(0.72f, 0.74f, 0.76f, 1);

    /// <summary>The runtime objects' rows from <paramref name="y"/>: grey, marked runtime, with Keep (it joins the
    /// scene with its values now). Returns their height.</summary>
    float RuntimeRows(Rect area, float y)
    {
        var rows = RuntimeObjects();
        if (rows.Count == 0) return 0;
        var c = ui.Canvas;
        const float rowH = PanelRowH;
        c.Text(area.X + 10, y + 8, "SPAWNED WHILE RUNNING", Theme.Dim, TextSize.Small);
        float y0 = y;
        y += 26;
        for (int i = 0; i < rows.Count && i < runtimeTexts.Count; i++, y += rowH)
        {
            if (y + rowH < area.Y || y > area.Bottom) continue;
            var (rowId, keepId, keepCommand, label) = runtimeTexts[i];
            var row = new Rect(area.X, y, area.W - 4, rowH);
            ui.Place(rowId, row);
            bool hover = row.Contains(ui.Input.Pointer);
            if (hover) { ui.Over(row); c.RoundFill(row, 8, new Color(1, 1, 1, 0.06f)); }
            Icons.Draw(c, Icon.Object, new Vector2(row.X + 30, row.Center.Y), 13, RuntimeInk with { a = 0.7f });
            float keepW = FocusChrome.WordWidth(c, Icon.None, "Keep") + 16;
            var keep = new Rect(row.Right - 4 - keepW, row.Y + 3, keepW, rowH - 6);
            float tagW = c.Measure("runtime", TextSize.Small) + 12;
            var tag = new Rect(keep.X - 6 - tagW, row.Center.Y - 8, tagW, 16);
            var was = c.ClipWithin(new Rect(row.X + 44, row.Y, tag.X - 6 - row.X - 44, row.H));
            c.Text(row.X + 44, ui.TextY(row), label, RuntimeInk with { a = 0.85f });
            c.Clip(was);
            c.RoundFill(tag, 5, new Color(1, 1, 1, 0.10f));
            c.Text(tag.X + 6, ui.TextY(tag, TextSize.Small), "runtime", Theme.Dim, TextSize.Small);
            c.RoundFill(keep, 8, new Color(1, 1, 1, hover ? 0.16f : 0.09f));
            if (FocusChrome.WordButton(ui, keep, Icon.None, "Keep", keepId)) Commands.Send(keepCommand);
        }
        return y - y0;
    }
}
