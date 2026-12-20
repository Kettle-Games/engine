using System.Numerics;
using Kettle.Kernel;
using Kettle.UI;

namespace Kettle.Shells.Studio;

using Rect = Kettle.UI.Rect;

/// <summary>Start and Now (docs/EditorLook.md round 4). Saved data is each object's Start; the running game is its Now.
/// The inspector marks the values the game has taken over (a gear, what drives them, "now …"); a Start | Now switch,
/// shown when they differ, makes its fields edit the running game only (<c>now</c>, dashed, counted, Keep as start);
/// in the world a moved object's Start is a ghost with a dotted line to where it is now; objects the game spawned are
/// in the hierarchy, marked runtime, with Keep.</summary>
public sealed partial class StudioShell
{
    /// <summary>The inspector edits the running game only (the Start | Now switch on Now).</summary>
    public bool EditNow;

    /// <summary>A field where the running game differs from the Start.</summary>
    public sealed class NowField
    {
        public Value Live;
        /// <summary>"now 412.6, 18, -96.3"; what drives it ("Physics", "Player Controller"); changed with <c>now</c>.</summary>
        public string Text, Driver;
        public bool ForNow;
    }

    /// <summary>The selected object's fields that differ, by component and field (remade a few times a second while
    /// it runs, not per frame).</summary>
    public readonly Dictionary<(ObjectId comp, string field), NowField> NowFields = new();
    /// <summary>How many of its values were changed for now; its Keep as start text.</summary>
    public int ForNowCount;
    ObjectId nowOf;
    int nowSeen = -1, nowEditsSeen = -1, nowStamp;
    float nowLeft;
    long nowFrame = -1;
    string forNowText;
    object nowScene;

    /// <summary>The running scene, when there's one for the open scene.</summary>
    LiveScene LiveNow => k.Live?.Active;

