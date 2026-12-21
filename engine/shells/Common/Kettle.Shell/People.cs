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
    /// <summary>An agent's working area: the objects it works on, or a box in the world (<see cref="HasBox"/>).</summary>
    public readonly List<ObjectId> Area = new();
    public bool HasBox;
    public Vector3 BoxMin, BoxMax;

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

    // the others' colours, in the order they arrive, each at least 4.5:1 with white text; agents are violet
    static readonly Color[] Palette =
    {
        Hex(0xD03A70), Hex(0x0B7F6F), Hex(0xB4541F), Hex(0x4A6378), Hex(0xA3339B), Hex(0x6B7A1F),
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
        You.Colour = Theme.Accent;   // you: the highlight, whatever the theme makes it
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
        if (s.InviteLinks.Count > 0) Link = s.InviteLinks[^1];
    }

    /// <summary>Who made a history entry, as the session says ("Mira"; you are "You"), or null outside one.</summary>
    public Person MadeBy(Entry e)
    {
        var s = k.Session;
        if (s == null || s.MadeBy(e) is not { } name) return null;
        return name == s.Name ? You : Find(name);
    }

    /// <summary>A presence as <see cref="SessionClient.Present"/> sends it: selection, camera (the view), follow,
    /// pointer, editing, area, scene, mode, doing, progress. Older editors put the pointer and the rest inside
    /// "camera"; those are read too.</summary>
    void Read(Person p, Value m)
    {
        p.Selection.Clear(); p.Area.Clear();
        if (m.Get("selection") is { IsNull: false } sel)
            foreach (var v in sel.Items) if (v.Kind == ValueKind.String && ObjectId.TryParse(v.AsString, out var id)) p.Selection.Add(id);
        var cam = m.Get("camera") is { Kind: ValueKind.Object } co ? co : null;
        Value Of(string name) => m.Get(name) is { IsNull: false } top ? top : cam?.Get(name);
        p.HasView = false; p.EditingObject = default; p.EditingComponent = default; p.EditingField = null; p.HasBox = false;
        if (cam != null && V(cam.Get("pivot")) is { } pivot)
        {
            p.HasView = true; p.Pivot = pivot;
            p.Yaw = N(cam.Get("yaw")); p.Pitch = N(cam.Get("pitch")); p.Distance = N(cam.Get("distance"));
        }
        p.Pointer = V(Of("pointer"));
        p.Doing = S(Of("doing"));
        p.Scene = S(Of("scene"));
        p.Playing = S(m.Get("mode")) is { } mode ? mode == "play" : Of("playing") is { Kind: ValueKind.Bool } pl && pl.AsBool;
        p.Progress = Of("progress") is { Kind: ValueKind.Number } pr ? (float)pr.AsNumber : -1;
        if (Of("editing") is { Kind: ValueKind.Object } ed && ObjectId.TryParse(S(ed.Get("object")), out var eo))
        {
            // the component by its ID, or (an agent's) by its type on that object
            string comp = S(ed.Get("component"));
            ObjectId ec = default;
            if (comp != null && !ObjectId.TryParse(comp, out ec) && k.ActiveScene != null && k.Scene.Get(eo)?.GetComponent(comp) is { } byType) ec = byType.Id;
            if (!ec.IsNone) { p.EditingObject = eo; p.EditingComponent = ec; p.EditingField = S(ed.Get("field")); }
        }
        switch (m.Get("area"))
        {
            case { Kind: ValueKind.Array } ids:
                foreach (var v in ids.Items) if (v.Kind == ValueKind.String && ObjectId.TryParse(v.AsString, out var aid)) p.Area.Add(aid);
                break;
            case { Kind: ValueKind.Object } box when V(box.Get("min")) is { } lo && V(box.Get("max")) is { } hi:
                p.HasBox = true; p.BoxMin = Vector3.Min(lo, hi); p.BoxMax = Vector3.Max(lo, hi);
                break;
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

    /// <summary>Shares your presence through <see cref="SessionClient.Present"/>: selection (the session reads it), your
    /// view, whom you follow, your pointer, the value you're editing, your scene, Play or Edit and what you're doing.</summary>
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
        var cam = Value.Object(("pivot", Value.Of(camera.Pivot)), ("yaw", Value.Of(camera.Yaw)), ("pitch", Value.Of(camera.Pitch)), ("distance", Value.Of(camera.Distance)));
        s.Present(cam, Following?.Name, pointer is { } p ? Value.Of(p) : null,
                  editField == null ? null : SessionClient.Editing(editObj, editComp.ToString(), editField),
                  scene: k.ActiveScene, mode: playing ? "play" : "edit", doing: doing);
    }

    static Vector3 Q(Vector3 v) => new(MathF.Round(v.X * 20) / 20, MathF.Round(v.Y * 20) / 20, MathF.Round(v.Z * 20) / 20);
}

