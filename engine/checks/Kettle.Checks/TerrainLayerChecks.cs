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
}