    /// <summary>Remakes <see cref="NowFields"/> when the selection, the Start or the changes for now change, and
    /// four times a second while the game runs.</summary>
    void RefreshNow(ObjectId id, float dt)
    {
        var live = LiveNow;
        nowLeft -= dt;
        int seen = k.History.Timeline.Count, edits = k.Live?.NowEdits.Version ?? -1;
        long frame = k.Live?.Runtime.Frame ?? -1;   // the game moved on (running, or stepped while paused)
        bool moved = frame != nowFrame && nowLeft <= 0;
        if (id == nowOf && seen == nowSeen && edits == nowEditsSeen && ReferenceEquals(nowScene, live) && !moved) return;
        if (id != nowOf) EditNow = false;
        nowOf = id; nowSeen = seen; nowEditsSeen = edits; nowScene = live; nowLeft = 0.25f; nowFrame = frame;
        NowFields.Clear();
        ForNowCount = 0;
        nowStamp++;
        var e = live?.Find(id);
        var o = k.ActiveScene != null && k.Scene.Contains(id) ? k.Scene.Get(id) : null;
        if (e == null || o == null) { EditNow = false; return; }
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
                NowFields[(c.Id, name)] = new NowField { Live = now, Text = (forNow ? "for now " : "now ") + NowText(now), Driver = forNow ? null : Driver(e, c.Type, name), ForNow = forNow };
            }
        }
        forNowText = ForNowCount == 1 ? "1 change for now" : $"{ForNowCount} changes for now";
        if (NowFields.Count == 0) EditNow = false;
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

    static string NowText(Value v)
    {
        if (v.TryVector3(out var p)) return $"{Lines.N(p.X)}, {Lines.N(p.Y)}, {Lines.N(p.Z)}";
        if (v.Kind == ValueKind.Number) return Lines.N((float)v.AsNumber);
        return Lines.Short(v.Kind == ValueKind.String ? v.AsString : v.ToJson(), 24);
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

    /// <summary>A copy of the object with the running game's values, for the inspector on Now.</summary>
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

    /// <summary>The verb a field's edit is sent with: the Start (set), or the running game only (now).</summary>
    string SetVerb => EditNow ? "now" : "set";

    /// <summary>The Start | Now switch at the top of the inspector, shown when they differ, with the changes for now
    /// and Keep as start. Returns the y under it.</summary>
    float StartNowBar(float x, float w, float y, string me)
    {
        if (NowFields.Count == 0) return y;
        var c = ui.Canvas;
        var seg = new Rect(x, y, 132, 26);
        c.RoundFill(seg, 9, new Color(1, 1, 1, 0.08f));
        var start = new Rect(seg.X + 2, seg.Y + 2, 63, 22);
        var now = new Rect(start.Right + 2, seg.Y + 2, 63, 22);
        ui.Place("inspector start", start);
        ui.Place("inspector now", now);
        c.RoundFill(EditNow ? now : start, 7, Theme.Accent);
        c.TextIn(start, "Start", EditNow ? Theme.Text : Theme.OnAccent);
        c.TextIn(now, "Now", EditNow ? Theme.OnAccent : Theme.Text);
        if (ui.Clicked(start) && EditNow) { EditNow = false; model = null; }
        if (ui.Clicked(now) && !EditNow) { EditNow = true; model = null; }
        if (ForNowCount == 0)
        {
            if (!EditNow) c.Text(seg.Right + 10, ui.TextY(seg, TextSize.Small), "the game moved it", Theme.Dim, TextSize.Small);
            return y + 26 + 8;
        }
        // the changes for now, counted, with Keep as start
        y += 26 + 6;
        float kw = FocusChrome.WordWidth(c, Icon.None, "Keep as start") + 20;
        var keep = new Rect(x + w - kw, y, kw, 24);
        c.Text(x, ui.TextY(keep, TextSize.Small), forNowText, DriverInk, TextSize.Small);
        c.RoundFill(keep, 8, new Color(1, 1, 1, 0.10f));
        if (FocusChrome.WordButton(ui, keep, Icon.None, "Keep as start", "inspector keep")) { Commands.Send("keep " + me); EditNow = false; model = null; }
        return y + 24 + 8;
    }

    static readonly Color DriverInk = new(0.62f, 0.78f, 1f, 1);

    /// <summary>A field's Start and Now marks, in its label row: a gear and what drives it with "now …", or "for now"
    /// with a dashed outline round the value.</summary>
    void NowMark(Rect nameCell, Rect edit, ComponentData comp, FieldModel f)
    {
        if (NowFields.Count == 0 || !NowFields.TryGetValue((comp.Id, f.F.name), out var nf)) return;
        var c = ui.Canvas;
        if (nf.ForNow)
        {
            FocusChrome.Dashed(c, new Rect(edit.X - 2, edit.Y - 2, edit.W + 4, edit.H + 4), Theme.Accent);
            if (EditNow) return;
        }
        if (EditNow) return;   // on Now the values are the running ones already
        string text = nf.Text;
        float tw = c.Measure(text, TextSize.Small);
        float right = nameCell.Right;
        var was = c.ClipWithin(nameCell);
        float ty = nameCell.Y + MathF.Round((FieldLabelH - 2 - c.LineHeight(TextSize.Small)) / 2);
        c.Text(right - tw, ty, text, DriverInk, TextSize.Small);
        if (nf.Driver != null)
        {
            float dw = c.Measure(nf.Driver, TextSize.Small);
            float gx = right - tw - 8 - dw;
            c.Text(gx, ty, nf.Driver, Theme.Dim, TextSize.Small);
            Gear(c, new Vector2(gx - 8, nameCell.Center.Y - 1), Theme.Dim);
        }
        c.Clip(was);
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

    // ---- on Now, the handles are on the running object, and a drag moves it for now ----

    /// <summary>The running object the handles hold: on Now, the selection's live copy; otherwise null (the Start).</summary>
    Entity HandleLive(ObjectId id) => EditNow && id == nowOf && LiveNow?.Find(id) is { transform: not null } e ? e : null;
    /// <summary>Where the handles sit: the running object on Now, else the saved one.</summary>
    /// <summary>Where the selected object's handles are on screen (their centre: the move tool's ground square), or null.</summary>
    public Vector2? HandleOnScreen() => Selected() is { IsNone: false } id ? ScreenOf(HandleWorld(id).Translation) : null;

    Matrix4x4 HandleWorld(ObjectId id) => ItemOf(id) ? ItemWorld() : HandleLive(id) is { } e ? e.transform.localToWorldMatrix : Placement.World(k.Scene, id);
    Matrix4x4 HandleParentWorld(ObjectId id) => ItemOf(id) ? Placement.World(k.Scene, id) : HandleLive(id) is { } e
        ? e.parent?.transform?.localToWorldMatrix ?? Matrix4x4.Identity
        : Placement.ParentWorld(k.Scene, id);

    /// <summary>In the world: a moved object's Start as a ghost (filled in the highlight) and a dotted line to where it
    /// is now, its running copy outlined lightly.</summary>
    void StartGhost(UiCanvas c, ObjectId id, Rect startBox)
    {
        var e = LiveNow?.Find(id);
        if (e?.transform == null) return;
        var nowWorld = e.transform.localToWorldMatrix;
        var startAt = Placement.World(k.Scene, id).Translation;
        if (Vector3.DistanceSquared(nowWorld.Translation, startAt) < 1e-4f) return;
        if (ScreenBoxOf(nowWorld) is not { } nowBox) return;
        c.Fill(startBox, Theme.Accent with { a = 0.18f });
        c.Text(startBox.X, startBox.Y - 17, "start", Theme.Accent, TextSize.Small);
        FocusChrome.Dashed(c, nowBox, Theme.Text with { a = 0.7f });
        c.Text(nowBox.X, nowBox.Y - 17, "now", Theme.Text with { a = 0.8f }, TextSize.Small);
        // dots from the start to now
        var a = startBox.Center; var b = nowBox.Center;
        float len = Vector2.Distance(a, b);
        int n = Math.Min(80, (int)(len / 8));
        for (int i = 1; i < n; i++)
        {
            var p = Vector2.Lerp(a, b, i / (float)n);
            c.RoundFill(new Rect(p.X - 1.5f, p.Y - 1.5f, 3, 3), 1.5f, Theme.Accent);
        }
    }

    /// <summary>After an edit on Now: a toast saying it's for now (Keep as start is in the inspector).</summary>
    void NowSaid(FieldModel f)
    {
        if (!EditNow) return;
        string name = k.Scene.Contains(nowOf) ? k.Scene.Get(nowOf).Name : "it";
        Toasts.Say($"Changed {name}'s {f.Label} for now · Keep as start in the inspector · gone at Restart");
    }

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
            Icons.Draw(c, Icon.Cube, new Vector2(row.X + 30, row.Center.Y), 13, RuntimeInk with { a = 0.7f });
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
