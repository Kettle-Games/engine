using System.Numerics;
using Kettle.Kernel;
using Kettle.Physics;
using Kettle.Platform;
using Kettle.Render;
using Kettle.Terrain;

namespace Kettle.Checks;

/// <summary>A prop field (instances of kinds, and Rebuild), named as the project's "scatter": what scatter strokes fill.</summary>
public sealed class BrushProps : Behaviour
{
    [Serializable] public class Kind { public string name; }
    [Serializable] public struct Instance { public int kind; public Vector3 position; public Quaternion rotation; public float scale; }
    public List<Kind> kinds = new();
    public List<Instance> instances = new();
    [NonSerialized] public int rebuilt;
    public void Rebuild() => rebuilt++;
    // as Bards' does: one box a prop under a child made at Awake, play only
    Entity colliderRoot;
    public int Boxes => colliderRoot == null ? 0 : colliderRoot.GetComponents<BoxCollider>().Length;
    protected override void Awake() { if (Application.isPlaying) BuildColliders(); }
    void BuildColliders()
    {
        if (colliderRoot != null) return;
        colliderRoot = new Entity("Prop Colliders");
        colliderRoot.transform.SetParent(transform, false);
        foreach (var i in instances) colliderRoot.AddComponent<BoxCollider>().center = i.position;
    }
}

/// <summary>A script reading a detail map, as Bards' GrassField does: told (OnValidate) when a brush changes it.</summary>
public sealed class BrushGrass : Behaviour
{
    public Texture2D map;
    [NonSerialized] public int validated;
    protected override void OnValidate() => validated++;
}

/// <summary>
/// World authoring's terrain brushes in the kernel: raise, lower, smooth, flatten, set; paint a layer; scatter and erase
/// props; paint and erase a detail map (grass). Each stroke is one History entry and one line of the terrain's file,
/// undoes and redoes, travels as a command (sessions), shows dab by dab in the running terrain with no allocation, works
/// stopped and running, and with Live edit off (<c>now terrain</c>) goes at Stop.
/// </summary>
static class TerrainBrushChecks
{
    static string Ok(Kernel.Kernel k, string line)
    {
        var a = k.Run(line, Who.Check);
        Expect.That(a.Ok, $"`{line}` was refused: {a.Text}");
        return a.Text;
    }

    static bool Near(float a, float b, float e = 0.02f) => MathF.Abs(a - b) < e;

