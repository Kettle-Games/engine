using System.Globalization;
using System.Numerics;
using Kettle.Kernel;
using Kettle.Terrain;
using Kettle.UI;

namespace Kettle.Shells.Studio;

using Rect = Kettle.UI.Rect;

/// <summary>Terrain brushes (EditorSpec 4.15, boards R7Sculpt, R7More, R7Paint, R7Scatter, R7Grass).
/// <list type="bullet">
/// <item>Terrain is one tool in the pill (T), shown when the scene has a terrain. While it's the tool, its brushes fill
/// the pill's second row: Raise, Lower, Smooth, Flatten, Set height, a ▾ for More sculpt brushes, then Paint, Scatter
/// and Grass.</item>
/// <item>The inspector shows the brush: size, strength, the falloff curve, its own choices, the edit layer its strokes
/// go into.</item>
/// <item>In the world, a white ring on the ground with the falloff dashed inside, a label with the brush and its
/// size, and its keys under it.</item>
/// <item>A drag is one stroke through the kernel's <c>k.Terrain</c> (Begin, a Dab a frame, End): one History entry.
/// With Live edit off while running, it changes the running game only.</item>
/// </list>
/// Shift inverts (Raise and Lower, Place and Erase, Grow and Mow), Ctrl smooths, [ and ] change the size, Esc throws a
/// stroke away and then puts the brush down.</summary>
public sealed partial class StudioShell
{
    /// <summary>The pill's tools from this game (Tools in the pill).</summary>
    public static readonly (string id, string name, Icon icon)[] GameTools = { ("terrain", "Terrain", Icon.Terrain) };

    /// <summary>A brush: what it's called, its icon and the kernel's tool, the inspector's hint, its keys, and the
    /// edit layer its strokes go into by default.</summary>
    public sealed record TerrainBrushKind(string Id, string Name, Icon Icon, TerrainTool Tool, string Hint, string[] Keys, string Layer);

    static readonly string[] SculptKeys = { "Shift lowers", "Ctrl smooths", "[ ] size" };
    public static readonly TerrainBrushKind[] Brushes =
    {
        new("raise", "Raise", Icon.Raise, TerrainTool.Raise, "builds the ground up", SculptKeys, "Landform"),
        new("lower", "Lower", Icon.Lower, TerrainTool.Lower, "digs the ground down", new[] { "Shift raises", "Ctrl smooths", "[ ] size" }, "Landform"),
        new("smooth", "Smooth", Icon.Smooth, TerrainTool.Smooth, "evens out bumps", new[] { "[ ] size" }, "Landform"),
        new("flatten", "Flatten", Icon.Flatten, TerrainTool.Flatten, "levels to the height where you start", new[] { "Ctrl smooths", "[ ] size" }, "Landform"),
        new("set-height", "Set height", Icon.SetHeight, TerrainTool.Set, "sets the ground to a height", new[] { "Alt-click picks", "[ ] size" }, "Finish"),
        new("terrace", "Terrace", Icon.Terrace, TerrainTool.Terrace, "cuts the slope into steps", new[] { "Ctrl smooths", "[ ] size" }, "Landform"),
        new("roughen", "Roughen", Icon.Roughen, TerrainTool.Roughen, "adds small bumps", new[] { "Ctrl smooths", "[ ] size" }, "Landform"),
        new("sharpen", "Sharpen", Icon.Sharpen, TerrainTool.Sharpen, "makes ridges crisp", new[] { "Ctrl smooths", "[ ] size" }, "Landform"),
        new("relax", "Relax", Icon.Relax, TerrainTool.Relax, "eases steep slopes", new[] { "[ ] size" }, "Landform"),
        new("grab", "Grab", Icon.Grab, TerrainTool.Grab, "pulls the ground along", new[] { "[ ] size" }, "Landform"),
        new("clone", "Clone", Icon.Clone, TerrainTool.Clone, "copies the ground beside it", new[] { "[ ] size" }, "Landform"),
        new("erode", "Erode", Icon.Erode, TerrainTool.Erode, "wears it as rain would", new[] { "Ctrl smooths", "[ ] size" }, "Landform"),
        new("paint", "Paint", Icon.Paint, TerrainTool.Paint, "lays a ground layer", new[] { "[ ] size" }, "Paint"),
        new("scatter", "Scatter", Icon.Scatter, TerrainTool.Scatter, "places props", new[] { "Shift erases", "[ ] size" }, "Scatter"),
        new("grass", "Grass", Icon.Grass, TerrainTool.Detail, "grows grass", new[] { "Shift mows", "[ ] size" }, "Grass"),
    };
    const int MoreFrom = 5, MoreTo = 12;   // Brushes[5..12): More sculpt brushes

    /// <summary>The brush in use (its id: "raise", "paint"…), or null: Terrain isn't the tool.</summary>
    public string Brush { get; private set; }
    public float BrushRadius { get; set; } = 8;
    public float BrushStrength { get; set; } = 0.5f;
    public float BrushFalloff { get; set; } = 0.5f;
    /// <summary>Set height's height (metres above the terrain's corner).</summary>
    public float BrushHeight { get; set; } = 10;
    /// <summary>The paint layer Paint lays down; the prop Scatter places; the grass map Grass grows.</summary>
    public string BrushPaint { get; set; }
    public string BrushProp { get; set; }
    public string BrushGrassMap { get; set; }
    public float BrushDensity { get; set; } = 2;
    /// <summary>Scatter erases instead of placing; Grass mows instead of growing.</summary>
    public bool BrushErase { get; set; }
    /// <summary>The brush the pill's last sculpt slot holds (Set height, or the one picked from More).</summary>
    public string SculptSlot { get; private set; } = "set-height";
    /// <summary>More sculpt brushes is open.</summary>
    public bool BrushMoreOpen { get; private set; }

    TerrainBrushKind brushKind;
    TerrainBrush.Target brushOn;
    object brushScene;
    int brushFileAt = -1;
    readonly List<TerrainPaint> paintLayers = new();
    readonly List<string> paintIds = new(), propIds = new(), grassMaps = new();
    readonly List<string> props = new();
    readonly List<(string name, int strokes, string id, string count)> editLayers = new();
    readonly Dictionary<string, string> layerOf = new();
    Vector3? brushAt;
    Rect moreChevron;
    float lastDabX, lastDabZ;
    bool picking;
    string slidingField;

    // ---- the pill ----

    /// <summary>The pill's tools as shown: Terrain only while the scene has a terrain.</summary>
    PillTools.Tool[] PillMain()
    {
        bool has = HasTerrain();
        if (pillMainFor == Tools.Version && pillMainHad == has) return pillMain;
        pillMainFor = Tools.Version; pillMainHad = has;
        pillMain = has ? Tools.Main : Tools.Main.Where(t => t.Id != "terrain").ToArray();
        return pillMain;
    }
    PillTools.Tool[] pillMain;
    int pillMainFor = -1;
    bool pillMainHad;
    object hasTerrainScene;
    int hasTerrainAt = -1;
    bool hasTerrain;

