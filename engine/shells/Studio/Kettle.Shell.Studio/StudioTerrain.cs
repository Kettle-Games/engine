using System.Globalization;
using System.Numerics;
using Kettle.Kernel;
using Kettle.UI;
using Kettle.Terrain;

namespace Kettle.Shells.Studio;

using Rect = Kettle.UI.Rect;

/// <summary>Terrain brushes (EditorLook: "the brush size shows while sculpting"): the pill's Sculpt terrain and Paint
/// tools. While one is the active tool a ring follows the ground under the pointer; dragging paints a stroke through
/// the kernel's <c>k.Terrain</c> (Begin, a Dab a frame, End: one History entry; with Live edit off while running, the
/// running game only). Its options sit above the tool pill while it's in use: the brush, its size and strength.
/// Shift inverts Raise and Lower; Esc throws a stroke away, then puts the brush down.</summary>
public sealed partial class StudioShell
{
    /// <summary>The pill's tools from this game (Tools in the pill, off until switched on).</summary>
    public static readonly (string id, string name, Icon icon)[] GameTools = { ("sculpt", "Sculpt terrain", Icon.Terrain), ("paint", "Paint", Icon.Paint) };

    /// <summary>The terrain tool in use ("sculpt" or "paint"), or null.</summary>
    public string Brush { get; private set; }
    public TerrainTool BrushTool { get; set; } = TerrainTool.Raise;
    public float BrushRadius { get; set; } = 8;
    public float BrushStrength { get; set; } = 0.5f;
    public float BrushFalloff { get; set; } = 0.5f;
    /// <summary>The paint layer Paint lays down.</summary>
    public string BrushPaint { get; set; }

    static readonly (string label, TerrainTool tool)[] SculptTools =
        { ("Raise", TerrainTool.Raise), ("Lower", TerrainTool.Lower), ("Smooth", TerrainTool.Smooth), ("Flatten", TerrainTool.Flatten) };
    static readonly string[] SculptIds = { "brush raise", "brush lower", "brush smooth", "brush flatten" };

    TerrainBrush.Target brushOn;
    object brushScene;
    readonly List<string> paintLayers = new();
    readonly List<string> paintIds = new();
    string brushSize, brushPower;
    float brushSizeFor = -1, brushPowerFor = -1;
    Vector3? brushAt;
    float lastDabX, lastDabZ;

    /// <summary>The pill's Sculpt terrain or Paint clicked: that brush, or back to the transform tools.</summary>
    void UseBrush(string tool)
    {
        if (k.Terrain.Drawing) k.Terrain.Cancel();
        Brush = Brush == tool ? null : tool;
        if (Brush == null) return;
        FindTerrain();
        if (brushOn == null) { chrome.Toasts.Say("This scene has no terrain to " + (tool == "sculpt" ? "sculpt" : "paint")); Brush = null; return; }
        if (tool == "paint")
        {
            BrushTool = TerrainTool.Paint;
            if (BrushPaint == null || !paintLayers.Contains(BrushPaint)) BrushPaint = paintLayers.Count > 1 ? paintLayers[1] : paintLayers.FirstOrDefault();
            if (BrushPaint == null) { chrome.Toasts.Say(brushOn.Name + " has no paint layers yet"); Brush = null; }
        }
        else if (BrushTool is not (TerrainTool.Raise or TerrainTool.Lower or TerrainTool.Smooth or TerrainTool.Flatten)) BrushTool = TerrainTool.Raise;
    }

