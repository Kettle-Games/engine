using System.Globalization;
using System.Numerics;
using Kettle.Kernel;
using Kettle.UI;
using K = Kettle.Kernel.Kernel;

namespace Kettle.Shells;

using Rect = Kettle.UI.Rect;

/// <summary>Someone in the session, as the shell shows them: their colour and initials, where they are, what they
/// have selected, where their pointer and camera are, the value they're editing and (an agent) its area.</summary>
public sealed class Person
{
    public string Name = "", Initials = "";
    public Color Colour;
    public bool You, Agent, Online = true, Playing;
    /// <summary>The scene they have open (its path), and what they're doing in words ("moving", "scattering flowers").</summary>
    public string Scene, Doing;
    public readonly List<ObjectId> Selection = new();
    /// <summary>Where their pointer meets the world, if it does.</summary>
    public Vector3? Pointer;
    /// <summary>Their camera, for following: what it turns round, its turn and tilt in degrees and its distance.</summary>
    public bool HasView;
    public Vector3 Pivot;
    public float Yaw, Pitch, Distance;
    /// <summary>The value they're editing, if any.</summary>
    public ObjectId EditingObject, EditingComponent;
    public string EditingField;
    /// <summary>An agent's progress through its task (0–1), or below 0 when it hasn't said.</summary>
    public float Progress = -1;

    // made when something they show changes, so drawing doesn't make strings
    internal string cursorTag, cursorFor, selTag, line, lineFor, editTag;
    internal ObjectId selTagFor;
    internal Value seen;

    /// <summary>"Mira · moving", or the name alone.</summary>
    public string CursorTag
    {
        get
        {
            if (cursorTag == null || !ReferenceEquals(cursorFor, Doing)) { cursorFor = Doing; cursorTag = Doing == null ? Name : Name + " · " + Doing; }
            return cursorTag;
        }
    }

    /// <summary>"Horse · Mira" (or "Bard · you") for the object they have selected.</summary>
    public string SelectionTag(ObjectId id, string objectName)
    {
        if (selTag == null || selTagFor != id) { selTagFor = id; selTag = objectName + " · " + (You ? "you" : Name); }
        return selTag;
    }

    /// <summary>"Tomás" (with a pencil): beside the value they're editing.</summary>
    public string EditTag => editTag ??= Name;
}

/// <summary>The people in this editing session, you first. Filled from the kernel's session (<see cref="SessionClient"/>)
/// when there is one; checks fill it by hand. Shares your own presence back, at most ten times a second and only when
/// it changes.</summary>
public sealed class People
{
    readonly K k;
    public readonly List<Person> All = new();
    public Person You { get; }
    /// <summary>Whom your camera follows (null: no one).</summary>
    public Person Following;
    /// <summary>How the session is reached ("hosted by you · LAN"), and the link Invite copies.</summary>
    public string Hosting = "hosted by you · LAN", Link;

    public People(K kernel)
    {
        k = kernel;
        You = new Person { Name = "You", Initials = "ME", Colour = Versions.You, You = true };
        All.Add(You);
    }

    /// <summary>Anyone else here (the pill, cursors and marks show only then).</summary>
    public bool Shared => All.Count > 1;

    // the others' colours, in the order they arrive; agents are blue
    static readonly Color[] Palette =
    {
        Hex(0xE86FA8), Hex(0x45C8BE), Hex(0xE3C14B), Hex(0xA98BF0), Hex(0x6BD39A), Hex(0xF08A6C),
    };
    static Color Hex(int rgb) => new(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, 1);

    /// <summary>Adds someone (or finds them by name).</summary>
    public Person Add(string name, bool agent = false)
    {
        if (Find(name) is { } p) return p;
        int others = 0;
        foreach (var q in All) if (!q.You && !q.Agent) others++;
        p = new Person
        {
            Name = name, Agent = agent,
            Initials = agent ? "AI" : name.Length >= 2 ? name[..2].ToUpper(CultureInfo.InvariantCulture) : name.ToUpper(CultureInfo.InvariantCulture),
            Colour = agent ? Versions.AgentBlue : Palette[others % Palette.Length],
        };
        All.Add(p);
        return p;
    }

