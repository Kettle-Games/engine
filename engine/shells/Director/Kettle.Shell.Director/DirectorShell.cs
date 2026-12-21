using System.Numerics;
using Kettle.Kernel;
using Kettle.Render;
using Kettle.UI;
using K = Kettle.Kernel.Kernel;

namespace Kettle.Shells.Director;

// the shell's own rectangle, not the game's Kettle.Rect
using Rect = Kettle.UI.Rect;

/// <summary>The Director shell: a remote for a shoot, laid out for a phone held upright (about 390 × 844 points).
/// The world fills the screen; a finger dragged across it orbits, + and − come closer or go back, and three camera
/// spots are kept to jump between (Keep, then a spot, keeps the view there). Below: Play or Stop, a clip to start and
/// stop and a screenshot, and the latest changes with who made them. There is no Save: Kettle has no Save step.
/// <para>Every change goes to the kernel as a command line (play, stop, select). Capture isn't a kernel command: its
/// lines (<c>capture start FILE</c>, <c>capture stop</c>, <c>shot FILE</c>) go to the host when it offers them
/// (<see cref="CommandSender.Host"/>: the editor does), and otherwise to the kernel, which refuses them, and the shell says so.
/// What it keeps of its own is only how it looks: the camera, its spots, and whether a clip is running.</para>
/// It allocates nothing per frame: text is made when something changes (the feed, a clip), not while drawing.</summary>
public sealed class DirectorShell : IShell
{
    public string Name => "director";

    readonly K k;
    readonly Widgets ui = new();
    readonly Action<Entry> listen;
    public CommandSender Commands { get; }
    public SceneCamera Camera { get; } = new() { Yaw = 30, Pitch = 35, Distance = 18, Style = ShellInputStyle.Touch };
    /// <summary>A phone held upright, by touch.</summary>
    public ShellForm Form => ShellForm.Phone;
    public PanelMode Panels { get; set; }
    public Rect ViewRect => view;
    Rect view;

    // the camera's spots: how it looks from each, kept by the shell (view state, never a command)
    public struct Spot { public Vector3 Pivot; public float Yaw, Pitch, Distance, Zoom2D; public bool TopDown; }
    public const int SpotCount = 3;
    readonly Spot[] spots = new Spot[SpotCount];
    static readonly string[] SpotLabels = { "Spot 1", "Spot 2", "Spot 3", "Keep" };
    bool keeping;
    int lastSpot = -1;

    // capture: whether a clip runs, and the last answer about it
    bool recording;
    int clips, shots;
    string captureText = "Ready";
    static readonly string[] CaptureIdle = { "Record clip", "Screenshot" };
    static readonly string[] CaptureBusy = { "Stop clip", "Screenshot" };

    // the feed, made when it changes
    const int Kept = 6;
    readonly string[] recent = new string[Kept];   // newest first
    readonly Who[] recentWho = new Who[Kept];
    readonly Entry[] recentEntry = new Entry[Kept];
    readonly string[] recentText = new string[Kept];
    int recentCount;
    bool unnamed;   // a change came in: its line gets who made it on the next frame (a shared session names them then)

    // a finger that moved this far isn't a tap
    const float TapSlop = 6;
    Vector2 downAt;
    bool dragged;

    public DirectorShell(K kernel)
    {
        k = kernel;
        Commands = new CommandSender(kernel);
        listen = e => { if (Toasts.Describe(k, e) is { } text) Remember(e, text); };
        k.Feed.Changed += listen;
        // three spots to start from: as it opens, from above, and low and close
        spots[0] = Here();
        spots[1] = spots[0] with { TopDown = true, Zoom2D = 14 };
        spots[2] = spots[0] with { Pitch = 8, Distance = 7 };
    }

    /// <summary>The newest change as shown (null before any), with who made it.</summary>
    public string Newest { get { lock (recent) return recentCount > 0 ? recent[0] : null; } }
    /// <summary>True while a clip is being captured.</summary>
    public bool Recording => recording;
    /// <summary>The last word about capture (the host's or the kernel's answer).</summary>
    public string CaptureText => captureText;
    /// <summary>A kept camera spot.</summary>
    public Spot SpotAt(int i) => spots[i];

    /// <summary>Who made a change, in a word.</summary>
    public static string WhoWord(Who who) => who switch
    {
        Who.Mouse or Who.Bar or Who.Vr or Who.Shell => "You",
        Who.Agent => "Agent",
        Who.Peer => "Peer",
        Who.Script => "Script",
        Who.Disk => "Disk",
        Who.Check => "Check",
        _ => "Kettle",
    };