    [Check("terrain-brush", Order = 81)]
    static void Brush()
    {
        if (!PhysicsModule.Available) throw new SkipCheck("no Jolt here");
        string dir = Paths.Scratch("terrain-brush");
        KernelChecks.CopyMeadow(dir);
        // the project names its prop field: what scatter strokes fill (with no "scatter", they place nothing)
        string projectFile = Path.Combine(dir, Kettle.Project.FileName);
        var project = System.Text.Json.Nodes.JsonNode.Parse(File.ReadAllText(projectFile))!.AsObject();
        project["scatter"] = System.Text.Json.Nodes.JsonNode.Parse("""{"type": "BrushProps", "colliders": "colliderRoot", "buildColliders": "BuildColliders"}""");
        File.WriteAllText(projectFile, project.ToJsonString());
        // a 64 m terrain with its ground picture spread over it once (as a converted Unity terrain's is), and a grass map
        var data = new TerrainData { Resolution = 65, Size = new Vector3(64, 16, 64), BaseHeight = 2 };
        data.Paint.Add(new TerrainPaint { Name = "Ground", Diffuse = "ground.png", TileSize = new Vector2(64, 64) });
        data.Save(Path.Combine(dir, "ground.terrain.json"));
        // and a 32 m one whose ground picture tiles every 8 m
        var tiles = new TerrainData { Resolution = 33, Size = new Vector3(32, 8, 32), BaseHeight = 1 };
        tiles.Paint.Add(new TerrainPaint { Name = "Ground", Diffuse = "ground.png", TileSize = new Vector2(8, 8) });
        tiles.Save(Path.Combine(dir, "tiles.terrain.json"));

        var green = new byte[64 * 64 * 4];
        for (int i = 0; i < green.Length; i += 4) { green[i] = 60; green[i + 1] = 140; green[i + 2] = 50; green[i + 3] = 255; }
        GpuDevice.WritePng(Path.Combine(dir, "ground.png"), green, 64, 64);
        var bare = new byte[64 * 64 * 4];
        for (int i = 3; i < bare.Length; i += 4) bare[i] = 255;
        GpuDevice.WritePng(Path.Combine(dir, "grass.png"), bare, 64, 64);

        using var k = Kernel.Kernel.Open(dir);
        var r = new Runtime { Deterministic = true, Editing = true };
        r.ReadFile = path => File.Exists(Path.Combine(dir, path)) ? File.ReadAllBytes(Path.Combine(dir, path)) : null;
        RenderModule.Register(r.Types);
        PhysicsModule.Register(r);
        var terrains = TerrainModule.Register(r, dir);
        r.Types.Register<BrushProps>();
        r.Types.Register<BrushGrass>();
        var bridge = new LiveBridge(k, r);
        var live = bridge.Start();
        Ok(k, "create Ground with Transform localPosition=(-32, 0, -32) Terrain data=\"ground.terrain.json\"");
        Ok(k, "create Props with BrushProps kinds=[{\"name\": \"bush\"}, {\"name\": \"tree\"}]");
        Ok(k, "create Grass with BrushGrass map=\"grass.png\"");
        var terrain = live.Find("Ground").GetComponent<Kettle.Terrain.Terrain>();
        var props = live.Find("Props").GetComponent<BrushProps>();
        var grass = live.Find("Grass").GetComponent<BrushGrass>();
        Expect.That(terrain?.terrainData != null && props != null && grass?.map != null, "the terrain, a prop field and a grass reader run");
        string file = Path.Combine(dir, "ground.terrain.json");
        float H(float x, float z) => terrain.SampleHeight(new Vector3(x, 0, z));
        int Lines() => File.ReadAllLines(file).Count(l => l.TrimStart().StartsWith("{\"tool\"", StringComparison.Ordinal));

        // ---- heights: each tool is one entry and one line of the file ----
        int undo = k.History.UndoStack.Count;
        string said = Ok(k, "terrain raise Ground at (0, 0) radius 10 strength 2 falloff 0.5");
        Expect.That(said.Contains("raise on Ground, 1 dab"), "the answer says what was done: " + said);
        Expect.That(Near(H(0, 0), 4), $"raise: the ground at the centre went from 2 m to 4 m ({H(0, 0):F2})");
        Expect.That(Near(H(12, 0), 2), "and not past the brush");
        Expect.Equal(undo + 1, k.History.UndoStack.Count, "one History entry");
        Expect.Equal(1, Lines(), "one line in the file");
        Ok(k, "terrain lower Ground at (0, 0) radius 10 strength 1");
        Expect.That(Near(H(0, 0), 3), $"lower: 1 m down ({H(0, 0):F2})");
        Ok(k, "terrain set Ground at (-20, -20) radius 4 height 7 falloff 0");
        Expect.That(Near(H(-20, -20), 7), $"set: the height itself ({H(-20, -20):F2})");
        Ok(k, "terrain flatten Ground at (-20, -20) (-14, -20) radius 3 height 5 strength 1 falloff 0");
        Expect.That(Near(H(-20, -20), 5) && Near(H(-14, -20), 5), $"flatten to 5 m along its dabs ({H(-20, -20):F2}, {H(-14, -20):F2})");
        Ok(k, "terrain smooth Ground along (-26, -20) (-12, -20) radius 4 strength 1");
        Expect.That(H(-22, -20) < 7, "smooth: the step's top came down");
        Ok(k, "terrain flatten Ground at (20, 20) radius 4 strength 1 falloff 0");   // to the height under its first dab
        Expect.That(Near(H(20, 20), 2), $"flatten picks the height under its first dab ({H(20, 20):F2})");
        Expect.Equal(6, Lines(), "six strokes, six lines");

        // undo and redo
        Ok(k, "undo"); Ok(k, "undo"); Ok(k, "undo"); Ok(k, "undo"); Ok(k, "undo");
        Expect.That(Near(H(0, 0), 4), $"undo takes strokes out ({H(0, 0):F2})");
        Expect.Equal(1, Lines(), "and their lines");
        Ok(k, "redo");
        Expect.That(Near(H(0, 0), 3), "redo puts one back");

        // ---- a stroke drawn dab by dab, as a shell's brush does it: shown at once, 0 B a dab, one entry at the end ----
        var brush = k.Terrain;
        var target = brush.Find("Ground");
        Expect.Equal(new Vector3(-32, 0, -32), target.Corner, "the brush knows where the terrain's corner is");
        brush.Begin(target, new TerrainStroke { Tool = TerrainTool.Raise, Radius = 5, Strength = 0.02f, Hardness = 0.5f }, Who.Check);
        for (int i = 0; i < 10; i++) brush.Dab(10 + i * 0.1f, -10);
        r.Step();
        float mid = H(10.5f, -10);
        Expect.That(mid > 2.15f, $"the dabs show in the running terrain before the stroke ends ({mid:F2})");
        long b0 = GC.GetAllocatedBytesForCurrentThread();
        for (int i = 0; i < 200; i++) brush.Dab(11 + i * 0.02f, -10, 0.8f);
        long dabBytes = GC.GetAllocatedBytesForCurrentThread() - b0;
        Expect.Equal(0L, dabBytes, "bytes allocated by 200 dabs");
        int before = k.History.UndoStack.Count;
        brush.End();
        Expect.Equal(before + 1, k.History.UndoStack.Count, "the whole stroke is one entry");
        Expect.That(Near(H(12, -10), terrain.terrainData.Height(44, 22), 1e-3f), "the terrain samples what it shows");
        string strokeLine = File.ReadAllLines(file).Last(l => l.Contains("\"Raise\""));
        Expect.That(strokeLine.Split("], [").Length == 210, "its 210 dabs on one line");

        // drawn: the terrain's mesh moves the samples under each dab in place (no new mesh), 0 B a frame
        long frameBytes = -1;
        try
        {
            using var rr = RenderChecks.NewRenderer(320, 180);
            brush.Begin(target, new TerrainStroke { Tool = TerrainTool.Lower, Radius = 4, Strength = 0.01f }, Who.Check);
            for (int i = 0; i < 5; i++) { brush.Dab(-10 + i * 0.2f, 10); rr.Render(bridge.Active); }
            rr.Device.WaitIdle();
            long f0 = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 30; i++) { brush.Dab(-9 + i * 0.1f, 10); rr.Render(bridge.Active); }
            rr.Device.WaitIdle();
            frameBytes = GC.GetAllocatedBytesForCurrentThread() - f0;
            // a dab marks only the span of vertices it moved (MeshData.ChangedVertices), for the renderer to stream
            var flat = (MeshData)typeof(Kettle.Terrain.Terrain).GetField("flat", System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Instance)!.GetValue(terrain)!;
            int had = flat.Version;
            var was = flat.Vertices.ToArray();
            brush.Dab(-6, 10); rr.Render(bridge.Active);
            Expect.That(flat.ChangedVertices(had, out int vFirst, out int vCount), "a dab's change is a span, not the whole mesh");
            int moved = 0, outside = 0;
            for (int i = 0; i < was.Length; i++)
                if (was[i].Position != flat.Vertices[i].Position || was[i].Normal != flat.Vertices[i].Normal) { moved++; if (i < vFirst || i >= vFirst + vCount) outside++; }
            Expect.That(moved > 0 && outside == 0 && vCount < flat.Vertices.Count / 4,
                $"{moved} vertices moved, all inside the span {vFirst}+{vCount} of {flat.Vertices.Count}");
            brush.End();
            Expect.Equal(0L, frameBytes, "bytes allocated over 30 drawn frames of a stroke");
            Note.Add($"a dab marks {vCount} of {flat.Vertices.Count} vertices to upload again");
        }
        catch (SkipCheck e) { Note.Add("no frames drawn: " + e.Message); if (brush.Drawing) brush.End(); }