    public Person Find(string name)
    {
        for (int i = 0; i < All.Count; i++) if (All[i].Name == name) return All[i];
        return null;
    }

    /// <summary>Someone else who has <paramref name="id"/> selected, if anyone does.</summary>
    public Person SelectedBy(ObjectId id)
    {
        for (int i = 1; i < All.Count; i++)
        {
            var p = All[i];
            if (!p.Online || !ReferenceEquals(p.Scene, null) && p.Scene != k.ActiveScene) continue;
            if (p.Selection.Contains(id)) return p;
        }
        return null;
    }

    /// <summary>Someone else editing this value, if anyone is.</summary>
    public Person EditingAt(ObjectId obj, ObjectId comp, string field)
    {
        for (int i = 1; i < All.Count; i++)
        {
            var p = All[i];
            if (p.Online && p.EditingObject == obj && p.EditingComponent == comp && p.EditingField == field) return p;
        }
        return null;
    }

    /// <summary>Someone else editing anything in this component.</summary>
    public Person EditingIn(ObjectId obj, ObjectId comp)
    {
        for (int i = 1; i < All.Count; i++)
        {
            var p = All[i];
            if (p.Online && p.EditingObject == obj && p.EditingComponent == comp) return p;
        }
        return null;
    }

    /// <summary>"Overworld · Bard selected", "Overworld · riding the horse": a person's line in the people menu.</summary>
    public string LineOf(Person p)
    {
        string scene = FocusChrome.SceneTitle(p.You ? k.ActiveScene : p.Scene ?? k.ActiveScene);
        string what = p.Doing;
        IReadOnlyList<ObjectId> sel = p.You ? k.Selection.Selected : p.Selection;
        if (what == null && sel.Count > 0)
        {
            var o = (p.Scene == null || p.Scene == k.ActiveScene) && k.ActiveScene != null && k.Scene.Contains(sel[0]) ? k.Scene.Get(sel[0]) : null;
            what = o != null ? o.Name + " selected" : sel.Count + " selected";
        }
        string key = scene + "|" + what;
        if (p.line == null || p.lineFor != key) { p.lineFor = key; p.line = what == null ? scene : scene + " · " + what; }
        return p.line;
    }

    // ---- the session: everyone's presence in, yours out ----

    /// <summary>Reads the session's people and presence (each frame while there is one).</summary>
    public void Sync()
    {
        var s = k.Session;
        if (s == null) return;
        foreach (var (name, (role, online, _)) in s.People)
        {
            if (name == s.Name) continue;
            var p = Find(name) ?? Add(name, role == Role.Agent);
            p.Online = online;
        }
        foreach (var (name, m) in s.Presence)
        {
            if (name == s.Name || Find(name) is not { } p || ReferenceEquals(p.seen, m)) continue;
            p.seen = m;
            Read(p, m);
        }
        if (Following != null && !Following.Online) Following = null;
    }

    static void Read(Person p, Value m)
    {
        p.Selection.Clear();
        if (m.Get("selection") is { IsNull: false } sel)
            foreach (var v in sel.Items) if (v.Kind == ValueKind.String && ObjectId.TryParse(v.AsString, out var id)) p.Selection.Add(id);
        var cam = m.Get("camera");
        p.HasView = false; p.Pointer = null; p.Doing = null; p.EditingObject = default; p.EditingComponent = default; p.EditingField = null;
        if (cam == null || cam.Kind != ValueKind.Object) return;
        if (V(cam.Get("pivot")) is { } pivot)
        {
            p.HasView = true; p.Pivot = pivot;
            p.Yaw = N(cam.Get("yaw")); p.Pitch = N(cam.Get("pitch")); p.Distance = N(cam.Get("distance"));
        }
        p.Pointer = V(cam.Get("pointer"));
        p.Doing = S(cam.Get("doing"));
        p.Scene = S(cam.Get("scene"));
        p.Playing = cam.Get("playing") is { Kind: ValueKind.Bool } pl && pl.AsBool;
        p.Progress = cam.Get("progress") is { Kind: ValueKind.Number } pr ? (float)pr.AsNumber : -1;
        if (cam.Get("editing") is { Kind: ValueKind.Object } ed && ObjectId.TryParse(S(ed.Get("object")), out var eo) && ObjectId.TryParse(S(ed.Get("component")), out var ec))
        {
            p.EditingObject = eo; p.EditingComponent = ec; p.EditingField = S(ed.Get("field"));
        }
    }