    void Remember(Entry e, string text)
    {
        lock (recent)
        {
            Array.Copy(recent, 0, recent, 1, Kept - 1);
            Array.Copy(recentWho, 0, recentWho, 1, Kept - 1);
            Array.Copy(recentEntry, 0, recentEntry, 1, Kept - 1);
            Array.Copy(recentText, 0, recentText, 1, Kept - 1);
            recent[0] = Lines.Short(WhoWord(e.Who) + " · " + text, 52);
            recentWho[0] = e.Who; recentEntry[0] = e; recentText[0] = text;
            recentCount = Math.Min(Kept, recentCount + 1);
            unnamed = true;
        }
    }

    /// <summary>Who made a change, by name when the shared session says (<see cref="SessionClient.MadeBy"/>: "Mira";
    /// your own are "You"), else in a word. Asked a frame after the change: the session names it once applied.</summary>
    string WhoOf(Entry e)
    {
        var s = k.Session;
        if (s?.MadeBy(e) is { } name) return name == s.Name ? "You" : name;
        return WhoWord(e.Who);
    }

    /// <summary>The newest lines get their people's names (on the frame after they came, only then).</summary>
    void NameLines()
    {
        lock (recent)
        {
            if (!unnamed) return;
            unnamed = false;
            for (int i = 0; i < recentCount; i++)
                if (recentEntry[i] is { } e && (e.Who == Who.Peer || e.Who == Who.Agent) && WhoOf(e) is { } who && who != WhoWord(e.Who))
                {
                    recent[i] = Lines.Short(who + " · " + recentText[i], 52);
                    recentEntry[i] = null;   // named: not asked again
                }
        }
    }

    Spot Here() => new() { Pivot = Camera.Pivot, Yaw = Camera.Yaw, Pitch = Camera.Pitch, Distance = Camera.Distance, Zoom2D = Camera.Zoom2D, TopDown = Camera.TopDown };

    /// <summary>Moves the camera to a kept spot (at once).</summary>
    public void GoTo(int i)
    {
        var s = spots[i];
        Camera.Pivot = s.Pivot; Camera.Yaw = s.Yaw; Camera.Pitch = s.Pitch; Camera.Distance = s.Distance;
        Camera.Zoom2D = s.Zoom2D; Camera.TopDown = s.TopDown;
        lastSpot = i;
    }

    /// <summary>Keeps the camera's view as spot <paramref name="i"/>.</summary>
    public void Keep(int i) { spots[i] = Here(); lastSpot = i; }