        // MeshData's span: marks widen it, a Version bumped by hand means the whole mesh, a copy older than the marks too
        var m = MeshData.Plane();
        int v0 = m.Version;
        m.MarkVertices(2, 1);
        m.MarkVertices(0, 1);
        Expect.That(m.ChangedVertices(v0, out int mf, out int mc) && mf == 0 && mc == 3, $"two marks, one span 0+3 ({mf}+{mc})");
        Expect.That(!m.ChangedVertices(v0 - 1, out _, out _), "a copy older than the marks: whole");
        m.Version++;
        Expect.That(!m.ChangedVertices(v0, out _, out _) && !m.ChangedVertices(m.Version - 1, out _, out _), "bumped by hand: whole");
        int v1 = m.Version;
        m.MarkVertices(3, 5);
        Expect.That(m.ChangedVertices(v1, out mf, out mc) && mf == 3 && mc == 1, $"a new run after it, clamped to the 4 vertices ({mf}+{mc})");

        // ---- paint: a layer of the terrain (a colour, or a picture), into its ground picture ----
        var ground = terrain.terrainData.terrainLayers[0].diffuseTexture;
        Color32 Px(float x, float z) { var p = ground.Pixels; int i = ((int)(z + 32) * 64 + (int)(x + 32)) * 4; return new Color32(p[i], p[i + 1], p[i + 2], p[i + 3]); }
        Ok(k, "terrain paint-layer Ground \"Dirt\" color #806040");
        Ok(k, "terrain paint Ground at (0, 0) layer \"Dirt\" radius 6 strength 1 falloff 0");
        Expect.That(Px(0, 0) is { r: 128, g: 96, b: 64 }, $"paint: the dirt colour under the brush ({Px(0, 0)})");
        Expect.That(Px(20, 20) is { r: 60, g: 140, b: 50 }, "the ground elsewhere as it was");
        Ok(k, "terrain paint Ground at (20, 20) color #FF0000 radius 3 strength 0.5 falloff 0");
        Expect.That(Px(20, 20).r is > 150 and < 165, $"a colour, half strength ({Px(20, 20)})");
        Ok(k, "terrain paint Ground at (0, 0) layer \"Ground\" radius 6 strength 1 falloff 0");
        Expect.That(Px(0, 0) is { r: 60, g: 140, b: 50 }, $"painting the first layer paints the strokes away ({Px(0, 0)})");
        Ok(k, "undo");
        Expect.That(Px(0, 0) is { r: 128, g: 96, b: 64 }, "undo: the dirt back");
        Ok(k, "undo"); Ok(k, "undo");
        Expect.That(Px(0, 0) is { r: 60, g: 140, b: 50 } && Px(20, 20) is { r: 60, g: 140, b: 50 }, "undo all three: green again");
        Ok(k, "redo");
        Expect.That(Px(0, 0) is { r: 128, g: 96, b: 64 }, "redo: dirt");