public sealed partial class FocusChrome
{
    // ---- presence: the people pill, the people menu, cursors, tags and the follow bar ----

    /// <summary>A person's round badge: their initials in white on their colour, a ring round it (white while you
    /// follow them).</summary>
    public static void Avatar(UiCanvas c, Vector2 centre, Person p, float r = 12, bool ring = false)
    {
        float edge = ring ? 2.5f : 1.5f;
        c.RoundFill(new Rect(centre.X - r - edge, centre.Y - r - edge, 2 * (r + edge), 2 * (r + edge)), r + edge, ring ? new Color(1, 1, 1, 1) : new Color(0.13f, 0.17f, 0.15f, 1));
        c.RoundFill(new Rect(centre.X - r, centre.Y - r, 2 * r, 2 * r), r, p.Colour);
        var shadow = c.TextShadow;
        c.TextShadow = default;
        var size = r < 14 ? TextSize.Small : TextSize.Normal;
        c.Text(centre.X - c.Measure(p.Initials, size) / 2, centre.Y - c.LineHeight(size) / 2, p.Initials, new Color(1, 1, 1, 1), size);
        c.TextShadow = shadow;
    }

    public enum PersonAction { None, Follow, GoTo, Watch, CopyLink, InviteByName, FollowSomeone }

    /// <summary>People and sharing (EditorSpec 4.4), under the corner's avatars: a row per person (avatar, name over where
    /// they are and what they're doing, "Editing" or "Playing" at the right; clicking someone else follows them, goes to
    /// their scene, or watches an agent), a rule, then Copy invite link, Invite by name (a name field once clicked;
    /// Enter sends it as <paramref name="name"/>) and Follow….</summary>
    public PersonAction PeopleMenu(Widgets ui, Rect pill, People people, out Person who, out string name)
    {
        who = null; name = null;
        var c = ui.Canvas;
        const float w = 300, rowH = 44, pad = 10;
        int n = people.All.Count;
        var panel = new Rect(pill.Right - w, pill.Bottom + 10, w, pad + n * rowH + 9 + 26 + pad);
        ui.Panel(panel, 14);
        ui.Place("people menu", panel);
        var act = PersonAction.None;
        float y = panel.Y + pad;
        for (int i = 0; i < n; i++)
        {
            var p = people.All[i];
            var row = new Rect(panel.X + 4, y, w - 8, rowH - 2);
            if (!p.You)
            {
                ui.Place(PersonId(p), row);
                bool hover = row.Contains(ui.Input.Pointer);
                if (hover) { ui.Over(row); c.RoundFill(row, 9, HoverFill); }
                if (ReferenceEquals(people.Following, p)) c.RoundFill(row, 9, new Color(1, 1, 1, 0.2f));
            }
            Avatar(c, new Vector2(row.X + 10 + 14, row.Center.Y), p, 14);
            float tx = row.X + 10 + 28 + 10;
            string mode = p.Playing ? "Playing" : "Editing";
            float modeW = MathF.Ceiling(c.Measure(mode, TextSize.Small));
            var was = c.ClipWithin(new Rect(tx, row.Y, row.Right - 10 - modeW - 8 - tx, row.H));
            c.Text(tx, row.Y + 5, p.You ? YouLabel(p.Name) : p.Name, Theme.Text, TextSize.Bold);
            c.Text(tx, row.Y + 23, people.LineOf(p), Theme.Dim, TextSize.Small);
            c.Clip(was);
            c.Text(row.Right - 10 - modeW, row.Y + 7, mode, Theme.Dim, TextSize.Small);
            if (!p.You && ui.Clicked(row))
            {
                bool elsewhere = p.Scene != null && p.Scene != k.ActiveScene;
                who = p;
                act = p.Agent ? PersonAction.Watch : elsewhere ? PersonAction.GoTo : PersonAction.Follow;
            }
            y += rowH;
        }
        c.Fill(new Rect(panel.X + 14, y + 3, w - 28, 1), Separator);
        y += 9;
        // Copy invite link (strong), Invite by name, Follow…
        // each as wide as its words (9 either side), from the left, 6 apart; Invite by name grows into its field
        float bx = panel.X + pad;
        // padding 0 9, squeezed so the three fit the popover's width
        float words = MathF.Ceiling(c.Measure("Copy invite link", TextSize.Bold)) + MathF.Ceiling(c.Measure("Invite by name", TextSize.Small)) + MathF.Ceiling(c.Measure("Follow…", TextSize.Small));
        float side = Math.Clamp((w - 2 * pad - 12 - words) / 3, 8, 18);
        float Fit(string label) => MathF.Ceiling(c.Measure(label, label == "Copy invite link" ? TextSize.Bold : TextSize.Small)) + side;
        var copy = new Rect(bx, y, Fit("Copy invite link"), 26);
        if (SmallButton(ui, copy, "Copy invite link", "copy link", strong: true)) act = PersonAction.CopyLink;
        bx = copy.Right + 6;
        float followW = Fit("Follow…");
        bool typing = ui.Focused == "invite name";
        var invite = new Rect(bx, y, typing ? panel.Right - pad - followW - 6 - bx : Fit("Invite by name"), 26);
        var follow = new Rect(invite.Right + 6, y, followW, 26);
        if (typing)
        {
            if (ui.TextField(invite, "invite name", "", out var typed, "Their name") && typed != null && typed.Trim().Length > 0) { name = typed.Trim(); act = PersonAction.InviteByName; }
        }
        else if (SmallButton(ui, invite, "Invite by name", "invite by name")) ui.Focus("invite name");
        if (SmallButton(ui, follow, "Follow…", "follow someone")) act = PersonAction.FollowSomeone;
        return act;
    }