    static string S(Value v) => v is { Kind: ValueKind.String } ? v.AsString : null;
    static float N(Value v) => v is { Kind: ValueKind.Number } ? (float)v.AsNumber : 0;
    static Vector3? V(Value v)
    {
        if (v is not { Kind: ValueKind.Array }) return null;
        float x = 0, y = 0, z = 0;
        int i = 0;
        foreach (var e in v.Items) { float n = N(e); if (i == 0) x = n; else if (i == 1) y = n; else if (i == 2) z = n; i++; }
        return i >= 3 ? new Vector3(x, y, z) : null;
    }

    long sharedAt;
    int sharedHash;
    /// <summary>The least time between two shares of your presence (checks make it 0).</summary>
    public int ShareEveryMs = 100;

    /// <summary>Shares your presence: selection (the session reads it), camera, pointer, what you're doing and the
    /// value you're editing. Rides in the presence message's "camera" member, which the server passes on as it is.</summary>
    public void Share(SceneCamera camera, Vector3? pointer, string doing, ObjectId editObj, ObjectId editComp, string editField, bool playing)
    {
        var s = k.Session;
        if (s == null) return;
        var you = You;
        you.Doing = doing; you.Pointer = pointer; you.Playing = playing; you.Scene = k.ActiveScene;
        you.EditingObject = editObj; you.EditingComponent = editComp; you.EditingField = editField;
        you.HasView = true; you.Pivot = camera.Pivot; you.Yaw = camera.Yaw; you.Pitch = camera.Pitch; you.Distance = camera.Distance;
        var h = new HashCode();
        h.Add(Q(camera.Pivot)); h.Add(MathF.Round(camera.Yaw)); h.Add(MathF.Round(camera.Pitch)); h.Add(MathF.Round(camera.Distance * 10));
        h.Add(pointer is { } pt ? Q(pt) : default); h.Add(doing); h.Add(editObj); h.Add(editComp); h.Add(editField); h.Add(playing);
        h.Add(k.ActiveScene); h.Add(Following?.Name);
        var sel = k.Selection.Selected;
        for (int i = 0; i < sel.Count; i++) h.Add(sel[i]);
        int hash = h.ToHashCode();
        long now = Environment.TickCount64;
        if (hash == sharedHash || now - sharedAt < ShareEveryMs) return;
        sharedHash = hash; sharedAt = now;
        var cam = Value.Object(
            ("pivot", Value.Of(camera.Pivot)), ("yaw", Value.Of(camera.Yaw)), ("pitch", Value.Of(camera.Pitch)), ("distance", Value.Of(camera.Distance)),
            ("pointer", pointer is { } p ? Value.Of(p) : Value.Null), ("doing", Value.Of(doing)), ("scene", Value.Of(k.ActiveScene)), ("playing", Value.Of(playing)),
            ("editing", editField == null ? Value.Null : Value.Object(("object", Value.Of(editObj.ToString())), ("component", Value.Of(editComp.ToString())), ("field", Value.Of(editField)))));
        s.Present(cam, Following?.Name);
    }

    static Vector3 Q(Vector3 v) => new(MathF.Round(v.X * 20) / 20, MathF.Round(v.Y * 20) / 20, MathF.Round(v.Z * 20) / 20);
}