    /// <summary>The open scene has an object with a Terrain (looked at again when History moves).</summary>
    bool HasTerrain()
    {
        if (k.ActiveScene == null) return false;
        int at = k.History.UndoStack.Count + 1000 * k.History.RedoStack.Count;
        if (ReferenceEquals(hasTerrainScene, k.ActiveScene) && hasTerrainAt == at) return hasTerrain;
        hasTerrainScene = k.ActiveScene; hasTerrainAt = at;
        hasTerrain = false;
        foreach (var o in k.Scene.Objects) if (o.GetComponent("Terrain") != null) { hasTerrain = true; break; }
        return hasTerrain;
    }

    /// <summary>T or the pill's Terrain: the brush last used, or back to the transform tools.</summary>
    void ToggleTerrain()
    {
        if (Brush != null) { PutBrushDown(); return; }
        UseBrush(brushKind?.Id ?? "raise");
    }

    // ---- the brush wheel (EditorSpec 4.15, R7Wheel): hold Tab ----

    static readonly string[] WheelBrushes = { "raise", "lower", "smooth", "flatten", "set-height", "terrace", "grab", "erode", "grass", "scatter", "paint", "roughen" };
    static readonly string[] WheelHints = Array.ConvertAll(WheelBrushes, id =>
    {
        var b = Array.Find(Brushes, x => x.Id == id);
        return char.ToUpperInvariant(b.Hint[0]) + b.Hint[1..];
    });
    readonly string[][] wheelHintLines = new string[WheelBrushes.Length][];
    /// <summary>A hint broken into centred lines that fit the wheel's centre, once.</summary>
    string[] WheelHintLines(int i)
    {
        if (wheelHintLines[i] != null) return wheelHintLines[i];
        var lines = new List<string>();
        string line = "";
        foreach (var word in WheelHints[i].Split(' '))
        {
            string next = line.Length == 0 ? word : line + " " + word;
            if (line.Length > 0 && ui.Canvas.Measure(next, TextSize.Small) > 92) { lines.Add(line); line = word; }
            else line = next;
        }
        if (line.Length > 0) lines.Add(line);
        return wheelHintLines[i] = lines.ToArray();
    }
    bool wheelOpen;
    Vector2 wheelAt;
    int wheelHover = -1;
    /// <summary>The brush wheel is open (Tab held).</summary>
    public bool BrushWheelOpen => wheelOpen;

    /// <summary>A 360 px glass disc at the pointer, the brushes around it (68 × 56 cells, icon 20 over the name 11; the
    /// current one controlOn, the one under the pointer accent), a darker centre naming the one under the pointer and its
    /// hint, and "let go of Tab to pick" under it.</summary>
    void BrushWheel(in ShellInput input)
    {
        if (!wheelOpen || Brush == null) return;
        var c = ui.Canvas;
        const float R = 180, ring = 132, centreR = 58;
        var at = new Vector2(MathF.Max(R + 8, MathF.Min(wheelAt.X, screenW - R - 8)), MathF.Max(R + 8, MathF.Min(wheelAt.Y, screenH - R - 30)));
        var disc = new Rect(at.X - R, at.Y - R, 2 * R, 2 * R);
        ui.Panel(disc, R);
        ui.Place("brush wheel", disc);
        // under the pointer: the cell whose angle it points at, outside the centre
        var d = input.Pointer - at;
        int n = WheelBrushes.Length;
        wheelHover = -1;
        if (d.Length() > centreR && d.Length() < R + 20)
        {
            float a = MathF.Atan2(d.X, -d.Y);   // 0 at the top, clockwise
            if (a < 0) a += MathF.Tau;
            wheelHover = (int)MathF.Round(a / (MathF.Tau / n)) % n;
        }
        for (int i = 0; i < n; i++)
        {
            float a = i * MathF.Tau / n;
            var centre = at + new Vector2(MathF.Sin(a), -MathF.Cos(a)) * ring;
            var cell = new Rect(MathF.Round(centre.X - 34), MathF.Round(centre.Y - 28), 68, 56);
            var b = Brushes[IndexOf(WheelBrushes[i])];
            bool current = b.Id == Brush, hover = i == wheelHover;
            if (hover) c.RoundFill(cell, 12, Theme.Accent);
            else if (current) c.RoundFill(cell, 12, FocusChrome.ControlOn);
            Icons.Draw(c, b.Icon, new Vector2(cell.Center.X, cell.Y + 19), 20, Color.white);
            float nw = c.Measure(b.Name, TextSize.Small);
            c.Text(MathF.Round(cell.Center.X - nw / 2), cell.Y + 33, b.Name, Color.white, TextSize.Small);
        }
        // the centre: the brush under the pointer (else the current one) and its hint
        var centreDisc = new Rect(at.X - centreR, at.Y - centreR, 2 * centreR, 2 * centreR);
        c.RoundFill(centreDisc, centreR, new Color(20 / 255f, 26 / 255f, 24 / 255f, 0.72f));
        int shown = wheelHover >= 0 ? wheelHover : Array.IndexOf(WheelBrushes, Brush);
        if (shown >= 0)
        {
            var b = Brushes[IndexOf(WheelBrushes[shown])];
            float tw = c.Measure(b.Name, TextSize.LargeBold);
            c.Text(MathF.Round(at.X - tw / 2), at.Y - 22, b.Name, Color.white, TextSize.LargeBold);
            var lines = WheelHintLines(shown);
            for (int li = 0; li < lines.Length; li++)
            {
                float hw = c.Measure(lines[li], TextSize.Small);
                c.Text(MathF.Round(at.X - hw / 2), at.Y - 2 + li * 14, lines[li], Theme.Dim, TextSize.Small);
            }
        }
        // under the disc
        const string letGo = "let go of Tab to pick";
        float lw = MathF.Ceiling(c.Measure(letGo, TextSize.Small)) + 12;
        var lr = new Rect(MathF.Round(at.X - lw / 2), disc.Bottom + 8, lw, c.LineHeight(TextSize.Small) + 4);
        ui.Panel(lr, 5);
        c.Text(lr.X + 6, lr.Y + 2, letGo, Color.white, TextSize.Small);
    }

    /// <summary>The terrain tool, with this brush.</summary>
    public void UseBrush(string id)
    {
        if (k.Terrain.Drawing) k.Terrain.Cancel();
        FindTerrain(force: false);
        if (brushOn == null) { chrome.Toasts.Say("This scene has no terrain"); PutBrushDown(); return; }
        int i = Math.Max(0, IndexOf(id));
        brushKind = Brushes[i];
        Brush = brushKind.Id;
        if (i >= MoreFrom && i < MoreTo) SculptSlot = brushKind.Id;
        BrushMoreOpen = false;
        picking = false;
        if (Showing == Menu.Tools) Showing = Menu.None;
    }

