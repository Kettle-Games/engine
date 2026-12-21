using System.Numerics;
using Kettle.Kernel;
using Kettle.Physics;
using Kettle.Render;
using Kettle.Shells;
using Kettle.Shells.Studio;
using Kettle.Terrain;

namespace Kettle.Checks;

using Rect = Kettle.UI.Rect;

/// <summary>The terrain brushes (EditorSpec 4.15): Terrain in the tool pill while the scene has a terrain, its brushes
/// in the pill's second row and More behind the ▾, the brush in the inspector, a drag one stroke and one History entry
/// (with Live edit off, the running game's only), 0 B a frame while drawing.</summary>
static partial class EditorChecks
{
    [Check("editor-terrain-brush", Order = 82)]
    static void TerrainBrushShell()
    {
        if (!PhysicsModule.Available) throw new SkipCheck("no Jolt here");
        string dir = Paths.Scratch("editor-terrain-brush");
        KernelChecks.CopyMeadow(dir);
        // the project names its prop field (kettle.project.json "scatter"): the scatter brush's props are its kinds
        string projectFile = Path.Combine(dir, "kettle.project.json");
        var projectJson = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(projectFile))!;
        projectJson["scatter"] = System.Text.Json.Nodes.JsonNode.Parse("""{"type": "BrushProps"}""");
        File.WriteAllText(projectFile, projectJson.ToJsonString());
        var data = new TerrainData { Resolution = 65, Size = new Vector3(64, 16, 64), BaseHeight = 2 };
        data.Paint.Add(new TerrainPaint { Name = "Grass", Diffuse = "ground.png", TileSize = new Vector2(64, 64) });
        var green = new byte[64 * 64 * 4];
        for (int i = 0; i < green.Length; i += 4) { green[i] = 60; green[i + 1] = 140; green[i + 2] = 50; green[i + 3] = 255; }
        Kettle.Platform.GpuDevice.WritePng(Path.Combine(dir, "ground.png"), green, 64, 64);
        data.Paint.Add(new TerrainPaint { Name = "Mud", Color = "#4d331a" });
        data.Save(Path.Combine(dir, "ground.terrain.json"));
        string file = Path.Combine(dir, "ground.terrain.json");
        int Lines() => File.ReadAllLines(file).Count(l => l.TrimStart().StartsWith("{\"tool\"", StringComparison.Ordinal));

        using var k = Kernel.Kernel.Open(dir);
        var r = new Runtime { Deterministic = true, Editing = true };
        r.ReadFile = path => File.Exists(Path.Combine(dir, path)) ? File.ReadAllBytes(Path.Combine(dir, path)) : null;
        RenderModule.Register(r.Types);
        PhysicsModule.Register(r);
        TerrainModule.Register(r, dir);
        r.Types.Register<BrushProps>();
        var bridge = new LiveBridge(k, r);
        var live = bridge.Start();
        r.Paused = true;
        var c = CanvasAt(1, out _);
        var studio = new StudioShell(k) { Panels = PanelMode.Focus, SaveEditsByDefault = true };
        var d = new Driver(studio, c);
        var rest = new ShellInput { Pointer = new(-1, -1), Dt = 1 / 60f };
        void Run(int frames) { for (int i = 0; i < frames; i++) studio.Frame(rest, c, null); }
        Rect At(string id) => studio.Find(id) ?? throw new CheckFailed($"no \"{id}\" on screen");
        void Click(string id) { d.Click(At(id).Center); Run(3); }
        Run(10);
        Expect.That(studio.Find("tool terrain") == null, "no Terrain in the pill while the scene has no terrain");

        Expect.That(k.Run("create Ground with Transform localPosition=(-32, 0, -32) Terrain data=\"ground.terrain.json\"", Who.Check).Ok, "a terrain");
        Expect.That(k.Run("create Props with BrushProps kinds=[{\"name\": \"bush\"}, {\"name\": \"tree\"}]", Who.Check).Ok, "a prop field");
        var terrain = live.Find("Ground").GetComponent<Kettle.Terrain.Terrain>();
        float H(float x, float z) => terrain.SampleHeight(new Vector3(x, 0, z));