public sealed partial class FocusChrome
{
    // ---- presence: the people pill, the people menu, cursors, tags and the follow bar ----

    public enum PeopleAction { None, Menu, Invite }

    string countFor;
    int countOf = -1;

    /// <summary>The people pill at the top right: up to four avatars and how many are here (the menu), then Invite.</summary>
    public PeopleAction PeoplePill(Widgets ui, float screenW, float m, People people, bool menuOpen, out Rect pill)
    {
        var c = ui.Canvas;
        int n = people.All.Count;
        if (n != countOf) { countOf = n; countFor = n.ToString(CultureInfo.InvariantCulture); }
        int shown = Math.Min(4, n);
        float faces = 26 + (shown - 1) * 29;
        float groupW = 8 + faces + 10 + MathF.Ceiling(c.Measure(countFor)) + 6 + 12 + 10;
        float inviteW = WordWidth(c, Icon.Link, "Invite") + 26;
        float w = BarPad + groupW + 9 + 1 + 9 + inviteW + BarPad;
        pill = new Rect(screenW - m - w, m, w, Bar);
        ui.Panel(pill, BarRadius);
        var act = PeopleAction.None;
        var group = new Rect(pill.X + BarPad, pill.Y + BarPad, groupW, Btn);
        ui.Place("people", group);
        bool hover = group.Contains(ui.Input.Pointer);
        if (hover) ui.Over(group);
        if (hover || menuOpen) c.RoundFill(group, 16, HoverFill);
        float x = group.X + 8 + 13;
        for (int i = 0; i < shown; i++)
        {
            var p = people.All[i];
            Avatar(c, new Vector2(x, group.Center.Y), p, ring: ReferenceEquals(p, people.Following));
            x += 29;
        }
        x += -13 + 10;
        x += c.Text(x, ui.TextY(group), countFor, Theme.Text) + 6;
        Icons.Draw(c, menuOpen ? Icon.ChevronUp : Icon.ChevronDown, new Vector2(x + 6, group.Center.Y), 13, Theme.Text);
        if (ui.Clicked(group)) act = PeopleAction.Menu;
        x = group.Right + 9;
        Rule(c, x, pill);
        x += 10;
        if (WordButton(ui, new Rect(x, pill.Y + BarPad, inviteW, Btn), Icon.Link, "Invite", "invite")) act = PeopleAction.Invite;
        return act;
    }

    /// <summary>A person's round badge: their initials on their colour, a white ring round it (a thicker one while
    /// you follow them).</summary>
    public static void Avatar(UiCanvas c, Vector2 centre, Person p, float r = 12, bool ring = false)
    {
        float edge = ring ? 2.5f : 1.5f;
        c.RoundFill(new Rect(centre.X - r - edge, centre.Y - r - edge, 2 * (r + edge), 2 * (r + edge)), r + edge, new Color(1, 1, 1, ring ? 1 : 0.85f));
        c.RoundFill(new Rect(centre.X - r, centre.Y - r, 2 * r, 2 * r), r, p.Colour);
        var shadow = c.TextShadow;
        c.TextShadow = default;
        var size = TextSize.Normal;
        c.Text(centre.X - c.Measure(p.Initials, size) / 2, centre.Y - c.LineHeight(size) / 2, p.Initials, new Color(0.08f, 0.1f, 0.09f, 0.9f), size);
        c.TextShadow = shadow;
    }

    public enum PersonAction { None, Follow, GoTo, Watch, CopyLink }