    void PutBrushDown()
    {
        if (k.Terrain.Drawing) k.Terrain.Cancel();
        Brush = null; BrushMoreOpen = false; picking = false; brushAt = null;
    }

    /// <summary>The width the pill's second row needs for the brushes.</summary>
    float BrushRowW => 5 * (FocusChrome.ToolBtn + 2) + 24 + 4 + 1 + 6 + 3 * (FocusChrome.ToolBtn + 2) - 2;

    /// <summary>The brushes in the pill's second row: five sculpt slots, ▾, a rule, Paint, Scatter, Grass.</summary>
    void BrushRow(Rect row)
    {
        var c = ui.Canvas;
        float x = row.X, y = row.Y;   // from the pill's left, under Library (R7Sculpt)
        for (int i = 0; i < 5; i++)
        {
            int bi = i < 4 ? i : IndexOf(SculptSlot);
            var b = Brushes[bi];
            if (FocusChrome.IconButton(ui, new Rect(x, y, FocusChrome.ToolBtn, FocusChrome.ToolBtn), b.Icon, BrushIds[bi], active: Brush == b.Id))
                UseBrush(b.Id);
            x += FocusChrome.ToolBtn + 2;
        }
        // ▾: More sculpt brushes
        var more = moreChevron = new Rect(x, y, 24, FocusChrome.ToolBtn);
        ui.Place("brush more", more);
        bool hover = more.Contains(ui.Input.Pointer);
        if (hover) ui.Over(more);
        if (BrushMoreOpen) c.RoundFill(more, 9, FocusChrome.On);
        else if (hover) c.RoundFill(more, 9, FocusChrome.HoverFill);
        Icons.Draw(c, BrushMoreOpen ? Icon.ChevronUp : Icon.ChevronDown, more.Center, 12, BrushMoreOpen ? FocusChrome.OnInk : Theme.Text);
        if (ui.Clicked(more)) BrushMoreOpen = !BrushMoreOpen;
        x += 24 + 4;
        c.Fill(new Rect(x, y + 10, 1, FocusChrome.ToolBtn - 20), FocusChrome.Separator);
        x += 7;
        for (int i = MoreTo; i < Brushes.Length; i++)
        {
            var b = Brushes[i];
            if (FocusChrome.IconButton(ui, new Rect(x, y, FocusChrome.ToolBtn, FocusChrome.ToolBtn), b.Icon, BrushIds[i], active: Brush == b.Id)) UseBrush(b.Id);
            x += FocusChrome.ToolBtn + 2;
        }
    }
    static int IndexOf(string id) { for (int i = 0; i < Brushes.Length; i++) if (Brushes[i].Id == id) return i; return -1; }
    static readonly string[] BrushIds = Brushes.Select(b => "brush " + b.Id).ToArray();

    /// <summary>More sculpt brushes (R7More): two columns of the rest, above the pill.</summary>
    void BrushMore(float screenW, float screenH)
    {
        if (!BrushMoreOpen || Brush == null) return;
        var c = ui.Canvas;
        int n = MoreTo - MoreFrom, rows = (n + 1) / 2;
        float w = 470, h = 14 + rows * 44 + 8 + 28;
        var r = new Rect(MathF.Round((screenW - w) / 2), screenH - 132 - h, w, h);
        ui.Panel(r, 16);
        ui.Place("brush more menu", r);
        float colW = (w - 20) / 2;
        for (int i = 0; i < n; i++)
        {
            var b = Brushes[MoreFrom + i];
            var row = new Rect(r.X + 10 + (i % 2) * colW, r.Y + 10 + (i / 2) * 44, colW - 4, 44);
            ui.Place(BrushIds[MoreFrom + i], row);
            bool hover = row.Contains(ui.Input.Pointer);
            if (hover) ui.Over(row);
            if (Brush == b.Id) c.RoundFill(row, 10, Theme.Accent);
            else if (hover) c.RoundFill(row, 10, FocusChrome.HoverFill);
            var ink = Brush == b.Id ? Theme.OnAccent : Theme.Text;
            Icons.Draw(c, b.Icon, new Vector2(row.X + 20, row.Center.Y), 17, ink);
            c.Text(row.X + 40, row.Y + 6, b.Name, ink);
            c.Text(row.X + 40, row.Y + 24, b.Hint, ink with { a = 0.85f }, TextSize.Small);
            if (ui.Clicked(row)) UseBrush(b.Id);
        }
        c.Fill(new Rect(r.X + 14, r.Bottom - 34, w - 28, 1), FocusChrome.Separator with { a = 0.16f });
        c.Text(r.X + 16, r.Bottom - 26, "The one you pick takes the last sculpt slot in the pill", Theme.Text with { a = 0.85f }, TextSize.Small);
        if (ui.Input.Pressed && !r.Contains(ui.Input.Pointer) && !moreChevron.Contains(ui.Input.Pointer)) BrushMoreOpen = false;
    }

    // ---- the terrain and its file ----

    /// <summary>The scene's terrain (its first object with a Terrain), and from its file the paint layers, grass maps
    /// and edit layers; the props from the scene's scatter fields. Again when History moves.</summary>
    void FindTerrain(bool force)
    {
        int at = k.History.UndoStack.Count + 1000 * k.History.RedoStack.Count;
        if (!force && ReferenceEquals(brushScene, k.ActiveScene) && brushOn != null && brushFileAt == at) return;
        if (!ReferenceEquals(brushScene, k.ActiveScene)) { BrushPaint = null; BrushProp = null; BrushGrassMap = null; }
        brushScene = k.ActiveScene; brushFileAt = at;
        brushOn = null;
        paintLayers.Clear(); paintIds.Clear(); grassMaps.Clear(); editLayers.Clear(); props.Clear(); propIds.Clear();
        if (k.ActiveScene == null) return;
        foreach (var o in k.Scene.Objects)
        {
            if (k.Project?.Scatter is { } sc)
                foreach (var comp in o.Components)
                    if (comp.Type == sc.Type && comp.Get(sc.Kinds) is { Kind: ValueKind.Array } kinds)
                        foreach (var kind in kinds.Items)
                            if (kind.Get(sc.KindName) is { Kind: ValueKind.String } name && !props.Contains(name.AsString)) { props.Add(name.AsString); propIds.Add("brush prop " + name.AsString); }
            if (brushOn != null || o.GetComponent("Terrain") == null) continue;
            try { brushOn = k.Terrain.Find("#" + o.Id); } catch (CommandError) { }
        }
        if (brushOn == null) return;
        try
        {
            var file = TerrainFile.Parse(System.IO.File.ReadAllText(k.Workspace.Abs(brushOn.Path)), brushOn.Path);
            foreach (var p in file.Paint) if (!string.IsNullOrEmpty(p.Name)) { paintLayers.Add(p); paintIds.Add("brush layer " + p.Name); }
            foreach (var d in file.Detail) if (!string.IsNullOrEmpty(d.Name)) grassMaps.Add(d.Name);
            foreach (var l in file.Layers) editLayers.Add((l.Name, l.Strokes.Count, "brush into " + l.Name, l.Strokes.Count == 1 ? "1 stroke" : l.Strokes.Count.ToString(CultureInfo.InvariantCulture) + " strokes"));
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or CommandError) { Log.Warn($"terrain brush: {brushOn.Path}: {e.Message}"); }
        if (BrushPaint == null || paintLayers.FindIndex(p => p.Name == BrushPaint) < 0) BrushPaint = paintLayers.Count > 1 ? paintLayers[1].Name : paintLayers.Count > 0 ? paintLayers[0].Name : null;
        if (BrushProp == null || !props.Contains(BrushProp)) BrushProp = props.FirstOrDefault();
        if (BrushGrassMap == null || !grassMaps.Contains(BrushGrassMap)) BrushGrassMap = grassMaps.FirstOrDefault();
    }