        // the ground under the pointer: the running terrain's (the editor host gives the shell its TerrainGround)
        var oldSurface = SceneCamera.Surface;
        SceneCamera.Surface = (from, dir) =>
        {
            for (float t = 0; t < 400; t += 0.5f) { var p = from + dir * t; if (p.Y <= H(p.X, p.Z)) return p with { Y = H(p.X, p.Z) }; }
            return null;
        };
        try
        {
            Run(5);
            studio.Camera.Pivot = new Vector3(0, 2, 0); studio.Camera.Distance = 60; studio.Camera.Pitch = 55; studio.Camera.Yaw = 0;
            Run(5);

            // Terrain in the pill after the transform tools; picked, its brushes take the pill's second row
            var terrainAt = At("tool terrain");
            Expect.That(terrainAt.X > At("tool scale").Right + 6 && terrainAt.W > 60, $"Terrain (with its word) after Scale, past a rule ({terrainAt})");
            Click("tool terrain");
            var raiseAt = At("brush raise"); terrainAt = At("tool terrain");
            Expect.That(studio.Brush == "raise" && raiseAt.Y >= terrainAt.Bottom && At("brush grass").X > At("brush more").Right,
                $"Terrain is the tool (Raise); its brushes in the row under it, Paint · Scatter · Grass past the ▾ ({studio.Brush})");
            Expect.That(studio.Find("brush size") is { } sizeAt && sizeAt.X > screenMid(), "the inspector shows the brush (Size)");
            float screenMid() => studio.ViewRect.Center.X;

            // a drag over the terrain: one stroke, raised under it, one entry, in Landform
            var mid = studio.ViewRect.Center;
            var ray = studio.Camera.Ray(mid);
            var under = SceneCamera.Surface(ray.from, ray.dir) ?? throw new CheckFailed("the view's middle isn't on the terrain");
            float before = H(under.X, under.Z);
            int undo = k.History.UndoStack.Count, lines = Lines();
            studio.Frame(rest with { Pointer = mid }, c, null);
            studio.Frame(rest with { Pointer = mid, Pressed = true, Held = true }, c, null);
            Expect.That(k.Terrain.Drawing, "pressing on the terrain starts a stroke");
            for (int i = 0; i < 10; i++) studio.Frame(rest with { Pointer = mid + new Vector2(i * 4, 0), Held = true }, c, null);
            long least = long.MaxValue;
            for (int round = 0; round < 3; round++)
            {
                long b0 = GC.GetAllocatedBytesForCurrentThread();
                for (int i = 0; i < 10; i++) studio.Frame(rest with { Pointer = mid + new Vector2(40 - i * 4, 2), Held = true }, c, null);
                least = Math.Min(least, GC.GetAllocatedBytesForCurrentThread() - b0);
            }
            Expect.That(H(under.X, under.Z) > before + 0.05f, $"the ground rises while the stroke is drawn ({before:F2} → {H(under.X, under.Z):F2})");
            studio.Frame(rest with { Pointer = mid, Released = true }, c, null);
            Expect.That(!k.Terrain.Drawing && k.History.UndoStack.Count == undo + 1 && Lines() == lines + 1,
                $"letting go: one History entry ({k.History.UndoStack.Count - undo}), one stroke in the file ({Lines() - lines})");
            Expect.That(File.ReadAllText(file).Contains("\"Landform\""), "sculpting goes into the Landform layer");
            string said = Toasts.Describe(k, k.History.UndoStack[^1]);
            Expect.Equal("Terrain · Raise", said, "the stroke's toast and History words");
            Expect.Equal(0L, least, "bytes allocated by 10 frames of a stroke (the shell's whole frame, ring, label and inspector)");
            Expect.That(studio.Camera.Pivot == new Vector3(0, 2, 0), "drawing doesn't move the camera or pick");
            Run(3);
            Expect.That(studio.Find("brush into Landform") != null, "Strokes go into: Landform, listed once it has a stroke");

            // + New layer: the next stroke goes into it
            Click("brush new layer");
            Expect.That(studio.Find("brush into new") != null, "+ makes a new layer, chosen, with no strokes yet");
            studio.Frame(rest with { Pointer = mid, Pressed = true, Held = true }, c, null);
            studio.Frame(rest with { Pointer = mid, Released = true }, c, null);
            Run(2);
            Expect.That(File.ReadAllText(file).Contains("\"New layer\"") && studio.Find("brush into New layer") != null, "the next stroke goes into New layer");

            // the size: ] and the slider
            float size = studio.BrushRadius;
            studio.Frame(rest with { Down = ViewKeys.BracketRight, Hit = ViewKeys.BracketRight }, c, null); Run(2);
            Expect.That(studio.BrushRadius > size, $"] makes the brush larger ({size} → {studio.BrushRadius})");
            var track = At("brush size");
            d.Click(new Vector2(track.X + track.W * 0.25f, track.Center.Y)); Run(2);
            Expect.That(MathF.Abs(studio.BrushRadius - (0.5f + 0.25f * 99.5f)) < 1, $"a click a quarter along Size sets a quarter of it ({studio.BrushRadius})");

            // the run not saving edits: the running game only, no entry
            studio.SaveEditsByDefault = false; Run(2);
            undo = k.History.UndoStack.Count; lines = Lines();
            float h0 = H(under.X, under.Z);
            studio.Frame(rest with { Pointer = mid, Pressed = true, Held = true }, c, null);
            for (int i = 0; i < 8; i++) studio.Frame(rest with { Pointer = mid, Held = true }, c, null);
            studio.Frame(rest with { Pointer = mid, Released = true }, c, null);
            Expect.That(H(under.X, under.Z) > h0 && k.History.UndoStack.Count == undo && Lines() == lines,
                "not saving play mode edits, the stroke changes the running game only (no entry, the file as it was)");
            studio.SaveEditsByDefault = true; Run(2);

            // More sculpt brushes: the one picked takes the last sculpt slot
            Click("brush more");
            Expect.That(studio.BrushMoreOpen && At("brush more menu").Bottom < At("brush raise").Y, "▾ opens More sculpt brushes above the pill");
            Click("brush terrace");
            Expect.That(studio.Brush == "terrace" && studio.SculptSlot == "terrace" && !studio.BrushMoreOpen && studio.Find("brush set-height") == null && studio.Find("brush terrace") != null,
                "Terrace picked: the tool, in the pill's last sculpt slot (Set height gives way)");

            // Paint: the ground layers as swatches, the second chosen
            Click("brush paint");
            Expect.That(studio.Brush == "paint" && studio.Find("brush layer Grass") != null && studio.Find("brush layer Mud") != null && studio.BrushPaint == "Mud",
                $"Paint: a swatch per ground layer, the second (not the base) chosen ({studio.BrushPaint})");
            undo = k.History.UndoStack.Count;
            d.Drag(30, 0, 'l'); Run(2);
            Expect.Equal(undo + 1, k.History.UndoStack.Count, "a paint stroke is one entry");

            // Scatter: Place · Erase and the props
            Click("brush scatter");
            Expect.That(studio.Find("brush mode b") != null && studio.Find("brush prop bush") != null && studio.BrushProp == "bush", "Scatter: Place · Erase, a tile per prop");

            // Set height: Pick takes the height under a click
            studio.UseBrush("set-height"); Run(2);
            Click("brush pick");
            studio.Frame(rest with { Pointer = mid }, c, null);
            studio.Frame(rest with { Pointer = mid, Pressed = true, Held = true }, c, null);
            studio.Frame(rest with { Pointer = mid, Released = true }, c, null);
            var hit = SceneCamera.Surface(ray.from, ray.dir) ?? under;   // the raised ground meets the ray sooner now
            Expect.That(MathF.Abs(studio.BrushHeight - hit.Y) < 0.2f && !k.Terrain.Drawing,
                $"Pick: the height under the click ({studio.BrushHeight:F2}, the ground {hit.Y:F2}), no stroke");

            // Alt-click picks too (Alt is the camera's for drags)
            studio.BrushHeight = 0;
            studio.Frame(rest with { Pointer = mid, Down = ViewKeys.Alt }, c, null);
            studio.Frame(rest with { Pointer = mid, Down = ViewKeys.Alt, Pressed = true, Held = true }, c, null);
            studio.Frame(rest with { Pointer = mid, Down = ViewKeys.Alt, Released = true }, c, null);
            Expect.That(MathF.Abs(studio.BrushHeight - hit.Y) < 0.2f, $"Alt-click picks the height ({studio.BrushHeight:F2})");

            // the brush wheel: hold Tab, point at a brush, let go — no stroke while it is open
            undo = k.History.UndoStack.Count;
            studio.Frame(rest with { Pointer = mid, Down = ViewKeys.Tab }, c, null);
            var wheel = At("brush wheel");
            var lowerCell = new System.Numerics.Vector2(wheel.Center.X + 66, wheel.Center.Y - 114);   // 30° clockwise of the top
            studio.Frame(rest with { Pointer = lowerCell, Down = ViewKeys.Tab, Pressed = true, Held = true }, c, null);
            studio.Frame(rest with { Pointer = lowerCell, Down = ViewKeys.Tab, Released = true }, c, null);
            Expect.That(studio.BrushWheelOpen && studio.Brush == "set-height" && !k.Terrain.Drawing, "Tab opens the brush wheel; a click inside it paints nothing");
            studio.Frame(rest with { Pointer = lowerCell }, c, null);
            Expect.That(!studio.BrushWheelOpen && studio.Brush == "lower" && k.History.UndoStack.Count == undo,
                $"letting go of Tab over Lower picks it ({studio.Brush}), no stroke");

            // Move puts the brush down; T takes it up again
            Click("tool move");
            Expect.That(studio.Brush == null && studio.Find("brush raise") == null && studio.Find("brush size") == null, "Move puts the brush down: the row and the brush's inspector go");
            d.Tap(ViewKeys.T);
            Expect.Equal("lower", studio.Brush, "T takes the last brush up again");
            Note.Add($"stroke frames {least} B");
        }
        finally { SceneCamera.Surface = oldSurface; }
    }
}