    /// <summary>The people menu under the pill: each person with their mode and where they are, and Follow (same
    /// scene), Go to (another scene) or Watch (an agent); then the invite link.</summary>
    public PersonAction PeopleMenu(Widgets ui, Rect pill, People people, out Person who)
    {
        who = null;
        var c = ui.Canvas;
        const float w = 400, rowH = 53;
        int n = people.All.Count;
        var panel = new Rect(pill.Right - w, pill.Bottom + 10, w, 50 + n * rowH + 14 + 50);
        ui.Panel(panel, 20);
        ui.Place("people menu", panel);
        c.Text(panel.X + 18, panel.Y + 14, "In this session", Theme.Text);
        c.Text(panel.Right - 18 - c.Measure(people.Hosting), panel.Y + 14, people.Hosting, Theme.Dim);
        var act = PersonAction.None;
        float y = panel.Y + 42;
        for (int i = 0; i < n; i++)
        {
            var p = people.All[i];
            var row = new Rect(panel.X + 10, y, w - 20, rowH - 4);
            Avatar(c, new Vector2(row.X + 24, row.Center.Y), p, 14);
            float tx = row.X + 52, ty = row.Y + 6;
            float nw = c.Text(tx, ty, p.Name, Theme.Text);
            // their mode
            var chip = new Rect(tx + nw + 6, ty - 1, WordWidth(c, Icon.Play, p.Playing ? "Play" : "Edit") + 8, 18);
            c.RoundFill(chip, 6, new Color(1, 1, 1, 0.14f));
            Icons.Draw(c, p.Playing ? Icon.Play : Icon.Pencil, new Vector2(chip.X + 10, chip.Center.Y), 10, Theme.Dim);
            c.Text(chip.X + 20, chip.Y + (chip.H - c.LineHeight()) / 2, p.Playing ? "Play" : "Edit", Theme.Dim);
            c.Text(tx, ty + 18, people.LineOf(p), Theme.Dim);
            if (!p.You)
            {
                bool elsewhere = p.Scene != null && p.Scene != k.ActiveScene;
                string label = p.Agent ? "Watch" : elsewhere ? "Go to" : ReferenceEquals(people.Following, p) ? "Stop" : "Follow";
                var b = new Rect(row.Right - 8 - MathF.Ceiling(c.Measure(label)) - 22, row.Center.Y - 15, MathF.Ceiling(c.Measure(label)) + 22, 30);
                ui.Place(PersonId(p), b);
                bool hover = b.Contains(ui.Input.Pointer);
                c.RoundFill(b, 10, new Color(1, 1, 1, hover ? 0.24f : 0.14f));
                c.Text(b.X + 11, ui.TextY(b), label, Theme.Text);
                if (ui.Clicked(b))
                {
                    who = p;
                    act = p.Agent ? PersonAction.Watch : elsewhere ? PersonAction.GoTo : PersonAction.Follow;
                }
            }
            y += rowH;
        }
        c.Fill(new Rect(panel.X + 18, y + 4, w - 36, 1), Separator);
        var copy = new Rect(panel.Right - 18 - 98, y + 16, 98, 32);
        c.Text(panel.X + 18, ui.TextY(copy), "Anyone with the link can join and edit", Theme.Dim);
        if (WordButton(ui, copy, Icon.Link, "Copy link", "copy link", lit: true)) act = PersonAction.CopyLink;
        return act;
    }

    static readonly Dictionary<string, string> personIds = new();
    static string PersonId(Person p)
    {
        if (!personIds.TryGetValue(p.Name, out var id)) personIds[p.Name] = id = "person " + p.Name;
        return id;
    }

    /// <summary>A name tag: dark words on the person's colour ("Horse · Mira").</summary>
    public static Rect Tag(UiCanvas c, float x, float y, string text, Color colour, Icon icon = Icon.None)
    {
        float w = TagWidth(c, text, icon);
        var r = new Rect(x, y, w, 20);
        c.RoundFill(r, 6, colour);
        var shadow = c.TextShadow;
        c.TextShadow = default;
        var ink = new Color(0.1f, 0.1f, 0.1f, 0.92f);
        float tw = c.Text(r.X + 7, r.Y + (r.H - c.LineHeight()) / 2, text, ink);
        if (icon != Icon.None) Icons.Draw(c, icon, new Vector2(r.X + 7 + tw + 9, r.Center.Y), 11, ink);
        c.TextShadow = shadow;
        return r;
    }