    /// <summary>The edit layer this brush's strokes go into.</summary>
    string LayerFor(TerrainBrushKind b) => layerOf.TryGetValue(b.Id, out var l) ? l : b.Layer;

    // ---- the view ----

    /// <summary>The ground under a screen point: the terrain's (the host's surface), else the ground plane.</summary>
    Vector3? BrushGround(Vector2 s)
    {
        if (SceneCamera.Surface == null) return Camera.Ground(s);
        var (from, dir) = Camera.Ray(s);
        return SceneCamera.Surface(from, dir);
    }

    /// <summary>The view's pointer: the brush's while one is in use (the camera still flies), else picking and handles.</summary>
    void ViewOrBrush(in ShellInput input)
    {
        if (!BrushInput(input, view.Contains(input.Pointer))) { ViewInput(input); return; }
        var rest = input;
        rest.Pressed = rest.Released = rest.Held = false;
        ViewInput(rest);
    }

    /// <summary>The pointer is over the panels: a stroke ends when the button comes up.</summary>
    void BrushIdle(in ShellInput input)
    {
        if (k.Terrain.Drawing && !input.Held) EndStroke();
    }

    /// <summary>The brush's keys: T, [ and ], and Q W E R put it down (any time the view has the keys).</summary>
    void BrushKeys(in ShellInput input)
    {
        // hold Tab: the brush wheel at the pointer; let go to pick the brush under it
        if (Brush != null && !ui.Typing && input.Is(ViewKeys.Tab))
        {
            if (!wheelOpen) { wheelOpen = true; wheelAt = input.Pointer; wheelHover = -1; }
            else if (wheelAt.X < 0 && input.Pointer.X >= 0) wheelAt = input.Pointer;   // opened with the pointer off the window
        }
        else if (wheelOpen)
        {
            wheelOpen = false;
            if (wheelHover >= 0 && Brush != null) UseBrush(WheelBrushes[wheelHover]);
        }
        if (ui.Typing || input.RightHeld || input.Is(ViewKeys.Ctrl)) return;
        if (input.Tapped(ViewKeys.T) && (Brush != null || HasTerrain())) ToggleTerrain();
        if (Brush == null) return;
        if (input.Tapped(ViewKeys.BracketLeft)) BrushRadius = MathF.Max(0.5f, MathF.Round(BrushRadius / 1.25f, 1));
        if (input.Tapped(ViewKeys.BracketRight)) BrushRadius = MathF.Min(500, MathF.Round(BrushRadius * 1.25f, 1));
        if (input.Tapped(ViewKeys.Q) || input.Tapped(ViewKeys.W) || input.Tapped(ViewKeys.E) || input.Tapped(ViewKeys.R)) PutBrushDown();
    }

    /// <summary>The brush in the view: a stroke while the button is held. True when it took the pointer (no picking or
    /// handles meanwhile).</summary>
    bool BrushInput(in ShellInput input, bool overView)
    {
        if (Brush == null) return false;
        if (wheelOpen) { brushAt = null; return true; }   // the wheel has the pointer
        FindTerrain(force: false);
        if (brushOn == null) { PutBrushDown(); return false; }   // deleted, undone, or another scene's
        if (input.Key(ShellKeys.Escape)) { if (k.Terrain.Drawing) k.Terrain.Cancel(); else if (picking) picking = false; else PutBrushDown(); return true; }
        if (!overView) brushAt = null;
        if (input.Pressed && brushAt is { } start)
        {
            // Pick (Set height): the height under the pointer, no stroke
            if (picking) { BrushHeight = MathF.Round(start.Y - brushOn.Corner.Y, 2); picking = false; return true; }
            var b = brushKind;
            var tool = b.Tool;
            bool shift = input.Is(ViewKeys.Shift), erase = BrushErase != shift;
            if (shift && tool is TerrainTool.Raise or TerrainTool.Lower) tool = tool == TerrainTool.Raise ? TerrainTool.Lower : TerrainTool.Raise;
            if (input.Is(ViewKeys.Ctrl) && b.Tool is not (TerrainTool.Paint or TerrainTool.Scatter or TerrainTool.Detail or TerrainTool.Set)) tool = TerrainTool.Smooth;
            if (tool == TerrainTool.Scatter && erase) tool = TerrainTool.Erase;
            var stroke = new TerrainStroke
            {
                Tool = tool, Radius = BrushRadius, Strength = BrushStrength, Hardness = 1 - BrushFalloff,
                Target = tool switch { TerrainTool.Flatten => float.NaN, TerrainTool.Set => BrushHeight, TerrainTool.Detail => erase ? 0 : 1, _ => 0 },
                Paint = tool == TerrainTool.Paint ? BrushPaint : null,
                Kind = tool switch { TerrainTool.Scatter => BrushProp, TerrainTool.Detail => BrushGrassMap, _ => null },
                Density = tool == TerrainTool.Scatter ? BrushDensity : 0,
                Step = tool switch { TerrainTool.Terrace => MathF.Max(0.5f, BrushRadius / 4), TerrainTool.Roughen => MathF.Max(0.5f, BrushRadius / 3), _ => 0 },
                OffsetX = tool == TerrainTool.Clone ? -2 * BrushRadius : 0,
            };
            if (tool == TerrainTool.Paint && stroke.Paint == null) { Commands.LastRefusal($"{brushOn.Name} has no ground layers to paint"); return true; }
            if (tool == TerrainTool.Scatter && stroke.Kind == null) { Commands.LastRefusal("nothing to scatter: this scene has no prop field"); return true; }
            try
            {
                k.Terrain.Begin(brushOn, stroke, Who.Mouse, LayerFor(b), forNowOnly: Running && !SavesByDefault);
                k.Terrain.Dab(start.X, start.Z);
                lastDabX = start.X; lastDabZ = start.Z;
            }
            catch (CommandError e) { Commands.LastRefusal(e.Message); }
        }
        else if (k.Terrain.Drawing && input.Held && brushAt is { } p)
        {
            // a dab every quarter of the brush along the drag (and one a frame held still: it builds up)
            float dx = p.X - lastDabX, dz = p.Z - lastDabZ, step = MathF.Max(0.25f, BrushRadius * 0.25f);
            int n = Math.Clamp((int)(MathF.Sqrt(dx * dx + dz * dz) / step), 1, 32);
            for (int i = 1; i <= n; i++) k.Terrain.Dab(lastDabX + dx * i / n, lastDabZ + dz * i / n);
            lastDabX = p.X; lastDabZ = p.Z;
        }
        if (k.Terrain.Drawing && (input.Released || !input.Held)) EndStroke();
        return true;
    }