    /// <summary>A popover's small button (26 high, radius 8, small words): plain on the control fill, or strong
    /// (near-white, dark words).</summary>
    static bool SmallButton(Widgets ui, Rect r, string label, string id, bool strong = false)
    {
        var c = ui.Canvas;
        ui.Place(id, r);
        bool hover = r.Contains(ui.Input.Pointer);
        if (hover) ui.Over(r);
        c.RoundFill(r, 8, strong ? (hover ? new Color(1, 1, 1, 1) : On) : hover ? Theme.ButtonHover : Theme.Button);
        var shadow = c.TextShadow;
        if (strong) c.TextShadow = default;
        var size = strong ? TextSize.Bold : TextSize.Small;   // strong: dark 700 words
        float tw = c.Measure(label, size), tx = MathF.Round(r.X + (r.W - tw) / 2), ty = ui.TextY(r, size);
        c.Text(tx, ty, label, strong ? OnInk : Theme.Text, size);
        c.TextShadow = shadow;
        return ui.Clicked(r);
    }

    string youFor, youLabel;
    /// <summary>"Andrew (you)" (made once a name); "You" alone when you have no name.</summary>
    string YouLabel(string name)
    {
        if (name != youFor) { youFor = name; youLabel = name == "You" ? name : name + " (you)"; }
        return youLabel;
    }

    static readonly Dictionary<string, string> personIds = new();
    static string PersonId(Person p)
    {
        if (!personIds.TryGetValue(p.Name, out var id)) personIds[p.Name] = id = "person " + p.Name;
        return id;
    }

    /// <summary>A name tag: white words on the person's colour ("Horse · Mira").</summary>
    public static Rect Tag(UiCanvas c, float x, float y, string text, Color colour, Icon icon = Icon.None)
    {
        float w = TagWidth(c, text, icon);
        var r = new Rect(x, y, w, 19);   // EditorSpec 4.8: radius 6, padding 2 7, 600 white
        c.RoundFill(r, 6, colour);
        var shadow = c.TextShadow;
        c.TextShadow = default;
        var ink = new Color(1, 1, 1, 1);
        float tw = c.Text(r.X + 7, MathF.Round(r.Y + (r.H - c.LineHeight(TextSize.Bold)) / 2), text, ink, TextSize.Bold);
        if (icon != Icon.None) Icons.Draw(c, icon, new Vector2(r.X + 7 + tw + 9, r.Center.Y), 11, ink);
        c.TextShadow = shadow;
        return r;
    }

    public static float TagWidth(UiCanvas c, string text, Icon icon = Icon.None) => MathF.Ceiling(c.Measure(text, TextSize.Bold)) + 14 + (icon != Icon.None ? 16 : 0);

    /// <summary>Someone's pointer: an arrow in their colour with their name tag.</summary>
    public static void Cursor(UiCanvas c, Vector2 at, Person p)
    {
        // cursor-remote.svg (20 × 22, its tip at 2, 2) at 20 points: filled in their colour with a white edge; the
        // picture keeps its shape in the 20-point square, so the tip sits 2.7, 1.8 in from its corner
        const float size = 20, k = size / 22;
        Icons.Draw(c, Icon.CursorRemote, at + new Vector2(size / 2 - (2 * k + (size - 20 * k) / 2), size / 2 - 2 * k), size, p.Colour);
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

    /// <summary>"Following Mira's view · Stop Esc" at the top centre, and the screen's edge in their colour. Returns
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