        // ---- detail (grass): a density map, the scripts reading it told when a stroke ends ----
        Ok(k, "terrain detail-map Ground \"Grass\" \"grass.png\"");
        var map = grass.map;
        int Density(float x, float z) => map.Pixels[((int)(z + 32) * 64 + (int)(x + 32)) * 4];
        int told = grass.validated;
        Ok(k, "terrain detail Ground at (0, 0) radius 8 density 1 falloff 0");
        Expect.Equal(255, Density(0, 0), "detail: grass grows under the brush");
        Expect.Equal(0, Density(20, 20), "not elsewhere");
        Expect.That(grass.validated > told, "the script reading the map is told");
        Ok(k, "terrain detail Ground at (0, 0) radius 3 density 0 falloff 0");
        Expect.Equal(0, Density(0, 0), "density 0 takes it away");
        Expect.Equal(255, Density(5, 0), "only under the brush");
        Ok(k, "undo");
        Expect.Equal(255, Density(0, 0), "undo: back");

        // ---- scatter and erase: props placed in a prop field, by kind ----
        int rebuilt = props.rebuilt;
        Ok(k, "terrain scatter Ground at (0, 0) radius 10 kind tree density 20 falloff 0");
        int placed = props.instances.Count;
        Expect.That(placed > 20 && props.instances.All(p => p.kind == 1 && new Vector2(p.position.X, p.position.Z).Length() <= 10.01f), $"scatter: {placed} trees inside the brush");
        Expect.That(props.instances.All(p => Near(p.position.Y, H(p.position.X, p.position.Z), 0.05f)), "standing on the ground");
        Expect.That(props.rebuilt > rebuilt, "the field rebuilt");
        var trees = props.instances.ToList();
        Ok(k, "terrain erase Ground at (5, 0) radius 4 falloff 0");
        var gone = trees.Where(t => !props.instances.Contains(t)).ToList();
        Expect.That(gone.Count > 0 && gone.All(p => Vector2.Distance(new(p.position.X, p.position.Z), new(5, 0)) <= 4.01f), $"erase takes the props under it out ({gone.Count})");
        int left = props.instances.Count;
        Ok(k, "terrain erase Ground at (0, 0) radius 20 kind bush falloff 0");
        Expect.Equal(left, props.instances.Count, "erasing one kind leaves the others");
        Ok(k, "undo"); Ok(k, "undo");
        Expect.That(props.instances.SequenceEqual(trees), "undo: the trees back, as they were");
        Ok(k, "undo");
        Expect.Equal(0, props.instances.Count, "undo the scatter: none");
        Ok(k, "redo");
        Expect.Equal(placed, props.instances.Count, "redo: the same trees again (placement is a function of the dab)");
        // dab by dab, as a shell's brush draws it: the props come as the brush moves
        brush.Begin(target, new TerrainStroke { Tool = TerrainTool.Scatter, Kind = "bush", Radius = 4, Strength = 1, Hardness = 1, Density = 40 }, Who.Check);
        brush.Dab(-10, 10);
        int one = props.instances.Count;
        brush.Dab(-4, 10);
        int two = props.instances.Count;
        Expect.That(one > placed && two > one, $"scatter shows dab by dab ({placed} → {one} → {two})");
        brush.End();
        Expect.Equal(two, props.instances.Count, "and the stroke's end keeps them");
        brush.Begin(target, new TerrainStroke { Tool = TerrainTool.Erase, Kind = "bush", Radius = 5, Strength = 1, Hardness = 1 }, Who.Check);
        brush.Dab(-10, 10);
        Expect.That(props.instances.Count < two, "erase too");
        brush.Cancel();
        Expect.Equal(two, props.instances.Count, "a stroke thrown away puts them back");
        Ok(k, "undo");
        Expect.Equal(placed, props.instances.Count, "undo: the bushes gone");