    /// <summary>Set height: an Alt-click (Alt is the camera's for drags) takes the height under the pointer.</summary>
    bool BrushAltPick(Vector2 at)
    {
        if (Brush == null || brushKind.Tool != TerrainTool.Set || brushOn == null) return false;
        if (BrushGround(at) is { } g) { BrushHeight = MathF.Round(g.Y - brushOn.Corner.Y, 2); picking = false; }
        return true;
    }

    void EndStroke()
    {
        try { k.Terrain.End(); }
        catch (CommandError e) { Commands.LastRefusal(e.Message); }
    }

    /// <summary>The ground under the pointer and the ring there, drawn with the gizmos (under the panels and the
    /// pill): white (never a colour per brush), over a dark edge so it reads on snow; the falloff's start dashed
    /// inside; a dot at the centre; the label and the keys beside it.</summary>
    void BrushRing(in ShellInput input)
    {
        brushAt = Brush != null && !wheelOpen && view.Contains(input.Pointer) ? BrushGround(input.Pointer) : null;
        if (brushAt is not { } at) return;
        var c = ui.Canvas;
        // the ring's ground points (about 290 drops onto the terrain) are kept while the brush rests: remade when it
        // moves, changes size or softness, or the ground changes (a stroke, an undo)
        int hist = k.History.Timeline.Count;
        groundFresh = k.Terrain.Drawing || at != groundAt || BrushRadius != groundRadius || BrushFalloff != groundFalloff || hist != groundHistory;
        if (groundFresh) { groundAt = at; groundRadius = BrushRadius; groundFalloff = BrushFalloff; groundHistory = hist; }
        groundNext = 0;
        Wash(at);
        // R7Sculpt: a 2.5 px ring over a soft dark edge, the dashes 2 px, a 6 px dot
        float right = Circle(at, BrushRadius, 0, Color.white, 2.5f, new Color(0, 0, 0, 0.3f));
        if (BrushFalloff > 0.05f && BrushFalloff < 0.97f) Circle(at, BrushRadius * (1 - BrushFalloff), 4, new Color(1, 1, 1, 0.9f), 2, new Color(0, 0, 0, 0.15f));
        if (Camera.ScreenOf(at) is not { } s) return;
        c.RoundFill(new Rect(s.X - 3, s.Y - 3, 6, 6), 3, Color.white);
        if (picking) { c.Text(s.X + 12, s.Y - 20, "Click to pick the height", Color.white, TextSize.Small); return; }

        // the label, 12 px right of the ring: "Raise · 8 m · 0.50", and the keys under it
        string label = RingLabel();
        float lw = MathF.Ceiling(c.Measure(label)) + 18, lh = c.LineHeight(TextSize.Normal) + 10;
        float x = MathF.Max(right, s.X) + 12, y = MathF.Round(s.Y - lh / 2);
        var lr = new Rect(MathF.Round(x), y, lw, lh);
        ui.Panel(lr, 9);
        c.Text(lr.X + 9, lr.Y + 5, label, Theme.Text);
        float kx = lr.X, kh = c.LineHeight(TextSize.Small) + 6;
        for (int ki = 0; ki <= brushKind.Keys.Length; ki++)
        {
            string key = ki < brushKind.Keys.Length ? brushKind.Keys[ki] : "Tab brushes";
            float kw = MathF.Ceiling(c.Measure(key, TextSize.Small)) + 12;
            var kr = new Rect(kx, lr.Bottom + 6, kw, kh);
            ui.Panel(kr, 5);
            c.Text(kr.X + 6, kr.Y + 3, key, Theme.Text, TextSize.Small);
            kx += kw + 4;
        }

        // one circle on the ground: each point dropped onto the terrain; dashed when dash > 0. Its right-most x.
        float Circle(Vector3 centre, float r, int dash, Color colour, float width, Color edge)
        {
            const int n = 64;
            Vector2? prev = null;
            float most = float.MinValue;
            for (int i = 0; i <= n; i++)
            {
                float a = i * MathF.Tau / n;
                var p = centre + new Vector3(MathF.Cos(a) * r, 0, MathF.Sin(a) * r);
                var sp = OnGround(p, r);
                if (sp is { } q) most = MathF.Max(most, q.X);
                if (prev is { } a0 && sp is { } a1 && (dash == 0 || i % 2 == 0))
                {
                    if (edge.a > 0) c.Line(a0, a1, edge, width + 3);
                    c.Line(a0, a1, colour, width);
                }
                prev = sp;
            }
            return most;
        }
    }

    /// <summary>A point of the ring dropped onto the ground (from above it by the brush's size), on screen.</summary>
    Vector2? OnGround(Vector3 p, float r)
    {
        int i = groundNext++;
        if (groundFresh || i >= ground.Length)
        {
            if (SceneCamera.Surface?.Invoke(new Vector3(p.X, p.Y + r + 30, p.Z), -Vector3.UnitY) is { } g) p = g;
            if (i < ground.Length) ground[i] = p;
        }
        else p = ground[i];
        return Camera.ScreenOf(p + new Vector3(0, 0.05f, 0));
    }
    // the ring's points on the ground, in the order they're asked for each frame (wash, ring, the falloff's ring)
    readonly Vector3[] ground = new Vector3[WashRings * (WashAngles + 1) + 2 * 65];
    int groundNext, groundHistory = -1;
    bool groundFresh;
    Vector3 groundAt;
    float groundRadius = -1, groundFalloff = -1;

