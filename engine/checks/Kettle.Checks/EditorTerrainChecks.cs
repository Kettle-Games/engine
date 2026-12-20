using System.Numerics;
using Kettle.Kernel;
using Kettle.Physics;
using Kettle.Render;
using Kettle.Shells;
using Kettle.Shells.Studio;
using Kettle.Terrain;

namespace Kettle.Checks;

/// <summary>The terrain brushes in the tool pill (EditorLook "From this game: Sculpt terrain, Paint"): offered in Tools in
/// the pill, a ring on the ground, a drag is one stroke and one History entry (with Live edit off, the running game's
/// only), its options above the pill while it's in use, 0 B a frame while drawing.</summary>
static partial class EditorChecks
{
    [Check("editor-terrain-brush", Order = 82)]
    static void TerrainBrushShell()
    {
        if (!PhysicsModule.Available) throw new SkipCheck("no Jolt here");
        string dir = Paths.Scratch("editor-terrain-brush");
        KernelChecks.CopyMeadow(dir);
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
        var bridge = new LiveBridge(k, r);
        var live = bridge.Start();
        r.Paused = true;
        Expect.That(k.Run("create Ground with Transform localPosition=(-32, 0, -32) Terrain data=\"ground.terrain.json\"", Who.Check).Ok, "a terrain");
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
            var c = CanvasAt(1, out _);
            var studio = new StudioShell(k) { Panels = PanelMode.Focus };
            var d = new Driver(studio, c);
            var rest = new ShellInput { Pointer = new(-1, -1), Dt = 1 / 60f };
            void Run(int frames) { for (int i = 0; i < frames; i++) studio.Frame(rest, c, null); }
            Run(10);
            studio.Camera.Pivot = new Vector3(0, 2, 0); studio.Camera.Distance = 60; studio.Camera.Pitch = 55; studio.Camera.Yaw = 0;
            Run(10);

            // offered, off until asked for (a game's tools); then in the pill
            Expect.That(studio.Tools.All.Any(t => t.Id == "sculpt" && t.Group == PillTools.Group.Game && !t.On) && studio.Find("tool sculpt") == null,
                "Sculpt terrain is in Tools in the pill (From this game), not in the pill until switched on");
            studio.Tools.Toggle("sculpt"); studio.Tools.Toggle("paint");
            Run(5);
            var sculptAt = studio.Find("tool sculpt") ?? throw new CheckFailed("no Sculpt terrain in the pill once switched on");
            d.Click(sculptAt.Center); Run(5);
            Expect.That(studio.Brush == "sculpt" && studio.Find("brush raise") is { } raiseAt && raiseAt.Bottom < sculptAt.Y,
                $"Sculpt terrain is the tool; its options (Raise…) above the pill ({studio.Brush})");
            Expect.That(studio.Find("brush smooth") != null && studio.Find("brush larger") != null, "Smooth and the size are there");

            // a drag over the terrain: one stroke, raised under it, one entry
            var mid = studio.ViewRect.Center;
            var under = SceneCamera.Surface(studio.Camera.Ray(mid).from, studio.Camera.Ray(mid).dir) ?? throw new CheckFailed("the view's middle isn't on the terrain");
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
            Expect.Equal(0L, least, "bytes allocated by 10 frames of a stroke (the shell's whole frame)");
            Expect.That(studio.Camera.Pivot == new Vector3(0, 2, 0), "drawing doesn't move the camera or pick");

            // the size from the bar
            float size = studio.BrushRadius;
            d.Click(studio.Find("brush larger")!.Value.Center); Run(2);
            Expect.That(studio.BrushRadius > size, $"+ makes the brush larger ({size} → {studio.BrushRadius})");

            // Live edit off: the running game only, no entry
            studio.LiveEdit = false; Run(2);
            {
                undo = k.History.UndoStack.Count; lines = Lines();
                float h0 = H(under.X, under.Z);
                studio.Frame(rest with { Pointer = mid, Pressed = true, Held = true }, c, null);
                for (int i = 0; i < 8; i++) studio.Frame(rest with { Pointer = mid, Held = true }, c, null);
                studio.Frame(rest with { Pointer = mid, Released = true }, c, null);
                Expect.That(H(under.X, under.Z) > h0 && k.History.UndoStack.Count == undo && Lines() == lines,
                    "with Live edit off the stroke changes the running game only (no entry, the file as it was)");
                studio.LiveEdit = true; Run(2);
            }

            // Paint: the terrain's paint layers as its options
            d.Click(studio.Find("tool paint")!.Value.Center); Run(3);
            Expect.That(studio.Brush == "paint" && studio.Find("brush paint Grass") != null && studio.Find("brush paint Mud") != null && studio.BrushPaint == "Mud",
                $"Paint: a button per paint layer, the second (not the base) chosen ({studio.BrushPaint})");
            undo = k.History.UndoStack.Count;
            d.Drag(30, 0, 'l'); Run(2);
            Expect.Equal(undo + 1, k.History.UndoStack.Count, "a paint stroke is one entry");

            // Move puts the brush down; Esc does too
            d.Click(studio.Find("tool move")!.Value.Center); Run(2);
            Expect.That(studio.Brush == null && studio.Find("brush bar") == null, "Move puts the brush down, its options go");
            Note.Add($"stroke frames {least} B");
        }
        finally { SceneCamera.Surface = oldSurface; }
    }
}