        // a ground picture that tiles: laid out over the terrain once, then painted
        Ok(k, "create Tiles with Transform localPosition=(100, 0, 100) Terrain data=\"tiles.terrain.json\"");
        var tiled = live.Find("Tiles").GetComponent<Kettle.Terrain.Terrain>();
        Ok(k, "terrain paint Tiles at (116, 116) radius 3 strength 1 color #ff0000 falloff 0");
        var laid = tiled.terrainData.PaintedGround;
        Expect.That(laid != null && laid.width == 256 && laid.height == 256, $"a tiled ground is laid out to paint, at its own detail ({laid?.width}×{laid?.height}, 4 tiles of 64 px)");
        var lp = laid.Pixels;
        int ci = (128 * 256 + 128) * 4, ei = (16 * 256 + 16) * 4;
        Expect.That(lp[ci] == 255 && lp[ci + 1] == 0 && lp[ei] == 60 && lp[ei + 1] == 140, $"painted red at the dab ({lp[ci]}, {lp[ci + 1]}), the tiles' green elsewhere ({lp[ei]}, {lp[ei + 1]})");
        Ok(k, "undo");
        Expect.That(laid.Pixels[ci] == 60, "undo: painted away");
        Ok(k, "undo");   // the Tiles object


        // ---- the file: one line a stroke; read again it makes the same ground ----
        var again = TerrainData.Load(file);
        float worst = 0;
        for (int i = 0; i < again.Heights.Length; i++) worst = MathF.Max(worst, MathF.Abs(again.Heights[i] - terrain.terrainData.Heights[i]));
        Expect.That(worst < 0.01f, $"the file read again makes the same heights (worst {worst:F4} m)");
        Expect.That(again.Paint.Count == 2 && again.Detail.Count == 1, "with its paint layers and detail map");

        // ---- sessions: the commands travel as values ----
        foreach (var c in new Command[] { new TerrainStrokeEdit("ground.terrain.json", "Layer", 2, "{\"tool\": \"Raise\", \"radius\": 3, \"strength\": 1, \"hardness\": 0.5, \"dabs\": [[1, 2, 1]]}"),
                                          new TerrainEntryEdit("ground.terrain.json", "paint", 1, Value.ParseJson("{\"name\": \"Mud\", \"color\": \"#403020\"}")) })
            Expect.Equal(c.ToValue().ToJson(), Command.FromValue(c.ToValue()).ToValue().ToJson(), $"{c.Op} as a value and back");