    // the wash's rings (centre, the hardness, then three steps out to the edge) by its angles, on screen
    const int WashAngles = 32, WashRings = 5;
    readonly Vector2?[] wash = new Vector2?[WashRings * (WashAngles + 1)];
    static readonly float[] WashAlpha = { 0.22f, 0.22f, 0.22f * (1 - 0.259f), 0.22f * (1 - 0.741f), 0 };   // smoothstep at ⅓, ⅔

    /// <summary>A soft white wash inside the ring: .22 out to the hardness, fading to nothing at the edge.</summary>
    void Wash(Vector3 at)
    {
        var c = ui.Canvas;
        float hard = 1 - BrushFalloff;
        for (int ring = 0; ring < WashRings; ring++)
        {
            float f = ring == 0 ? 0 : ring == 1 ? hard : hard + (1 - hard) * (ring - 1) / 3f;
            for (int i = 0; i <= WashAngles; i++)
            {
                float a = i * MathF.Tau / WashAngles, r = BrushRadius * f;
                wash[ring * (WashAngles + 1) + i] = ring == 0 && i > 0 ? wash[0] : OnGround(at + new Vector3(MathF.Cos(a) * r, 0, MathF.Sin(a) * r), BrushRadius);
            }
        }
        for (int ring = 0; ring < WashRings - 1; ring++)
        {
            Color inner = new(1, 1, 1, WashAlpha[ring]), outer = new(1, 1, 1, WashAlpha[ring + 1]);
            for (int i = 0; i < WashAngles; i++)
            {
                if (wash[ring * (WashAngles + 1) + i] is not { } a || wash[ring * (WashAngles + 1) + i + 1] is not { } b
                    || wash[(ring + 1) * (WashAngles + 1) + i + 1] is not { } d || wash[(ring + 1) * (WashAngles + 1) + i] is not { } e) continue;
                c.FillQuad(a, b, d, e, inner, inner, outer, outer);
            }
        }
    }

    string ringLabel, ringLabelBrush, ringLabelChoice;
    float ringLabelSize = -1, ringLabelPower = -1;
    string RingLabel()
    {
        // the brush's own choice where it has one ("Scatter · oak · 40 m", "Paint · Mud · 8 m"), else its strength
        string choice = brushKind.Tool switch { TerrainTool.Scatter => BrushProp, TerrainTool.Paint => BrushPaint, TerrainTool.Detail => BrushGrassMap, _ => null };
        if (ringLabelBrush != Brush || ringLabelSize != BrushRadius || ringLabelPower != BrushStrength || !ReferenceEquals(ringLabelChoice, choice))
        {
            ringLabelBrush = Brush; ringLabelSize = BrushRadius; ringLabelPower = BrushStrength; ringLabelChoice = choice;
            ringLabel = choice != null ? brushKind.Name + " · " + choice + " · " + Lines.N(BrushRadius) + " m"
                : brushKind.Name + " · " + Lines.N(BrushRadius) + " m · " + BrushStrength.ToString("0.00", CultureInfo.InvariantCulture);
        }
        return ringLabel;
    }

    // ---- the inspector ----

    /// <summary>The inspector while Terrain is the tool: the brush (R7Sculpt, R7Paint, R7Scatter, R7Grass).</summary>
    void BrushInspector(Rect body)
    {
        if (brushKind == null) return;
        FindTerrain(force: false);
        var c = ui.Canvas;
        var b = brushKind;
        float x = body.X + 14, w = body.W - 28, y = body.Y + 12;
        c.Text(x, y, b.Name, Theme.Text, TextSize.LargeBold);
        y += c.LineHeight(TextSize.LargeBold) + 2;
        c.Text(x, y, BrushSubtitle(), Theme.Text with { a = 0.85f }, TextSize.Small);
        y += c.LineHeight(TextSize.Small) + 12;

        // two modes: Scatter Place · Erase, Grass Grow · Mow
        if (b.Tool is TerrainTool.Scatter or TerrainTool.Detail)
        {
            bool scatter = b.Tool == TerrainTool.Scatter;
            Segmented(new Rect(x, y, w, 30), scatter ? "Place" : "Grow", scatter ? Icon.Scatter : Icon.Grass, scatter ? "Erase" : "Mow", scatter ? Icon.Close : Icon.Mow);
            y += 30 + 14;
        }

        y = Heading(x, y, w, "Brush");
        y = Slider(x, y, w, "brush size", "Size", BrushRadius, 0.5f, 100, SizeChip(), setRadius ??= v => BrushRadius = MathF.Round(v, 1));
        // Scatter: its density instead of strength and falloff (R7Scatter)
        if (b.Tool != TerrainTool.Scatter)
        {
            y = Slider(x, y, w, "brush strength", "Strength", BrushStrength, 0.01f, 1, PowerChip(), setPower ??= v => BrushStrength = MathF.Round(v, 2));
            y = Falloff(x, y, w);
        }

        switch (b.Tool)
        {
            case TerrainTool.Set:
            {
                y = Heading(x, y, w, "Height");
                var chip = new Rect(x, y, 110, 26);
                c.RoundFill(chip, 7, FocusChrome.HoverFill);
                c.Text(chip.X + 8, ui.TextY(chip, TextSize.Small), HeightChip(), Theme.Text, TextSize.Small);
                if (FocusChrome.WordButton(ui, new Rect(chip.Right + 6, y, 74, 26), Icon.PickHeight, "Pick", "brush pick", active: picking)) picking = !picking;
                y += 26 + 14;
                break;
            }
            case TerrainTool.Paint:
            {
                y = Heading(x, y, w, "Ground layers");
                if (paintLayers.Count == 0) { c.Text(x, y, "This terrain has no ground layers", Theme.Dim, TextSize.Small); y += 24; break; }
                for (int i = 0; i < paintLayers.Count; i++)
                {
                    var r = new Rect(x + (i % 3) * (58 + 10), y + (i / 3) * (34 + 22), 58, 34);
                    var p = paintLayers[i];
                    ui.Place(paintIds[i], r);
                    bool on = p.Name == BrushPaint;
                    if (on) c.RoundFill(r, 7, Theme.Accent);
                    c.RoundFill(on ? new Rect(r.X + 2, r.Y + 2, r.W - 4, r.H - 4) : r, on ? 5 : 7, SwatchOf(p));
                    c.Text(r.X, r.Bottom + 3, p.Name, Theme.Text, TextSize.Small);
                    if (r.Contains(ui.Input.Pointer)) ui.Over(r);
                    if (ui.Clicked(r)) BrushPaint = p.Name;
                }
                y += ((paintLayers.Count + 2) / 3) * (34 + 22) + 8;
                break;
            }
            case TerrainTool.Scatter:
            {
                y = Slider(x, y, w, "brush density", "Density (per 100 m²)", BrushDensity, 0.1f, 20, DensityChip(), setDensity ??= v => BrushDensity = MathF.Round(v, 1));
                y = Heading(x, y, w, "Props");
                if (props.Count == 0) { c.Text(x, y, "No prop field in this scene", Theme.Dim, TextSize.Small); y += 24; break; }
                int shown = Math.Min(props.Count, 9);
                for (int i = 0; i < shown; i++)
                {
                    var r = new Rect(x + (i % 3) * (58 + 10), y + (i / 3) * (46 + 22), 58, 46);
                    ui.Place(propIds[i], r);
                    bool on = props[i] == BrushProp;
                    if (on) c.RoundFill(new Rect(r.X - 2, r.Y - 2, r.W + 4, r.H + 4), 9, Theme.Accent);
                    c.RoundFill(r, 7, on ? new Color(0.36f, 0.48f, 0.34f, 1) : FocusChrome.HoverFill);
                    Icons.Draw(c, Icon.Object, r.Center, 17, Theme.Text with { a = 0.7f });
                    if (on)
                    {
                        c.RoundFill(new Rect(r.Right - 18, r.Y + 2, 16, 16), 8, Theme.Accent);
                        Icons.Draw(c, Icon.Check, new Vector2(r.Right - 10, r.Y + 10), 10, Theme.OnAccent);
                    }
                    c.Text(r.X, r.Bottom + 3, props[i], Theme.Text, TextSize.Small);
                    if (r.Contains(ui.Input.Pointer)) ui.Over(r);
                    if (ui.Clicked(r)) BrushProp = props[i];
                }
                y += ((shown + 2) / 3) * (46 + 22) + 8;
                break;
            }
            case TerrainTool.Detail:
            {
                y = Heading(x, y, w, "Grass");
                if (grassMaps.Count == 0) { c.Text(x, y, "This terrain has no grass maps", Theme.Dim, TextSize.Small); y += 24; break; }
                float gx = x;
                foreach (var g in grassMaps)
                {
                    float gw = MathF.Ceiling(c.Measure(g, TextSize.Small)) + 18;
                    if (Chip(new Rect(gx, y, gw, 26), g, g == BrushGrassMap)) BrushGrassMap = g;
                    gx += gw + 6;
                }
                y += 26 + 14;
                break;
            }
        }

        // Strokes go into: the file's edit layers; the brush's is blue
        float intoY = y;
        y = Heading(x, y, w, "Strokes go into");
        // + New layer: the brush's strokes go into a new edit layer (the file has it from its first stroke)
        if (FocusChrome.IconButton(ui, new Rect(x + w - 26, intoY + 1, 26, 26), Icon.Add, "brush new layer")) layerOf[b.Id] = NewLayerName();
        string into = LayerFor(b);
        bool listed = false;
        foreach (var (name, _, id, count) in editLayers)
        {
            LayerRow(new Rect(x - 4, y, w + 8, 28), name, id, count, name == into);
            listed |= name == into;
            y += 30;
        }
        if (!listed) { LayerRow(new Rect(x - 4, y, w + 8, 28), into, "brush into new", "no strokes yet", true); y += 30; }
        y += 10;

        // Show: the overlays (not yet)
        y = Heading(x, y, w, "Show");
        float sx = x;
        for (int i = 0; i < ShowChips.Length; i++)
        {
            float sw = MathF.Ceiling(c.Measure(ShowChips[i], TextSize.Small)) + 18;
            if (Chip(new Rect(sx, y, sw, 26), ShowChips[i], false, ShowIds[i])) NotYet("the " + ShowChips[i].ToLowerInvariant() + " overlay");
            sx += sw + 6;
        }
    }
    static readonly string[] ShowChips = { "Slope", "Height", "Contours" };
    static readonly string[] ShowIds = { "brush show slope", "brush show height", "brush show contours" };

