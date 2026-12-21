using System.Numerics;
using Kettle.Kernel;
using Kettle.Render;
using Kettle.Terrain;

namespace Kettle.Checks;

/// <summary>
/// Terrain edit layers you change later, their strokes kept: hide and show, fade (opacity), reorder, rename, delete a
/// layer; take a stroke out, move it to another layer, re-weight it. Each is one kernel command and one History entry
/// that undoes; the running terrain follows; undone, the file is byte for byte as it was.
/// </summary>
static class TerrainLayerChecks
{
    static string Ok(Kernel.Kernel k, string line)
    {
        var a = k.Run(line, Who.Check);
        Expect.That(a.Ok, $"`{line}` was refused: {a.Text}");
        return a.Text;
    }

    [Check("terrain-layers", Order = 81)]
    static void Layers()
    {
        string dir = Paths.Scratch("terrain-layers");
        KernelChecks.CopyMeadow(dir);
        var data = new TerrainData { Resolution = 65, Size = new Vector3(64, 16, 64), BaseHeight = 2 };
        data.Save(Path.Combine(dir, "ground.terrain.json"));
        using var k = Kernel.Kernel.Open(dir);
        var r = new Runtime { Deterministic = true, Editing = true };
        r.ReadFile = path => File.Exists(Path.Combine(dir, path)) ? File.ReadAllBytes(Path.Combine(dir, path)) : null;
        RenderModule.Register(r.Types);
        TerrainModule.Register(r, dir);
        var live = new LiveBridge(k, r).Start();
        Ok(k, "create Ground with Transform localPosition=(-32, 0, -32) Terrain data=\"ground.terrain.json\" collide=false");
        var terrain = live.Find("Ground").GetComponent<Kettle.Terrain.Terrain>();
        string file = Path.Combine(dir, "ground.terrain.json");
        float H() => terrain.SampleHeight(new Vector3(0, 0, 0));
        void At(float want, string what) { r.Step(); Expect.That(MathF.Abs(H() - want) < 0.02f, $"{what}: the ground at the centre is {want} m ({H():F2})"); }
        string start = File.ReadAllText(file);
        int entries = k.History.UndoStack.Count;

        // two layers: a hill, then a level pad cut into it (later layers apply over earlier ones)
        Ok(k, "terrain raise Ground at (0, 0) radius 10 strength 2 falloff 0.5 in \"Hills\"");
        Ok(k, "terrain set Ground at (0, 0) radius 3 height 2.5 falloff 0 in \"Pad\"");
        At(2.5f, "the pad over the hill");
        string list = Ok(k, "terrain layers Ground");
        Expect.That(list.Contains("0 \"Hills\", opacity 1: 0 raise") && list.Contains("1 \"Pad\", opacity 1: 0 set"), "the layers listed in order with their strokes: " + list);

        // hide and show: the strokes stay in the file
        Ok(k, "terrain layer Ground \"Pad\" hide");
        At(4, "the pad hidden, the hill alone");
        Expect.That(File.ReadAllText(file).Contains("\"visible\": false") && File.ReadAllText(file).Contains("\"tool\": \"Set\""), "hidden in the file, its stroke kept");
        Ok(k, "terrain layer Ground \"Pad\" show");
        At(2.5f, "shown again");

        // reorder: the pad first, then the hill raised over it
        Ok(k, "terrain layer Ground \"Pad\" move 0");
        At(4.5f, "the pad moved under the hill (2.5 + 2)");
        Expect.That(Ok(k, "terrain layers Ground").Contains("0 \"Pad\""), "the pad is listed first");
        // fade: the hill at half
        Ok(k, "terrain layer Ground \"Hills\" opacity 0.5");
        At(3.5f, "the hill at half opacity (2.5 + 1)");
        // rename keeps the strokes
        Ok(k, "terrain layer Ground \"Hills\" rename \"Rise\"");
        Expect.That(Ok(k, "terrain layers Ground").Contains("\"Rise\", opacity 0.5: 0 raise"), "renamed, the stroke kept");
        // a stroke re-weighted, then moved to another layer (made for it)
        Ok(k, "terrain stroke Ground \"Rise\" 0 strength 4");
        At(4.5f, "the hill's stroke at 4 m, half opacity (2.5 + 2)");
        Ok(k, "terrain stroke Ground \"Pad\" 0 to \"Top\"");
        At(2.5f, "the pad's stroke moved to a new last layer: it applies last again");
        // delete a layer, a stroke
        Ok(k, "terrain layer Ground \"Rise\" delete");
        At(2.5f, "the hill's layer deleted (the pad's set alone)");
        Ok(k, "terrain stroke Ground \"Top\" 0 delete");
        At(2, "the pad's stroke taken out: the base");
        Ok(k, "terrain layer Ground \"Empty\" add");
        Expect.That(Ok(k, "terrain layers Ground").Contains("\"Empty\", opacity 1: no strokes"), "an empty layer added");
        Expect.That(!k.Run("terrain layer Ground \"Nope\" hide", Who.Check).Ok, "a layer that isn't there is refused");
        Expect.That(!k.Run("terrain layer Ground \"Pad\" rename \"Empty\"", Who.Check).Ok, "a name taken is refused");

        // each was one entry; undone, the ground and the file are as before
        int made = k.History.UndoStack.Count - entries;
        Expect.Equal(12, made, "twelve History entries (two strokes, ten edits)");
        for (int i = 0; i < 10; i++) Ok(k, "undo");
        At(2.5f, "the edits undone: the two layers as drawn");
        Ok(k, "redo"); Ok(k, "redo"); Ok(k, "redo");
        At(4.5f, "redone: hidden, shown, the pad under the hill again");
        for (int i = 0; i < 5; i++) Ok(k, "undo");
        At(2, "all undone");
        Expect.Equal(start, File.ReadAllText(file), "the file byte for byte as it was");
        Note.Add("hide, show, reorder, opacity, rename, delete and add a layer; take out, move and re-weight a stroke: 12 entries, the running ground follows each, undone the file is as it was");
    }