    public static float TagWidth(UiCanvas c, string text, Icon icon = Icon.None) => MathF.Ceiling(c.Measure(text)) + 14 + (icon != Icon.None ? 16 : 0);

    /// <summary>Someone's pointer: an arrow in their colour with their name tag.</summary>
    public static void Cursor(UiCanvas c, Vector2 at, Person p)
    {
        var tip = at;
        Vector2 a = tip + new Vector2(0, 15), b = tip + new Vector2(4, 11), d = tip + new Vector2(11, 11);
        // a white edge, then the colour
        c.FillQuad(tip + new Vector2(-1.5f, -2.5f), a + new Vector2(-1.5f, 2.5f), b, d + new Vector2(2.5f, 1), new Color(1, 1, 1, 0.9f));
        c.FillQuad(tip, a, b, d, p.Colour);
        Tag(c, at.X + 20, at.Y + 14, p.CursorTag, p.Colour);
    }

    /// <summary>A dashed outline (an agent's area).</summary>
    public static void Dashed(UiCanvas c, Rect r, Color colour, float dash = 7, float gap = 5, float thickness = 1.5f)
    {
        for (float x = r.X; x < r.Right; x += dash + gap)
        {
            float e = MathF.Min(x + dash, r.Right);
            c.Fill(new Rect(x, r.Y, e - x, thickness), colour);
            c.Fill(new Rect(x, r.Bottom - thickness, e - x, thickness), colour);
        }
        for (float y = r.Y; y < r.Bottom; y += dash + gap)
        {
            float e = MathF.Min(y + dash, r.Bottom);
            c.Fill(new Rect(r.X, y, thickness, e - y), colour);
            c.Fill(new Rect(r.Right - thickness, y, thickness, e - y), colour);
        }
    }

    string followFor, followText;

    /// <summary>"Following Mira's view · Stop Esc" under the mode pill, and the screen's edge in their colour. Returns
    /// true when Stop is clicked.</summary>
    public bool FollowBar(Widgets ui, float screenW, float screenH, float top, Person p)
    {
        var c = ui.Canvas;
        // the edge of the screen in their colour
        var edge = p.Colour;
        c.Fill(new Rect(0, 0, screenW, 3), edge);
        c.Fill(new Rect(0, screenH - 3, screenW, 3), edge);
        c.Fill(new Rect(0, 0, 3, screenH), edge);
        c.Fill(new Rect(screenW - 3, 0, 3, screenH), edge);
        if (!ReferenceEquals(followFor, p.Name)) { followFor = p.Name; followText = $"Following {p.Name}'s view"; }
        float tw = MathF.Ceiling(c.Measure(followText));
        const float stopW = 88;
        float w = 6 + 28 + 10 + tw + 12 + stopW + 6;
        var bar = new Rect(MathF.Round((screenW - w) / 2), top, w, 40);
        ui.Panel(bar, 18);
        Avatar(c, new Vector2(bar.X + 6 + 14, bar.Center.Y), p);
        c.Text(bar.X + 44, ui.TextY(bar), followText, Theme.Text);
        var stop = new Rect(bar.Right - 6 - stopW, bar.Y + 5, stopW, 30);
        ui.Place("stop following", stop);
        bool hover = stop.Contains(ui.Input.Pointer);
        c.RoundFill(stop, 10, new Color(1, 1, 1, hover ? 0.24f : 0.14f));
        c.Text(stop.X + 10, ui.TextY(stop), "Stop", Theme.Text);
        var key = new Rect(stop.Right - 8 - 32, stop.Y + 6, 32, 18);
        c.Outline(key, Theme.Dim, 1);
        c.Text(key.X + (key.W - c.Measure("Esc")) / 2, key.Y + (key.H - c.LineHeight()) / 2, "Esc", Theme.Dim);
        return ui.Clicked(stop);
    }
}