    /// <summary>"New layer", or "New layer 2"… past the ones the file and the brushes have.</summary>
    string NewLayerName()
    {
        for (int n = 1; ; n++)
        {
            string name = n == 1 ? "New layer" : "New layer " + n.ToString(CultureInfo.InvariantCulture);
            bool taken = layerOf.ContainsValue(name);
            foreach (var l in editLayers) taken |= l.name == name;
            if (!taken) return name;
        }
    }

    void LayerRow(Rect r, string name, string id, string count, bool on)
    {
        var c = ui.Canvas;
        ui.Place(id, r);
        bool hover = r.Contains(ui.Input.Pointer);
        if (hover) ui.Over(r);
        if (on) c.RoundFill(r, 8, Theme.Accent);
        else if (hover) c.RoundFill(r, 8, FocusChrome.HoverFill);
        var ink = on ? Theme.OnAccent : Theme.Text;
        Icons.Draw(c, Icon.Eye, new Vector2(r.X + 16, r.Center.Y), 13, ink);
        c.Text(r.X + 32, ui.TextY(r), name, ink);
        c.Text(r.Right - 10 - c.Measure(count, TextSize.Small), ui.TextY(r, TextSize.Small), count, ink with { a = 0.85f }, TextSize.Small);
        if (ui.Clicked(r) && id != "brush into new") layerOf[brushKind.Id] = name;
    }

    /// <summary>A section: a rule across the panel, then its title.</summary>
    float Heading(float x, float y, float w, string title)
    {
        var c = ui.Canvas;
        c.Fill(new Rect(x - 14, y - 6, w + 28, 1), FocusChrome.Separator with { a = 0.16f });
        y += 6;
        c.Text(x, y, title, Theme.Text, TextSize.Bold);   // 600
        return y + c.LineHeight(TextSize.Normal) + 8;
    }

    bool Chip(Rect r, string label, bool on, string id = null)
    {
        var c = ui.Canvas;
        ui.Place(id ?? "brush chip " + label, r);
        bool hover = r.Contains(ui.Input.Pointer);
        if (hover) ui.Over(r);
        c.RoundFill(r, 13, on ? FocusChrome.On : hover ? FocusChrome.HoverFill with { a = 0.2f } : FocusChrome.HoverFill);
        var shadow = c.TextShadow;
        if (on) c.TextShadow = default;
        c.Text(r.X + 9, ui.TextY(r, TextSize.Small), label, on ? FocusChrome.OnInk : Theme.Text, TextSize.Small);
        c.TextShadow = shadow;
        return ui.Clicked(r);
    }