    /// <summary>The scene's terrain (its first object with a Terrain) and its paint layers; once per scene.</summary>
    void FindTerrain()
    {
        if (ReferenceEquals(brushScene, k.ActiveScene) && brushOn != null) return;
        brushScene = k.ActiveScene;
        brushOn = null;
        paintLayers.Clear(); paintIds.Clear();
        if (k.ActiveScene == null) return;
        foreach (var o in k.Scene.Objects)
        {
            if (o.GetComponent("Terrain") == null) continue;
            try { brushOn = k.Terrain.Find("#" + o.Id); } catch (CommandError) { continue; }
            break;
        }
        if (brushOn == null) return;
        try
        {
            var file = TerrainFile.Parse(System.IO.File.ReadAllText(k.Workspace.Abs(brushOn.Path)), brushOn.Path);
            foreach (var p in file.Paint) if (!string.IsNullOrEmpty(p.Name)) { paintLayers.Add(p.Name); paintIds.Add("brush paint " + p.Name); }
        }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException or CommandError) { Log.Warn($"terrain brush: {brushOn.Path}: {e.Message}"); }
    }

    /// <summary>The ground under a screen point: the terrain's (the host's surface), else none.</summary>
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
        if (k.Terrain.Drawing && !input.Held) { try { k.Terrain.End(); } catch (CommandError e) { Commands.LastRefusal(e.Message); } }
    }

    /// <summary>The brush in the view: the ring, and a stroke while the button is held. True when it took the pointer
    /// (no picking or handles meanwhile).</summary>
    bool BrushInput(in ShellInput input, bool overView)
    {
        if (Brush == null) return false;
        if (!ReferenceEquals(brushScene, k.ActiveScene)) { UseBrush(Brush); return false; }
        if (input.Key(ShellKeys.Escape)) { if (k.Terrain.Drawing) k.Terrain.Cancel(); else Brush = null; return true; }
        if (!overView) brushAt = null;
        if (input.Pressed && brushAt is { } start)
        {
            var tool = BrushTool;
            if (input.Is(ViewKeys.Shift) && tool is TerrainTool.Raise or TerrainTool.Lower) tool = tool == TerrainTool.Raise ? TerrainTool.Lower : TerrainTool.Raise;
            var stroke = new TerrainStroke
            {
                Tool = tool, Radius = BrushRadius, Strength = BrushStrength, Hardness = 1 - BrushFalloff,
                Target = tool == TerrainTool.Flatten ? float.NaN : 0, Paint = tool == TerrainTool.Paint ? BrushPaint : null,
            };
            try
            {
                k.Terrain.Begin(brushOn, stroke, Who.Mouse, forNowOnly: Running && !LiveEdit);
                k.Terrain.Dab(start.X, start.Z);
                lastDabX = start.X; lastDabZ = start.Z;
            }
            catch (CommandError e) { Commands.LastRefusal(e.Message); }
        }
        else if (k.Terrain.Drawing && input.Held && brushAt is { } p)
        {
            // a dab every quarter of the brush along the drag (and one a frame held still: strength builds up)
            float dx = p.X - lastDabX, dz = p.Z - lastDabZ, step = MathF.Max(0.25f, BrushRadius * 0.25f);
            float dist = MathF.Sqrt(dx * dx + dz * dz);
            int n = Math.Clamp((int)(dist / step), 1, 32);
            for (int i = 1; i <= n; i++) k.Terrain.Dab(lastDabX + dx * i / n, lastDabZ + dz * i / n);
            lastDabX = p.X; lastDabZ = p.Z;
        }
        if (k.Terrain.Drawing && (input.Released || !input.Held))
        {
            try { k.Terrain.End(); }
            catch (CommandError e) { Commands.LastRefusal(e.Message); }
        }
        return true;
    }

    /// <summary>The ground under the pointer and the ring there, drawn with the gizmos (under the panels and the pill).</summary>
    void BrushRing(in ShellInput input)
    {
        brushAt = Brush != null && view.Contains(input.Pointer) ? BrushGround(input.Pointer) : null;
        if (brushAt is { } at) Ring(at);
    }

    /// <summary>The brush's ring on the ground: each point dropped onto the terrain, the falloff's inner ring fainter.</summary>
    void Ring(Vector3 at)
    {
        var c = ui.Canvas;
        Circle(at, BrushRadius, Theme.Accent, 2);
        if (BrushFalloff > 0.05f) Circle(at, BrushRadius * (1 - BrushFalloff), Theme.Text with { a = 0.5f }, 1);
        if (Camera.ScreenOf(at) is { } s)
        {
            c.RoundFill(new Rect(s.X - 2, s.Y - 2, 4, 4), 2, Theme.Text);
            // the keys, beside the pointer (EditorLook: "the keys show near the cursor while a tool runs")
            string keys = BrushTool is TerrainTool.Raise or TerrainTool.Lower ? "Shift inverts · Esc" : "Esc";
            c.Text(s.X + 14, s.Y + 10, keys, Theme.Text, TextSize.Small);
        }

        void Circle(Vector3 centre, float r, Color colour, float width)
        {
            const int n = 40;
            Vector2? prev = null;
            for (int i = 0; i <= n; i++)
            {
                float a = i * MathF.Tau / n;
                var p = centre + new Vector3(MathF.Cos(a) * r, 0, MathF.Sin(a) * r);
                if (SceneCamera.Surface?.Invoke(new Vector3(p.X, p.Y + 500, p.Z), -Vector3.UnitY) is { } ground) p = ground;
                var s = Camera.ScreenOf(p + new Vector3(0, 0.05f, 0));
                if (prev is { } a0 && s is { } a1) c.Line(a0, a1, colour, width);
                prev = s;
            }
        }
    }

    /// <summary>The brush's options above the tool pill, while it's in use: what it does, its size and strength.</summary>
    void BrushBar(Rect pill)
    {
        if (Brush == null) return;
        var c = ui.Canvas;
        if (brushSizeFor != BrushRadius) { brushSizeFor = BrushRadius; brushSize = "Size " + BrushRadius.ToString("0.#", CultureInfo.InvariantCulture) + " m"; }
        if (brushPowerFor != BrushStrength) { brushPowerFor = BrushStrength; brushPower = "Strength " + MathF.Round(BrushStrength * 100).ToString(CultureInfo.InvariantCulture) + "%"; }
        // the brushes: sculpt's four, or a paint layer each (up to six)
        int count = Brush == "sculpt" ? SculptTools.Length : Math.Min(6, paintLayers.Count);
        float w = 16, h = 30;
        for (int i = 0; i < count; i++) w += c.Measure(Brush == "sculpt" ? SculptTools[i].label : paintLayers[i]) + 22 + 4;
        float sizeW = c.Measure(brushSize) + 22, powerW = c.Measure(brushPower) + 22;
        w += 14 + 24 + sizeW + 24 + 10 + 24 + powerW + 24;
        var bar = new Rect(MathF.Round(pill.Center.X - w / 2), pill.Y - h - 18, w, h + 10);
        ui.Panel(bar, 14);
        ui.Place("brush bar", bar);
        float x = bar.X + 8, y = bar.Y + 5;
        for (int i = 0; i < count; i++)
        {
            string label = Brush == "sculpt" ? SculptTools[i].label : paintLayers[i];
            float bw = c.Measure(label) + 22;
            bool on = Brush == "sculpt" ? BrushTool == SculptTools[i].tool : BrushPaint == paintLayers[i];
            if (ui.Button(new Rect(x, y, bw, h), label, active: on, id: Brush == "sculpt" ? SculptIds[i] : paintIds[i]))
            {
                if (Brush == "sculpt") BrushTool = SculptTools[i].tool; else BrushPaint = paintLayers[i];
            }
            x += bw + 4;
        }
        x += 10;
        c.Fill(new Rect(x, y + 6, 1, h - 12), FocusChrome.Separator);
        x += 4;
        if (ui.Button(new Rect(x, y, 24, h), "-", id: "brush smaller")) BrushRadius = MathF.Max(1, MathF.Round(BrushRadius / 1.25f, 1));
        x += 24;
        c.Text(x + 11, ui.TextY(new Rect(x, y, sizeW, h)), brushSize, Theme.Text);
        x += sizeW;
        if (ui.Button(new Rect(x, y, 24, h), "+", id: "brush larger")) BrushRadius = MathF.Min(200, MathF.Round(BrushRadius * 1.25f, 1));
        x += 34;
        if (ui.Button(new Rect(x, y, 24, h), "-", id: "brush weaker")) BrushStrength = MathF.Max(0.05f, MathF.Round(BrushStrength - 0.1f, 2));
        x += 24;
        c.Text(x + 11, ui.TextY(new Rect(x, y, powerW, h)), brushPower, Theme.Text);
        x += powerW;
        if (ui.Button(new Rect(x, y, 24, h), "+", id: "brush stronger")) BrushStrength = MathF.Min(1, MathF.Round(BrushStrength + 0.1f, 2));
    }
}