        // ---- undoing one's own stroke after others' moved it (per-person undo in a session, net's repro) ----
        {
            var w = k.Workspace;
            var ds = new List<Delta>();
            string fileText = File.ReadAllText(file);
            string Stroke(string tool, float x) => $"{{\"tool\": \"{tool}\", \"radius\": 2, \"strength\": 0.1, \"hardness\": 0.5, \"dabs\": [[{x}, 25, 1]]}}";
            var adaRaise = new TerrainStrokeEdit("ground.terrain.json", "Shared", -1, Stroke("Raise", 25)).Apply(w, ds);
            var boLower = new TerrainStrokeEdit("ground.terrain.json", "Shared", -1, Stroke("Lower", 26)).Apply(w, ds);
            var adaSmooth = new TerrainStrokeEdit("ground.terrain.json", "Shared", -1, Stroke("Smooth", 27)).Apply(w, ds);
            // the undo as it travels: a value and back
            adaSmooth = Command.FromValue(adaSmooth.ToValue());
            boLower.Apply(w, ds);                       // bo undoes his: ada's smooth moves from 2 to 1
            adaSmooth.Apply(w, ds);                     // ada undoes hers: found where it went
            adaRaise.Apply(w, ds);                      // and her raise after it
            Expect.Equal(fileText, File.ReadAllText(file), "every stroke undone, whoever's went first: the file as before");
            var twice = new TerrainStrokeEdit("ground.terrain.json", "Layer", -1, Stroke("Raise", 28)).Apply(w, ds);
            new TerrainStrokeEdit("ground.terrain.json", "Layer", -1, Stroke("Raise", 28)).Apply(w, ds);   // the same stroke twice
            twice.Apply(w, ds);
            twice = Command.FromValue(twice.ToValue());
            try { twice.Apply(w, ds); twice.Apply(w, ds); throw new CheckFailed("a stroke taken out three times"); }
            catch (CommandError ce) { Expect.That(ce.Message.Contains("no longer has that raise stroke"), ce.Message); }
            Expect.Equal(fileText, File.ReadAllText(file), "equal strokes: each undo takes one, a third is refused");
            // paint layers by name: one added before another's undo
            var addA = new TerrainEntryEdit("ground.terrain.json", "paint", -1, Value.ParseJson("{\"name\": \"A\", \"color\": \"#102030\"}")).Apply(w, ds);
            var addB = new TerrainEntryEdit("ground.terrain.json", "paint", 0, Value.ParseJson("{\"name\": \"B\", \"color\": \"#405060\"}")).Apply(w, ds);
            Command.FromValue(addA.ToValue()).Apply(w, ds);
            var after = TerrainFile.Parse(File.ReadAllText(file));
            Expect.That(after.Paint.Any(p => p.Name == "B") && !after.Paint.Any(p => p.Name == "A"), "A's undo takes A out, not what is at its old place");
            addB.Apply(w, ds);
            Expect.Equal(fileText, File.ReadAllText(file), "and B's: the file as before");
        }

        // ---- Live edit off while running: for now, gone at Stop ----
        Expect.That(bridge.Running, "a kernel on its own runs");
        float h0 = H(20, -20);
        int lines = Lines();
        Ok(k, "now terrain raise Ground at (20, -20) radius 4 strength 3 falloff 0");
        Expect.That(Near(H(20, -20), h0 + 3), "now: the running terrain rose");
        Expect.Equal(lines, Lines(), "the file didn't");
        Ok(k, "stop");
        terrain = bridge.Active.Find("Ground").GetComponent<Kettle.Terrain.Terrain>();
        Expect.That(Near(H(20, -20), h0), $"Stop puts it back ({H(20, -20):F2})");

        // ---- stopped: strokes change the file and what shows ----
        Ok(k, "terrain raise Ground at (20, -20) radius 4 strength 1 falloff 0");
        Expect.That(Near(H(20, -20), h0 + 1), "stopped, a stroke shows");
        Expect.Equal(lines + 1, Lines(), "and is in the file");
        Ok(k, "play");
        terrain = bridge.Active.Find("Ground").GetComponent<Kettle.Terrain.Terrain>();
        Expect.That(Near(H(20, -20), h0 + 1), "and plays");
        // running, props scattered get colliders (the field builds them again at the stroke's end)
        props = bridge.Active.Find("Props").GetComponent<BrushProps>();
        int boxes = props.Boxes;
        Expect.Equal(props.instances.Count, boxes, "running, each prop has its box");
        Ok(k, "terrain scatter Ground at (10, 10) radius 5 kind bush density 30 falloff 0");
        r.Step();
        Expect.That(props.instances.Count > boxes && props.Boxes == props.instances.Count, $"props scattered while running have colliders ({boxes} → {props.Boxes} for {props.instances.Count})");
        Expect.That(!k.Run("terrain paint Ground at (0, 0)", Who.Check).Ok, "paint without a layer or colour is refused");
        Expect.That(!k.Run("terrain scatter Ground at (0, 0) radius 3", Who.Check).Ok, "scatter without a kind is refused");
        Note.Add($"raise/lower/set/flatten/smooth, paint (layer, colour), detail, scatter ({placed} trees, dab by dab, with colliders while running)/erase; a tiled ground painted; one entry and one line a stroke; undo/redo; 0 B for 200 dabs; now terrain gone at Stop; works stopped");
    }
}