    /// <summary>Two segments (Place · Erase, Grow · Mow): the chosen one near-white with dark ink.</summary>
    void Segmented(Rect r, string a, Icon ai, string b, Icon bi)
    {
        var c = ui.Canvas;
        c.RoundFill(r, 9, FocusChrome.HoverFill);
        float half = (r.W - 4) / 2;
        for (int i = 0; i < 2; i++)
        {
            var s = new Rect(r.X + 2 + i * half, r.Y + 2, half, r.H - 4);
            bool on = (i == 1) == BrushErase;
            string label = i == 0 ? a : b;
            ui.Place(i == 0 ? "brush mode a" : "brush mode b", s);
            if (s.Contains(ui.Input.Pointer)) ui.Over(s);
            if (on) c.RoundFill(s, 7, FocusChrome.On);
            var ink = on ? FocusChrome.OnInk : Theme.Text;
            float tw = 18 + MathF.Ceiling(c.Measure(label)), tx = s.X + MathF.Round((s.W - tw) / 2);
            Icons.Draw(c, i == 0 ? ai : bi, new Vector2(tx + 6, s.Center.Y), 13, ink);
            var shadow = c.TextShadow;
            if (on) c.TextShadow = default;
            c.Text(tx + 18, ui.TextY(s), label, ink);
            c.TextShadow = shadow;
            if (ui.Clicked(s)) BrushErase = i == 1;
        }
    }

    /// <summary>A slider (label above; a 4 px track, the filled part and a 12 px knob white; the value chip at the
    /// right). Drag anywhere on the track.</summary>
    float Slider(float x, float y, float w, string id, string label, float value, float min, float max, string chip, Action<float> set)
    {
        var c = ui.Canvas;
        c.Text(x, y, label, Theme.Text, TextSize.Small);
        y += c.LineHeight(TextSize.Small) + 4;
        float chipW = MathF.Max(66, MathF.Ceiling(c.Measure(chip, TextSize.Mono)) + 16);
        var track = new Rect(x, y, w - chipW - 10, 26);
        ui.Place(id, track);
        var input = ui.Input;
        if (track.Contains(input.Pointer)) ui.Over(track);
        if (input.Pressed && track.Contains(input.Pointer)) slidingField = id;
        if (slidingField == id)
        {
            if (input.Held || input.Pressed) set(min + Math.Clamp((input.Pointer.X - track.X) / track.W, 0, 1) * (max - min));
            else slidingField = null;
        }
        float t = Math.Clamp((value - min) / (max - min), 0, 1);
        float cy = track.Center.Y;
        c.RoundFill(new Rect(track.X, cy - 2, track.W, 4), 2, new Color(1, 1, 1, 0.25f));
        c.RoundFill(new Rect(track.X, cy - 2, track.W * t, 4), 2, Color.white);
        c.RoundFill(new Rect(track.X + track.W * t - 6, cy - 6, 12, 12), 6, Color.white);
        var cr = new Rect(track.Right + 10, y, chipW, 26);
        c.RoundFill(cr, 7, FocusChrome.HoverFill);
        c.Text(cr.Right - 8 - c.Measure(chip, TextSize.Mono), ui.TextY(cr, TextSize.Mono), chip, Theme.Text, TextSize.Mono);
        return y + 26 + 10;
    }
    Action<float> setRadius, setPower, setDensity;

    /// <summary>Falloff: a 216 × 36 curve (smoothstep from the hardness to the edge) with a knob at the hardness;
    /// drag it.</summary>
    float Falloff(float x, float y, float w)
    {
        var c = ui.Canvas;
        c.Text(x, y, "Falloff", Theme.Text, TextSize.Small);
        string value = FalloffChip();
        var r = new Rect(x, y + c.LineHeight(TextSize.Small) + 4, MathF.Min(216, w), 36);
        c.Text(r.Right - c.Measure(value, TextSize.Small), y, value, Theme.Text, TextSize.Small);
        y = r.Y;
        ui.Place("brush falloff", r);
        var input = ui.Input;
        if (r.Contains(input.Pointer)) ui.Over(r);
        if (input.Pressed && r.Contains(input.Pointer)) slidingField = "brush falloff";
        if (slidingField == "brush falloff")
        {
            if (input.Held || input.Pressed) BrushFalloff = MathF.Round(1 - Math.Clamp((input.Pointer.X - r.X) / r.W, 0, 1), 2);
            else slidingField = null;
        }
        float hard = 1 - BrushFalloff;
        c.RoundFill(r, 6, new Color(1, 1, 1, 0.08f));
        const int n = 36;
        Vector2 prev = default;
        for (int i = 0; i <= n; i++)
        {
            float u = i / (float)n;   // from the centre (left) to the edge (right)
            float v = u <= hard ? 1 : 1 - Smooth((u - hard) / MathF.Max(1e-3f, 1 - hard));
            var p = new Vector2(r.X + u * r.W, r.Bottom - 3 - v * (r.H - 6));
            // the fill under the curve, a column at a time
            if (i < n) c.Fill(new Rect(p.X, p.Y, r.W / n + 0.5f, r.Bottom - p.Y), new Color(1, 1, 1, 0.16f));
            if (i > 0) c.Line(prev, p, Color.white, 1.6f);
            prev = p;
        }
        c.RoundFill(new Rect(r.X + hard * r.W - 4, r.Y + 3 - 4, 8, 8), 4, Color.white);
        return y + 36 + 14;

        static float Smooth(float t) => t * t * (3 - 2 * t);
    }

    static Color SwatchOf(TerrainPaint p)
    {
        string hex = p.Color;
        if (hex is { Length: 7 } && hex[0] == '#' && int.TryParse(hex.AsSpan(1), NumberStyles.HexNumber, CultureInfo.InvariantCulture, out int rgb))
            return new Color(((rgb >> 16) & 255) / 255f, ((rgb >> 8) & 255) / 255f, (rgb & 255) / 255f, 1);
        return new Color(0.42f, 0.5f, 0.36f, 1);   // a picture: a ground green until thumbnails reach here
    }

    // the chips' words, made again only when the value changes
    string sizeChip, powerChip, densityChip, heightChip, subtitle, subtitleOf;
    float sizeOf = -1, powerOf = -1, densityOf = -1, heightOf = float.NaN;
    string falloffChip; float falloffOf = -1;
    string FalloffChip() { if (falloffOf != BrushFalloff) { falloffOf = BrushFalloff; falloffChip = BrushFalloff.ToString("0.00", CultureInfo.InvariantCulture); } return falloffChip; }
    string SizeChip() { if (sizeOf != BrushRadius) { sizeOf = BrushRadius; sizeChip = Lines.N(BrushRadius) + " m"; } return sizeChip; }
    string PowerChip() { if (powerOf != BrushStrength) { powerOf = BrushStrength; powerChip = BrushStrength.ToString("0.00", CultureInfo.InvariantCulture); } return powerChip; }
    string DensityChip() { if (densityOf != BrushDensity) { densityOf = BrushDensity; densityChip = Lines.N(BrushDensity); } return densityChip; }
    string HeightChip() { if (heightOf != BrushHeight) { heightOf = BrushHeight; heightChip = Lines.N(BrushHeight) + " m"; } return heightChip; }
    string BrushSubtitle() { if (subtitleOf != Brush) { subtitleOf = Brush; subtitle = "Terrain brush · " + brushKind.Hint; } return subtitle; }
}
