using System.Numerics;
using Kettle.Kernel;
using Kettle.Render;
using Kettle.UI;
using K = Kettle.Kernel.Kernel;

namespace Kettle.Shells.Template;

// the shell's own rectangle, not the game's Kettle.Rect
using Rect = Kettle.UI.Rect;

/// <summary>The template shell: the smallest whole shell, to copy (docs/Shells.md). The world in a view with the
/// usual camera; a pill with Play, Undo, Redo and Checkpoint (edits are kept
/// as they're made: there is no Save, only a named point to come back to); a click picks an object, Escape lets it go; the selection's
/// name; the last few changes from the feed, whoever made them. Everything it changes goes to the kernel as a command
/// line, so it's undoable, shared and recorded like any other edit; what it keeps is only how it looks.
/// It allocates nothing per frame: text is made when something changes (the feed, the selection), not while drawing.</summary>
public sealed class TemplateShell : IShell
{
    public string Name => "template";

    readonly K k;
    readonly Widgets ui = new();
    readonly Action<Entry> listen;
    public CommandSender Commands { get; }
    public SceneCamera Camera { get; } = new() { Yaw = 30, Pitch = 35, Distance = 18 };
    public PanelMode Panels { get; set; }
    public Rect ViewRect => view;
    Rect view;

    // what's drawn, made when it changes
    const int Kept = 6;
    readonly string[] recent = new string[Kept];   // the newest changes, newest first
    int recentCount;
    ObjectId named = ObjectId.None;
    string selectedText = "Nothing selected";
    static readonly string[] Pill = { "Play", "Undo", "Redo", "Checkpoint" };
    static readonly string[] PillRunning = { "Stop", "Undo", "Redo", "Checkpoint" };

    public TemplateShell(K kernel)
    {
        k = kernel;
        Commands = new CommandSender(kernel);
        // the feed: every change, whoever made it (the mouse, a script, an agent, a file on disk, a peer)
        listen = e => { if (Toasts.Describe(k, e) is { } text) Remember(text); };
        k.Feed.Changed += listen;
    }

    /// <summary>The newest change it shows (null before any).</summary>
    public string Newest { get { lock (recent) return recentCount > 0 ? recent[0] : null; } }
    /// <summary>The selection's name as shown.</summary>
    public string SelectedText => selectedText;

    void Remember(string text)
    {
        lock (recent)
        {
            Array.Copy(recent, 0, recent, 1, Kept - 1);
            recent[0] = Lines.Short(text, 70);
            recentCount = Math.Min(Kept, recentCount + 1);
        }
    }

    public void Frame(in ShellInput input, UiCanvas c, SceneRenderer renderer)
    {
        c.Begin(renderer?.Width ?? c.PixelWidth, renderer?.Height ?? c.PixelHeight);
        ui.Begin(c, input);
        view = new Rect(0, 0, c.Width, c.Height);
        float m = Theme.Margin > 0 ? Theme.Margin : 8;

        // the camera first, under the panels: view state, never a command (F frames the selection)
        if (!ui.Typing && input.Tapped(ViewKeys.F) && k.ActiveScene != null) Camera.FrameObjects(k.Scene, k.Selection.Selected);
        bool cameraBusy = Camera.Update(input, view, c.Width, c.Height, false, ui.Typing);
        renderer?.SetView(Camera.View, Camera.Projection, Camera.Eye);
        GroundGrid.Draw(c, Camera, view, 1);

        // the pill: each button is one command line
        bool running = k.Live?.Running == true;
        var pill = new Rect(m, m, 4 * 84 + 2 * Theme.Pad, Theme.Row + 2 * Theme.Pad);
        ui.Panel(pill);
        switch (ui.Buttons(pill.Inset(Theme.Pad), running ? PillRunning : Pill))
        {
            case 0: Commands.Send(running ? "stop" : "play"); break;
            case 1: Commands.Send("undo"); break;
            case 2: Commands.Send("redo"); break;
            case 3: Commands.Send($"checkpoint \"Checkpoint {k.History.Checkpoints.Count + 1}\""); break;   // made on a click only
        }

        // the selection, read from the kernel; its name made only when it changes
        var sel = k.Selection.Selected;
        var first = sel.Count > 0 ? sel[0] : ObjectId.None;
        if (first != named)
        {
            named = first;
            selectedText = first.IsNone || k.ActiveScene == null ? "Nothing selected" : k.NameOf(first) ?? "Nothing selected";
        }
        var info = new Rect(m, pill.Bottom + m, 300, Theme.Row * (2 + recentCount) + 2 * Theme.Pad);
        ui.Panel(info);
        float y = info.Y + Theme.Pad;
        ui.Label(info.X + Theme.Pad, y, selectedText, Theme.Text, TextSize.Bold);
        y += Theme.Row * 1.5f;
        lock (recent)
            for (int i = 0; i < recentCount; i++, y += Theme.Row)
                ui.Label(info.X + Theme.Pad, y, recent[i], Theme.Dim, TextSize.Small);

        ViewToggle();

        // a click in the view selects what's there (Escape: nothing); a command, so others see it too
        if (!ui.Typing && input.Key(ShellKeys.Escape) && sel.Count > 0) Commands.Send("select none");
        if (input.Released && !cameraBusy && !ui.PointerOverUi && view.Contains(input.Pointer) && WorldAt(input.Pointer) is { } w)
        {
            var hit = PickAt(w, sel);
            if (hit != first) Commands.Send(hit.IsNone ? "select none" : "select " + Lines.Ref(k.Scene, hit));
        }
        ui.End();
    }

    /// <summary>What a click at a ground point selects: the object standing nearest it (within 1.5 m), then the unit it
    /// belongs to (a prefab, a group), as the other shells choose. Read from the saved scene, on a click only.</summary>
    ObjectId PickAt(Vector3 w, IReadOnlyList<ObjectId> selected)
    {
        if (k.ActiveScene == null) return ObjectId.None;
        var scene = k.Scene;
        var best = ObjectId.None;
        float bestD = 1.5f;
        foreach (var o in scene.Objects)
        {
            if (Picking.IsSection(o)) continue;   // a folder of the hierarchy, not a thing in the world
            var p = Placement.World(scene, o.Id).Translation;
            float d = new Vector2(p.X - w.X, p.Z - w.Z).Length();
            if (d < bestD) { best = o.Id; bestD = d; }
        }
        return Picking.Choose(scene, best, selected);
    }

    /// <summary>The view's switch: perspective or straight down.</summary>
    void ViewToggle()
    {
        var r = new Rect(view.Right - 112, view.Y + 8, 104, 24);
        if (Theme.Margin > 0) Theme.DrawControl(ui.Canvas, r, Theme.Panel);   // glass under it, legible over sky or grass
        if (ui.Button(r, Camera.TopDown ? "Perspective" : "Top-down", id: "view mode")) Camera.TopDown = !Camera.TopDown;
    }

    public Rect? Find(string label) => ui.Find(label);
    public Vector3? WorldAt(Vector2 screen) => Camera.Ground(screen);
    public Vector2? ScreenOf(Vector3 world) => Camera.ScreenOf(world);

    public void Dispose() => k.Feed.Changed -= listen;
}