    /// <summary>The first generator: a road along a curve, graded, level across, blended into the ground over its
    /// shoulders and painted, in a layer of its own (one entry; hide it and the ground is as it was).</summary>
    [Check("terrain-road", Order = 81)]
    static void Road()
    {
        string dir = Paths.Scratch("terrain-road");
        KernelChecks.CopyMeadow(dir);
        new TerrainData { Resolution = 129, Size = new Vector3(128, 32, 128), BaseHeight = 2 }.Save(Path.Combine(dir, "ground.terrain.json"));
        using var k = Kernel.Kernel.Open(dir);
        var r = new Runtime { Deterministic = true, Editing = true };
        r.ReadFile = path => File.Exists(Path.Combine(dir, path)) ? File.ReadAllBytes(Path.Combine(dir, path)) : null;
        RenderModule.Register(r.Types);
        TerrainModule.Register(r, dir);
        var live = new LiveBridge(k, r).Start();
        Ok(k, "create Ground with Transform localPosition=(-64, 0, -64) Terrain data=\"ground.terrain.json\" collide=false");
        var terrain = live.Find("Ground").GetComponent<Kettle.Terrain.Terrain>();
        string file = Path.Combine(dir, "ground.terrain.json");
        float H(float x, float z) => terrain.SampleHeight(new Vector3(x, 0, z));
        // rough ground: two hills and a dip the road crosses
        Ok(k, "terrain raise Ground at (-20, 0) radius 18 strength 6 falloff 1 in \"Land\"");
        Ok(k, "terrain raise Ground at (20, 10) radius 14 strength 4 falloff 1 in \"Land\"");
        Ok(k, "terrain lower Ground at (0, 5) radius 8 strength 2 falloff 1 in \"Land\"");
        string before = File.ReadAllText(file);
        var ground = new float[129 * 129];
        for (int i = 0; i < ground.Length; i++) ground[i] = H(i % 129 - 64, i / 129 - 64);
        float G(float x, float z) => ground[((int)MathF.Round(z) + 64) * 129 + (int)MathF.Round(x) + 64];
        int entries = k.History.UndoStack.Count;

        string said = Ok(k, "terrain road Ground along (-50, -30) (-20, 0) (10, 5) (50, 30) width 4");
        r.Step();
        Expect.Equal(entries + 1, k.History.UndoStack.Count, "one History entry");
        Expect.That(said.Contains("in layer \"Road\""), "its own layer: " + said);
        var f = TerrainFile.Parse(File.ReadAllText(file));
        var road = f.Layers.Find(l => l.Name == "Road");
        Expect.That(road != null && road.Strokes.Count > 10 && road.Strokes[^1].Tool == TerrainTool.Paint && road.Strokes.Take(road.Strokes.Count - 1).All(x => x.Tool == TerrainTool.Set),
            $"set strokes, then a paint stroke ({road?.Strokes.Count} strokes)");
        // across: level (a point 1.5 m either side of the middle, where the road runs along x near (30, 19))
        var mid = road.Strokes[^1].Dabs;
        float worstAcross = 0, worstStep = 0;
        for (int i = 2; i < mid.Count - 2; i += 3)
        {
            float x = mid[i].X - 64, z = mid[i].Z - 64;
            float ax = mid[i + 1].X - mid[i - 1].X, az = mid[i + 1].Z - mid[i - 1].Z, len = MathF.Sqrt(ax * ax + az * az);
            float nx = -az / len * 1.5f, nz = ax / len * 1.5f;
            worstAcross = Math.Max(worstAcross, MathF.Abs(H(x + nx, z + nz) - H(x - nx, z - nz)));
            float x2 = mid[i + 1].X - 64, z2 = mid[i + 1].Z - 64;
            worstStep = Math.Max(worstStep, MathF.Abs(H(x2, z2) - H(x, z)) / Math.Max(0.1f, MathF.Sqrt((x2 - x) * (x2 - x) + (z2 - z) * (z2 - z))));
        }
        Expect.That(worstAcross < 0.12f, $"level across the road: 3 m across differs by {worstAcross:F3} m at most");
        float groundSlope = 0;
        for (int i = 1; i < mid.Count; i++)
        {
            float x = mid[i].X - 64, z = mid[i].Z - 64, x0 = mid[i - 1].X - 64, z0 = mid[i - 1].Z - 64;
            groundSlope = Math.Max(groundSlope, MathF.Abs(G(x, z) - G(x0, z0)) / Math.Max(0.1f, MathF.Sqrt((x - x0) * (x - x0) + (z - z0) * (z - z0))));
        }
        Expect.That(worstStep < groundSlope * 0.8f, $"graded: its steepest is {worstStep:F2} m a metre, the ground under it {groundSlope:F2}");
        // the shoulder blends: well off the road, the ground as it was
        Expect.That(MathF.Abs(H(-20, -20) - G(-20, -20)) < 0.01f && MathF.Abs(H(40, 0) - G(40, 0)) < 0.01f, "away from the road the ground is untouched");
        // an ordinary layer after: hidden, the ground as before; faded, halfway
        Ok(k, "terrain layer Ground \"Road\" hide");
        Expect.That(MathF.Abs(H(-20, 0) - G(-20, 0)) < 0.01f, "the road hidden: the hill as it was");
        Ok(k, "terrain layer Ground \"Road\" show");
        float cut = H(-20, 0) - G(-20, 0);
        Expect.That(MathF.Abs(cut) > 0.5f, $"the road cuts the hill's top ({cut:F2} m)");
        Ok(k, "terrain layer Ground \"Road\" opacity 0.5");
        float halfCut = H(-20, 0) - G(-20, 0);
        Expect.That(MathF.Abs(halfCut) < MathF.Abs(cut) * 0.8f && MathF.Abs(halfCut) > 0.1f, $"faded to half: {halfCut:F2} m of the {cut:F2}");
        // a second road gets a layer of its own; undone, both go and the file is as before
        Expect.That(Ok(k, "terrain road Ground along (-40, 40) (40, 40) width 3 color #A09070").Contains("\"Road 2\""), "a second road: \"Road 2\"");
        Ok(k, "undo"); Ok(k, "undo"); Ok(k, "undo"); Ok(k, "undo"); Ok(k, "undo");
        Expect.Equal(before, File.ReadAllText(file), "undone, the file as before the road");
        Expect.That(!k.Run("terrain road Ground along (0, 0)", Who.Check).Ok, "one point is refused");
        Note.Add($"a road over two hills and a dip: {road.Strokes.Count - 1} set strokes and a paint stroke, one entry; level across within {worstAcross:F3} m, its steepest {worstStep:F2} against the ground's {groundSlope:F2}; hidden, faded, undone");
    }
}