    public void Frame(in ShellInput input, UiCanvas c, SceneRenderer renderer)
    {
        c.Begin(renderer?.Width ?? c.PixelWidth, renderer?.Height ?? c.PixelHeight);
        ui.Begin(c, input);
        view = new Rect(0, 0, c.Width, c.Height);
        float m = Theme.Margin > 0 ? Theme.Margin : 8;
        float row = Theme.Row + 8;   // a finger's height

        // the panels first (laid out, not drawn), so the camera knows what's under the finger
        float w = Math.Min(c.Width - 2 * m, 420);
        float x = (c.Width - w) / 2;
        var top = new Rect(x, m, w, row + 2 * Theme.Pad);
        int feedRows;
        NameLines();
        lock (recent) feedRows = Math.Max(1, recentCount);
        float sheetH = 2 * Theme.Pad + 3 * row + 2 * Theme.Gap + Theme.Row * (1.1f + feedRows);
        var sheet = new Rect(x, c.Height - m - sheetH, w, sheetH);
        bool overPanel = top.Contains(input.Pointer) || sheet.Contains(input.Pointer);

        // the camera (a touch camera): one finger orbits, two pinch and pan; a mouse's right look and middle pan work too
        if (input.Pressed) { downAt = input.Pointer; dragged = false; }
        if (input.Held && (Vector2.Distance(input.Pointer, downAt) > TapSlop || input.Fingers >= 2)) dragged = true;
        if (!ui.Typing && input.Tapped(ViewKeys.F) && k.ActiveScene != null) Camera.FrameObjects(k.Scene, k.Selection.Selected);
        bool cameraBusy = Camera.Update(input, view, c.Width, c.Height, overPanel, ui.Typing);
        renderer?.SetView(Camera.View, Camera.Projection, Camera.Eye);
        GroundGrid.Draw(c, Camera, view, 1);

        // the top: Play or Stop (a command line), the view's switch, and closer or further
        bool running = k.Live?.Running == true;
        ui.Panel(top);
        var t = top.Inset(Theme.Pad);
        float bw = (t.W - 3 * Theme.Gap) / 5;
        if (ui.Button(new Rect(t.X, t.Y, bw * 2, row), running ? "Stop" : "Play", active: running)) Commands.Send(running ? "stop" : "play");
        if (ui.Button(new Rect(t.X + bw * 2 + Theme.Gap, t.Y, bw * 1.6f, row), Camera.TopDown ? "Perspective" : "Top-down", id: "view mode"))
            Camera.TopDown = !Camera.TopDown;
        float zx = t.X + bw * 3.6f + 2 * Theme.Gap, zw = (t.Right - zx - Theme.Gap) / 2;
        if (ui.Button(new Rect(zx, t.Y, zw, row), "-", id: "closer")) Zoom(1);
        if (ui.Button(new Rect(zx + zw + Theme.Gap, t.Y, zw, row), "+", id: "further")) Zoom(-1);

        // the sheet: spots, capture, the feed
        ui.Panel(sheet);
        var s = sheet.Inset(Theme.Pad);
        int spot = ui.Buttons(new Rect(s.X, s.Y, s.W, row), SpotLabels, keeping ? 3 : lastSpot);
        if (spot == 3) keeping = !keeping;
        else if (spot >= 0) { if (keeping) Keep(spot); else GoTo(spot); keeping = false; }
        float y = s.Y + row + Theme.Gap;
        switch (ui.Buttons(new Rect(s.X, y, s.W, row), recording ? CaptureBusy : CaptureIdle, recording ? 0 : -1))
        {
            case 0: Clip(); break;
            case 1: Shot(); break;
        }
        y += row + Theme.Gap;
        ui.Label(s.X, ui.TextY(new Rect(s.X, y, s.W, row)), captureText, recording ? Theme.Error : Theme.Dim, TextSize.Small);
        y += row;
        ui.Label(s.X, y, "Changes", Theme.Text, TextSize.Bold);
        y += Theme.Row * 1.1f;
        lock (recent)
        {
            if (recentCount == 0) ui.Label(s.X, y, "Nothing yet", Theme.Dim, TextSize.Small);
            for (int i = 0; i < recentCount; i++, y += Theme.Row)
                ui.Label(s.X, y, recent[i], Toasts.Source(recentWho[i]), TextSize.Small);
        }

        // a tap in the view selects what's there (Escape: nothing); a command, so others see it too
        var sel = k.Selection.Selected;
        var first = sel.Count > 0 ? sel[0] : ObjectId.None;
        if (!ui.Typing && input.Key(ShellKeys.Escape) && sel.Count > 0) Commands.Send("select none");
        if (input.Released && !dragged && !cameraBusy && !overPanel && !ui.PointerOverUi && view.Contains(input.Pointer) && WorldAt(input.Pointer) is { } wp)
        {
            var hit = PickAt(wp, sel);
            if (hit != first) Commands.Send(hit.IsNone ? "select none" : "select " + Lines.Ref(k.Scene, hit));
        }
        ui.End();
    }

    void Zoom(int notches)
    {
        if (Camera.TopDown) Camera.Zoom2D = Math.Clamp(Camera.Zoom2D * MathF.Pow(1.3f, notches), 2, 400);
        else Camera.Distance = Math.Clamp(Camera.Distance * MathF.Pow(0.75f, notches), 0.2f, 5000);
    }

    /// <summary>Starts or stops a clip.</summary>
    public void Clip()
    {
        if (recording)
        {
            if (Run("capture stop")) { recording = false; }
        }
        else if (Run($"capture start build/captures/director-{++clips}.y4m")) recording = true;
    }

    /// <summary>Takes a screenshot.</summary>
    public void Shot() => Run($"shot build/captures/director-{++shots}.png");

    bool Run(string line)
    {
        bool ok = Commands.Send(line);
        string text = Commands.LastAnswer;
        captureText = Lines.Short(ok ? (string.IsNullOrEmpty(text) ? line : text) : "Not offered here: " + text, 56);
        return ok;
    }

    /// <summary>What a tap at a ground point selects: the object standing nearest it (within 1.5 m), then the unit it
    /// belongs to, as the other shells choose. Read from the saved scene, on a tap only.</summary>
    ObjectId PickAt(Vector3 w, IReadOnlyList<ObjectId> selected)
    {
        if (k.ActiveScene == null) return ObjectId.None;
        var scene = k.Scene;
        var best = ObjectId.None;
        float bestD = 1.5f;
        foreach (var o in scene.Objects)
        {
            if (Picking.IsSection(o)) continue;
            var p = Placement.World(scene, o.Id).Translation;
            float d = new Vector2(p.X - w.X, p.Z - w.Z).Length();
            if (d < bestD) { best = o.Id; bestD = d; }
        }
        return Picking.Choose(scene, best, selected);
    }

    public Rect? Find(string label) => ui.Find(label);
    public Vector3? WorldAt(Vector2 screen) => Camera.Ground(screen);
    public Vector2? ScreenOf(Vector3 world) => Camera.ScreenOf(world);

    public void Dispose() => k.Feed.Changed -= listen;
}
