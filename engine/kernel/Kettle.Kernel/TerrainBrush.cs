using System.Globalization;
using System.Numerics;
using System.Text;
using Kettle.Terrain;

namespace Kettle.Kernel;

/// <summary>
/// <c>file-terrain-stroke</c>: one brush stroke added to a terrain file's layer (at an index, or the layer's end), or
/// taken out. The file keeps a stroke on a line of its own, so strokes merge like text; undo takes the stroke out
/// again. The live terrain follows through <see cref="ITerrainEditing"/> (LiveBridge).
/// </summary>
public sealed class TerrainStrokeEdit : Command
{
    public readonly string Path, Layer, Stroke;   // Stroke: the stroke's JSON, null when taking one out
    public readonly int Index;
    /// <summary>Taking one out: the stroke expected there (its JSON as the file writes it), or null for whatever is at
    /// Index. An undo carries it: others' strokes before it (shared sessions, per-person undo, reverting an earlier one)
    /// move its index, so the matching stroke nearest Index is taken out.</summary>
    public readonly string Expect;
    /// <summary>Taking one out: the layer goes too once empty (the undo of a stroke whose layer it made).</summary>
    public readonly bool DropLayer;
    public TerrainStrokeEdit(string path, string layer, int index, string stroke, string expect = null, bool dropLayer = false)
    { Path = path; Layer = layer ?? "Layer"; Index = index; Stroke = stroke; Expect = stroke == null ? expect : null; DropLayer = stroke == null && dropLayer; }
    public override string Op => "file-terrain-stroke";

    public override Command Apply(Workspace w, List<Delta> deltas)
    {
        var e = w.Files.Get(Path) ?? throw new CommandError($"no file {Path}");
        var f = TerrainBrush.Read(w, Path);
        if (Stroke != null)
        {
            TerrainStroke s;
            try { s = TerrainFile.StrokeFromJson(Stroke); }
            catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException or InvalidOperationException or KeyNotFoundException) { throw new CommandError("a stroke: " + ex.Message); }
            var l = f.Layers.Find(x => x.Name == Layer);
            bool made = l == null;
            if (made) f.Layers.Add(l = new TerrainEditLayer { Name = Layer });
            int at = Index < 0 || Index > l.Strokes.Count ? l.Strokes.Count : Index;
            l.Strokes.Insert(at, s);
            TerrainBrush.Write(w, Path, f);
            deltas.Add(new Delta(DeltaKind.FileMoved, null, e.Id, Field: "terrain stroke", New: Where(at, Stroke), Path: Path, OldPath: Path));
            return new TerrainStrokeEdit(Path, Layer, at, null, expect: TerrainFile.StrokeToJson(s), dropLayer: made);
        }
        var layer = f.Layers.Find(x => x.Name == Layer) ?? throw new CommandError($"{Path} has no layer \"{Layer}\"");
        int index = Index;
        if (Expect != null)
        {
            // the matching stroke nearest where it was (equal strokes are interchangeable)
            index = -1;
            for (int d = 0; d <= layer.Strokes.Count && index < 0; d++)
                foreach (int i in d == 0 ? [Index] : new[] { Index - d, Index + d })
                    if (i >= 0 && i < layer.Strokes.Count && TerrainFile.StrokeToJson(layer.Strokes[i]) == Expect) { index = i; break; }
            if (index < 0) throw new CommandError($"layer \"{Layer}\" of {Path} no longer has that {TerrainBrush.ToolOf(Expect) ?? "stroke"} stroke");
        }
        else if (index < 0 || index >= layer.Strokes.Count) throw new CommandError($"layer \"{Layer}\" of {Path} has {layer.Strokes.Count} strokes: no stroke {index}");
        string was = TerrainFile.StrokeToJson(layer.Strokes[index]);
        layer.Strokes.RemoveAt(index);
        if (DropLayer && layer.Strokes.Count == 0) f.Layers.Remove(layer);   // the layer its stroke made
        TerrainBrush.Write(w, Path, f);
        deltas.Add(new Delta(DeltaKind.FileMoved, null, e.Id, Field: "terrain stroke", Old: Where(index, was), Path: Path, OldPath: Path));
        return new TerrainStrokeEdit(Path, Layer, index, was);
    }

    Value Where(int index, string stroke) => Obj(("layer", S(Layer)), ("index", Value.Of(index)), ("stroke", Value.ParseJson(stroke)));

    public override string Describe(Workspace w)
    {
        string tool = Stroke != null && TerrainBrush.ToolOf(Stroke) is { } t ? t : "stroke";
        return Stroke != null ? $"terrain {tool} on {Path}" : $"terrain stroke {Index} taken out of {Path}";
    }

    public override Value ToValue() => Obj(("op", S(Op)), ("path", S(Path)), ("layer", S(Layer)), ("index", Value.Of(Index)), ("stroke", Stroke == null ? Value.Null : S(Stroke)),
        ("expect", Expect == null ? Value.Null : S(Expect)), ("dropLayer", Value.Of(DropLayer)));
    internal static Command From(Value v) => new TerrainStrokeEdit(v.Get("path").AsString, v.Get("layer").AsString, (int)v.Get("index").AsNumber,
        v.Get("stroke") is { Kind: ValueKind.String } s ? s.AsString : null, v.Get("expect") is { Kind: ValueKind.String } x ? x.AsString : null,
        v.Get("dropLayer") is { Kind: ValueKind.Bool } dl && dl.AsBool);
}

/// <summary><c>file-terrain-entry</c>: a paint layer (<c>"paint"</c>: a picture or a colour to paint with) or a detail
/// map (<c>"detail"</c>: grass) added to a terrain file, or taken out.</summary>
public sealed class TerrainEntryEdit : Command
{
    public readonly string Path, List;   // "paint" or "detail"
    public readonly int Index;
    public readonly Value Entry;   // null: taking one out
    /// <summary>Taking one out: its name, or null for whatever is at Index.</summary>
    public readonly string Named;
    public TerrainEntryEdit(string path, string list, int index, Value entry, string named = null)
    { Path = path; List = list; Index = index; Entry = entry; Named = entry == null ? named : null; }
    public override string Op => "file-terrain-entry";

    public override Command Apply(Workspace w, List<Delta> deltas)
    {
        var e = w.Files.Get(Path) ?? throw new CommandError($"no file {Path}");
        if (List is not ("paint" or "detail")) throw new CommandError($"a terrain has paint and detail lists, not \"{List}\"");
        var f = TerrainBrush.Read(w, Path);
        int count = List == "paint" ? f.Paint.Count : f.Detail.Count;
        Value old = null;
        int at = Index;
        if (Entry != null)
        {
            string name = Entry.Get("name")?.AsString ?? throw new CommandError("a terrain's paint layer or detail map needs a name");
            if ((List == "paint" ? f.Paint.Any(p => p.Name == name) : f.Detail.Any(d => d.Name == name))) throw new CommandError($"{Path} has a {List} \"{name}\" already");
            if (at < 0 || at > count) at = count;
            if (List == "paint")
            {
                var p = new TerrainPaint { Name = name, Diffuse = Entry.Get("diffuse")?.AsString, Color = Entry.Get("color")?.AsString };
                if (Entry.Get("tileSize") is { Kind: ValueKind.Array } ts && ts.Count == 2) p.TileSize = new Vector2((float)ts[0].AsNumber, (float)ts[1].AsNumber);
                if (Entry.Get("tileOffset") is { Kind: ValueKind.Array } to && to.Count == 2) p.TileOffset = new Vector2((float)to[0].AsNumber, (float)to[1].AsNumber);
                if (p.Diffuse == null && p.Color == null) throw new CommandError("a paint layer is a picture (diffuse) or a colour");
                f.Paint.Insert(at, p);
            }
            else
            {
                var d = new TerrainDetail { Name = name, Map = Entry.Get("map")?.AsString ?? throw new CommandError("a detail map needs its picture (map)") };
                if (Entry.Get("channel") is { Kind: ValueKind.Number } ch) d.Channel = Math.Clamp((int)ch.AsNumber, 0, 3);
                if (w.Files.Get(d.Map) == null) throw new CommandError($"no picture {d.Map}");
                f.Detail.Insert(at, d);
            }
        }
        else
        {
            // an undo names the entry it adds (names are unique), so others' entries before it don't matter
            if (Named != null)
            {
                at = List == "paint" ? f.Paint.FindIndex(p => p.Name == Named) : f.Detail.FindIndex(d => d.Name == Named);
                if (at < 0) throw new CommandError($"{Path} has no {List} \"{Named}\"");
            }
            else if (at < 0 || at >= count) throw new CommandError($"{Path} has {count} {List} entries: no {at}");
            old = Value.ParseJson(EntryJson(f, List, at));
            if (List == "paint") f.Paint.RemoveAt(at); else f.Detail.RemoveAt(at);
        }
        TerrainBrush.Write(w, Path, f);
        deltas.Add(new Delta(DeltaKind.FileMoved, null, e.Id, Field: "terrain " + List, Old: old, New: Entry, Path: Path, OldPath: Path));
        return new TerrainEntryEdit(Path, List, at, old, named: Entry?.Get("name")?.AsString);
    }

    /// <summary>One paint layer's or detail map's JSON, as the file writes it.</summary>
    static string EntryJson(TerrainFile f, string list, int at)
    {
        var one = new TerrainFile();
        if (list == "paint") one.Paint.Add(f.Paint[at]); else one.Detail.Add(f.Detail[at]);
        var all = Value.ParseJson(one.ToJson());
        return all.Get(list)[0].ToJson();
    }

    public override string Describe(Workspace w) => Entry != null ? $"terrain {List} \"{Entry.Get("name")?.AsString}\" added to {Path}" : $"terrain {List} {Index} taken out of {Path}";
    public override Value ToValue() => Obj(("op", S(Op)), ("path", S(Path)), ("list", S(List)), ("index", Value.Of(Index)), ("entry", Entry ?? Value.Null),
        ("name", Named == null ? Value.Null : S(Named)));
    internal static Command From(Value v) => new TerrainEntryEdit(v.Get("path").AsString, v.Get("list").AsString, (int)v.Get("index").AsNumber,
        v.Get("entry") is { IsNull: false } x ? x : null, v.Get("name") is { Kind: ValueKind.String } n ? n.AsString : null);
}

/// <summary>
/// Terrain brushes for shells and scripts (<c>k.Terrain</c>). A stroke is drawn dab by dab — <see cref="Begin"/>, then a
/// <see cref="Dab"/> each frame the pointer moves (it shows at once and allocates nothing), then <see cref="End"/>: one
/// History entry, the stroke on one line of the terrain's file, shared with the session. With Live edit off while running
/// (<c>forNow</c>) it reaches the running game only, until Stop or Play. Positions are the world's x and z.
/// </summary>
public sealed class TerrainBrush
{
    readonly Kernel k;
    internal TerrainBrush(Kernel kernel) { k = kernel; }

    /// <summary>A terrain to paint on: its file, where its corner is in the world, and what it's called.</summary>
    public sealed record Target(string Path, Vector3 Corner, string Name);

    TerrainStroke stroke;
    Target target;
    string layer;
    Who who;
    bool forNow, live;
    float lastX, lastZ;

    /// <summary>A stroke is being drawn.</summary>
    public bool Drawing => stroke != null;
    /// <summary>The stroke being drawn (its dabs so far: terrain-local metres).</summary>
    public TerrainStroke Stroke => stroke;
    public Target On => target;

    ITerrainEditing Live => k.Live?.Runtime.System<ITerrainEditing>();

    /// <summary>A terrain by its object (a path or #id in the open scene, with a Terrain component) or its
    /// <c>*.terrain.json</c> file.</summary>
    public Target Find(string objectOrFile)
    {
        var scene = k.Scene;
        if (objectOrFile.EndsWith(".terrain.json", StringComparison.Ordinal))
        {
            if (k.Workspace.Files.Get(objectOrFile) == null) throw new CommandError($"no file {objectOrFile}");
            foreach (var o in scene.Objects)
                if (o.GetComponent("Terrain") is { } c && c.Get("data")?.AsString == objectOrFile) return new Target(objectOrFile, CornerOf(scene, o), o.Name);
            return new Target(objectOrFile, Vector3.Zero, objectOrFile);
        }
        var obj = objectOrFile.StartsWith('#') && ObjectId.TryParse(objectOrFile.AsSpan(1), out var id) ? scene.Get(id) : scene.FindPath(objectOrFile);
        if (obj == null)
        {
            var terrains = scene.Objects.Where(o => o.GetComponent("Terrain") != null).Select(o => scene.PathOf(o.Id)).ToList();
            throw new CommandError($"no object \"{objectOrFile}\" in {k.ActiveScene}: terrain <tool> <terrain object or .terrain file> at (x, z) …; " +
                (terrains.Count == 0 ? "this scene has no Terrain" : "its terrains: " + string.Join(", ", terrains)));
        }
        var t = obj.GetComponent("Terrain") ?? throw new CommandError($"{obj.Name} has no Terrain");
        string path = t.Get("data") is { Kind: ValueKind.String } p ? p.AsString : throw new CommandError($"{obj.Name}'s terrain has no file (data)");
        if (k.Workspace.Files.Get(path) == null) throw new CommandError($"no file {path}");
        return new Target(path, CornerOf(scene, obj), obj.Name);
    }

    /// <summary>The object's place in the world: the running copy's, else its saved positions added up.</summary>
    Vector3 CornerOf(SceneData scene, ObjectData o)
    {
        if (k.Live?.Active?.Find(o.Id) is { } e) return e.transform.position;
        var at = Vector3.Zero;
        for (var x = o; x != null; x = x.Parent.IsNone ? null : scene.Get(x.Parent))
            if (x.GetComponent("Transform")?.Get("localPosition") is { } lp && lp.TryVector3(out var v)) at += v;
        return at;
    }

    /// <summary>Starts a stroke on <paramref name="on"/> into its edit layer <paramref name="into"/> (default "Layer").
    /// Flatten with a NaN target takes the height under its first dab.</summary>
    public void Begin(Target on, TerrainStroke s, Who by, string into = null, bool forNowOnly = false)
    {
        if (stroke != null) Cancel();
        if (forNowOnly && k.Live is not { Running: true }) throw new CommandError("stopped: nothing's running to change for now (terrain changes the file)");
        if (s.Tool == TerrainTool.Set && float.IsNaN(s.Target)) throw new CommandError("set needs a height");
        if (s.Dabs.Capacity < 256) s.Dabs.Capacity = 256;   // a stroke's dabs don't grow the list a frame
        s.Dabs.Clear();
        stroke = s; target = on; layer = into ?? "Layer"; who = by; forNow = forNowOnly;
        live = Live?.Begin(on.Path, layer, s) ?? false;
        if (forNow && !live) { stroke = null; throw new CommandError($"{on.Name} isn't running"); }
    }

    /// <summary>One dab at world <paramref name="x"/>, <paramref name="z"/>; pressure 0..1. Allocates nothing.</summary>
    public void Dab(float x, float z, float pressure = 1)
    {
        if (stroke == null) return;
        float lx = x - target.Corner.X, lz = z - target.Corner.Z;
        if (stroke.Dabs.Count == 0 && stroke.Tool == TerrainTool.Flatten && float.IsNaN(stroke.Target))
            stroke.Target = live ? Live.Height(target.Path, lx, lz) : 0;
        var d = new TerrainDab { X = lx, Z = lz, P = Math.Clamp(pressure, 0, 1) };
        if (stroke.Tool == TerrainTool.Grab && stroke.Dabs.Count > 0) { d.DX = lx - lastX; d.DZ = lz - lastZ; }
        lastX = lx; lastZ = lz;
        if (live) Live.Dab(d); else stroke.Dabs.Add(d);
    }

    /// <summary>Ends the stroke: its History entry (null for one made for now, or one with no dabs).</summary>
    public Entry End(string label = null)
    {
        if (stroke == null) return null;
        var s = stroke; var t = target;
        stroke = null;
        if (s.Dabs.Count == 0) { if (live) Live.End(false); return null; }
        if (float.IsNaN(s.Target)) s.Target = 0;
        if (live) Live.End(true);
        if (forNow)
        {
            Live?.Added(t.Path, layer, -1, s, forNow: true);
            k.Playback(who, $"now terrain {s.Tool.ToString().ToLowerInvariant()} on {t.Name}");
            return null;
        }
        try { return k.Do(new TerrainStrokeEdit(t.Path, layer, -1, TerrainFile.StrokeToJson(s)), who, label ?? $"{s.Tool} {t.Name}"); }
        catch (CommandError) { if (live) Live.Reload(t.Path); throw; }
    }

    /// <summary>Throws the stroke being drawn away.</summary>
    public void Cancel()
    {
        if (stroke == null) return;
        stroke = null;
        if (live) Live.End(false);
    }

    // ---- the file ----

    internal static TerrainFile Read(Workspace w, string path)
    {
        try { return TerrainFile.Parse(File.ReadAllText(w.Abs(path)), path); }
        catch (Exception ex) when (ex is IOException or InvalidDataException or System.Text.Json.JsonException or InvalidOperationException) { throw new CommandError($"{path}: {ex.Message}"); }
    }

    internal static void Write(Workspace w, string path, TerrainFile f) => AtomicFile.Write(w.Abs(path), f.ToJson());   // never half a terrain file

    internal static string ToolOf(string strokeJson)
    {
        int i = strokeJson.IndexOf("\"tool\": \"", StringComparison.Ordinal);
        if (i < 0) return null;
        int a = i + 9, b = strokeJson.IndexOf('"', a);
        return b > a ? strokeJson[a..b].ToLowerInvariant() : null;
    }
}

public sealed partial class LiveBridge
{
    /// <summary>A terrain file's stroke, paint layer or detail map changed: the loaded terrain follows.</summary>
    static bool IsTerrain(Delta d) => d.Kind == DeltaKind.FileMoved && d.Path == d.OldPath && d.Field is "terrain stroke" or "terrain paint" or "terrain detail" or "terrain layer";

    HashSet<string> terrainRead;

    /// <summary>An entry that changed a terrain file's layers (a layer edit, a generator's group): the loaded terrain
    /// reads that file again, once, and the entry's other deltas for it are already in what it read.</summary>
    HashSet<string> TerrainReads(IReadOnlyList<Delta> deltas)
    {
        HashSet<string> read = null;
        foreach (var d in deltas)
            if (IsTerrain(d) && d.Field == "terrain layer" && (read ??= new()).Add(d.Path)) Runtime.System<ITerrainEditing>()?.Reload(d.Path);
        return read;
    }

    void TerrainFollow(Delta d)
    {
        var t = Runtime.System<ITerrainEditing>();
        if (t == null || terrainRead?.Contains(d.Path) == true) return;
        if (d.Field != "terrain stroke") { t.Reload(d.Path); return; }
        var at = d.New ?? d.Old;
        string layer = at.Get("layer").AsString;
        int index = (int)at.Get("index").AsNumber;
        if (d.New != null) t.Added(d.Path, layer, index, TerrainFile.StrokeFromJson(d.New.Get("stroke").ToJson()), forNow: false);
        else t.Removed(d.Path, layer, index, forNow: false);
    }
}

public sealed partial class CommandText
{
    static readonly Dictionary<string, TerrainTool> TerrainTools = Enum.GetValues<TerrainTool>().ToDictionary(t => t.ToString().ToLowerInvariant());

    /// <summary>
    /// <c>terrain &lt;tool&gt; &lt;terrain&gt; at (x, z) [(x, z) …] | along (x, z) (x, z) … [every m] [options]</c> — one
    /// stroke. Tools: raise, lower, smooth, flatten, set, paint, scatter, erase, detail (and terrace, roughen, sharpen,
    /// relax, grab, clone, erode). Options: <c>radius m</c>, <c>strength s</c>, <c>falloff 0..1</c> (0 a hard disc, 1
    /// soft from the centre), <c>pressure p</c>, <c>height h</c> (flatten, set), <c>layer "Name"</c> or
    /// <c>color #rrggbb</c> (paint), <c>kind "Name"</c> and <c>density n</c> (scatter: props per 100 m²; erase: a kind
    /// only), <c>map "Name"</c> and <c>density 0..1</c> (detail: 0 takes it away), <c>in "Edit layer"</c>.
    /// Also <c>terrain begin &lt;tool&gt; &lt;terrain&gt; [options]</c>, <c>terrain dab (x, z) [pressure]</c>,
    /// <c>terrain end</c>, <c>terrain cancel</c>; <c>terrain layers &lt;terrain&gt;</c>; <c>terrain layer &lt;terrain&gt;
    /// "Name" add | hide | show | opacity n | rename "New" | move n | delete</c>; <c>terrain stroke &lt;terrain&gt; "Layer"
    /// n delete | to "Layer" [n] | strength s | radius m</c>; <c>terrain paint-layer &lt;terrain&gt; "Name" color #rrggbb | picture
    /// "path" [tile m]</c>; <c>terrain detail-map &lt;terrain&gt; "Name" "picture" [channel n]</c>; <c>terrain strokes
    /// &lt;terrain&gt;</c>. <c>now terrain …</c>: the running game only (Live edit off).
    /// </summary>
    Answer Terrain(Scanner s, Who who, bool forNow)
    {
        var brush = k.Terrain;
        string w = s.Word().ToLowerInvariant();
        switch (w)
        {
            case "dab":
            {
                var v = s.Value(k);
                float p = s.AtEnd ? 1 : Num(s);
                s.End();
                if (!brush.Drawing) throw new CommandError("no stroke being drawn: terrain begin first");
                var (x, z) = XZ(v);
                brush.Dab(x, z, p);
                return Answer.Yes($"dab {brush.Stroke.Dabs.Count}");
            }
            case "end": { s.End(); var e = brush.End(); return Answer.Yes(e != null ? $"#{e.Seq} {e.Label}" : "done (for now)"); }
            case "cancel": { s.End(); brush.Cancel(); return Answer.Yes("stroke thrown away"); }
            case "strokes": { var t = brush.Find(s.Text()); s.End(); return Answer.Yes(Strokes(t)); }
            case "layers": { var t = brush.Find(s.Text()); s.End(); return Answer.Yes(Layers(t)); }
            case "layer": return EditLayer(s, who);
            case "stroke": return EditStroke(s, who);
            case "road": return Road(s, who);
            case "river": return River(s, who);
            case "woods": return Woods(s, who);
            case "paint-layer": return PaintLayer(s, who);
            case "detail-map": return DetailMap(s, who);
        }
        bool begin = w == "begin";
        if (begin) w = s.Word().ToLowerInvariant();
        if (!TerrainTools.TryGetValue(w, out var tool)) throw new CommandError($"no terrain tool \"{w}\" ({string.Join(", ", TerrainTools.Keys)})");
        var on = brush.Find(s.Text());
        var stroke = new TerrainStroke
        {
            Tool = tool, Radius = 8, Hardness = 0.5f, Target = tool == TerrainTool.Flatten ? float.NaN : tool == TerrainTool.Set ? float.NaN : tool == TerrainTool.Detail ? 1 : 0,
            Strength = tool switch { TerrainTool.Raise or TerrainTool.Lower => 0.5f, TerrainTool.Scatter or TerrainTool.Erase or TerrainTool.Detail or TerrainTool.Set => 1, _ => 0.5f },
            Density = tool == TerrainTool.Scatter ? 1 : 0,
        };
        var points = new List<(float x, float z)>();
        bool along = false;
        float every = 0, pressure = 1;
        string into = null;
        while (!s.AtEnd)
        {
            string o = s.Word().ToLowerInvariant();
            switch (o)
            {
                case "at" or "along":
                    along = o == "along";
                    while (s.PeekChar() == '(') points.Add(XZ(s.Value(k)));
                    if (points.Count == 0) throw new CommandError($"{o} takes (x, z) points");
                    break;
                case "every": every = Num(s); break;
                case "radius": stroke.Radius = Math.Max(0.1f, Num(s)); break;
                case "strength": stroke.Strength = Num(s); break;
                case "falloff": stroke.Hardness = 1 - Math.Clamp(Num(s), 0, 1); break;
                case "pressure": pressure = Num(s); break;
                case "height": stroke.Target = Num(s); break;
                case "layer": stroke.Paint = s.Text(); break;
                case "color" or "colour": stroke.Color = s.Value(k).AsString; break;
                case "kind": stroke.Kind = s.Text(); break;
                case "map": stroke.Kind = s.Text(); break;
                case "density": if (tool == TerrainTool.Detail) stroke.Target = Math.Clamp(Num(s), 0, 1); else stroke.Density = Num(s); break;
                case "step": stroke.Step = Num(s); break;
                case "in": into = s.Text(); break;
                default: throw new CommandError($"\"{o}\" isn't a terrain option (at, along, every, radius, strength, falloff, pressure, height, layer, color, kind, map, density, in)");
            }
        }
        if (tool == TerrainTool.Paint && stroke.Paint == null && stroke.Color == null) throw new CommandError("paint takes layer \"Name\" or color #rrggbb");
        if (tool == TerrainTool.Scatter && stroke.Kind == null) throw new CommandError("scatter takes kind \"Name\"");
        brush.Begin(on, stroke, who, into, forNow);
        if (begin)
        {
            if (points.Count > 0) throw new CommandError("terrain begin takes no points: terrain dab (x, z) for each");
            return Answer.Yes($"drawing {w} on {on.Name}");
        }
        if (points.Count == 0) { brush.Cancel(); throw new CommandError($"terrain {w} needs at (x, z) or along (x, z) (x, z)"); }
        if (!along) foreach (var (x, z) in points) brush.Dab(x, z, pressure);
        else
        {
            float step = every > 0 ? every : Math.Max(0.25f, stroke.Radius * 0.25f);
            brush.Dab(points[0].x, points[0].z, pressure);
            for (int i = 1; i < points.Count; i++)
            {
                var (ax, az) = points[i - 1]; var (bx, bz) = points[i];
                float len = MathF.Sqrt((bx - ax) * (bx - ax) + (bz - az) * (bz - az));
                int n = Math.Max(1, (int)MathF.Ceiling(len / step));
                for (int j = 1; j <= n; j++) brush.Dab(ax + (bx - ax) * j / n, az + (bz - az) * j / n, pressure);
            }
        }
        int dabs = brush.Stroke.Dabs.Count;
        var entry = brush.End();
        string what = $"{w} on {on.Name}, {dabs} dab{(dabs == 1 ? "" : "s")}";
        return Answer.Yes(entry != null ? $"#{entry.Seq} {what}" : what + " (for now: Stop puts it back)");
    }

    static float Num(Scanner s) => s.Value(null) is { Kind: ValueKind.Number } v ? (float)v.AsNumber : throw new CommandError("expected a number");

    static (float x, float z) XZ(Value v)
    {
        if (v.Kind != ValueKind.Array || v.Count is not (2 or 3)) throw new CommandError("a point is (x, z)");
        return v.Count == 2 ? ((float)v[0].AsNumber, (float)v[1].AsNumber) : ((float)v[0].AsNumber, (float)v[2].AsNumber);
    }

    Answer PaintLayer(Scanner s, Who who)
    {
        var on = k.Terrain.Find(s.Text());
        string name = s.Text();
        var m = new List<(string, Value)> { ("name", Value.Of(name)) };
        while (!s.AtEnd)
        {
            string o = s.Word().ToLowerInvariant();
            switch (o)
            {
                case "color" or "colour": m.Add(("color", Value.Of(s.Value(k).AsString))); break;
                case "picture": m.Add(("diffuse", Value.Of(s.Text()))); break;
                case "tile": { var t = Num(s); m.Add(("tileSize", Value.Array(new[] { Value.Of(t), Value.Of(t) }))); break; }
                default: throw new CommandError($"\"{o}\": a paint layer takes color #rrggbb or picture \"path\" [tile m]");
            }
        }
        var e = k.Do(new TerrainEntryEdit(on.Path, "paint", -1, Value.Object(m.ToArray())), who, $"Paint layer {name}");
        return Answer.Yes($"{(e != null ? $"#{e.Seq} " : "")}paint layer \"{name}\" on {on.Name}");
    }

    Answer DetailMap(Scanner s, Who who)
    {
        var on = k.Terrain.Find(s.Text());
        string name = s.Text(), map = s.Text();
        int channel = 0;
        if (!s.AtEnd)
        {
            if (s.Word() != "channel") throw new CommandError("detail-map <terrain> \"Name\" \"picture\" [channel r|g|b|a]");
            channel = s.Word() switch { "r" or "0" => 0, "g" or "1" => 1, "b" or "2" => 2, "a" or "3" => 3, var x => throw new CommandError($"no channel {x}") };
        }
        s.End();
        var entry = Value.Object(("name", Value.Of(name)), ("map", Value.Of(map)), ("channel", Value.Of(channel)));
        var e = k.Do(new TerrainEntryEdit(on.Path, "detail", -1, entry), who, $"Detail map {name}");
        return Answer.Yes($"{(e != null ? $"#{e.Seq} " : "")}detail map \"{name}\" on {on.Name}");
    }

    /// <summary><c>terrain layer &lt;terrain&gt; "Name" add | hide | show | opacity n | rename "New" | move n | delete</c>:
    /// an edit layer changed with its strokes kept (later layers apply over earlier ones; move 0 applies it first).</summary>
    Answer EditLayer(Scanner s, Who who)
    {
        var on = k.Terrain.Find(s.Text());
        string name = s.Text();
        string act = s.AtEnd ? throw new CommandError("terrain layer <terrain> \"Name\" add | hide | show | opacity n | rename \"New\" | move n | delete") : s.Word().ToLowerInvariant();
        TerrainLayerEdit c = act switch
        {
            "add" => new TerrainLayerEdit(on.Path, name, "layer", Value.ParseJson("{\"name\": \"\", \"opacity\": 1, \"strokes\": []}")),
            "hide" => new TerrainLayerEdit(on.Path, name, "visible", Value.False),
            "show" => new TerrainLayerEdit(on.Path, name, "visible", Value.True),
            "opacity" or "weight" => new TerrainLayerEdit(on.Path, name, "opacity", Value.Of(Num(s))),
            "rename" => new TerrainLayerEdit(on.Path, name, "name", Value.Of(s.Text())),
            "move" => new TerrainLayerEdit(on.Path, name, "index", Value.Of(Num(s))),
            "delete" => new TerrainLayerEdit(on.Path, name, "layer", Value.Null),
            _ => throw new CommandError($"\"{act}\": a layer takes add, hide, show, opacity n, rename \"New\", move n or delete"),
        };
        s.End();
        string label = act switch
        {
            "add" => $"Terrain layer {name}", "hide" => $"Hide layer {name}", "show" => $"Show layer {name}", "rename" => $"Rename layer {name}",
            "move" => $"Move layer {name}", "delete" => $"Delete layer {name}", _ => $"Layer {name} opacity",
        };
        var e = k.Do(c, who, label);
        return Answer.Yes($"#{e.Seq} {c.Describe(k.Workspace)}");
    }

    /// <summary><c>terrain stroke &lt;terrain&gt; "Layer" n delete | to "Other layer" [n] | strength s | radius m</c>: one
    /// kept stroke (n from 0 in its layer, as <c>terrain layers</c> lists them) taken out, moved to another layer (made
    /// if missing; at its end, or at n), or re-weighted.</summary>
    Answer EditStroke(Scanner s, Who who)
    {
        var on = k.Terrain.Find(s.Text());
        string layer = s.Text();
        int index = (int)Num(s);
        var f = TerrainBrush.Read(k.Workspace, on.Path);
        var l = f.Layers.Find(x => x.Name == layer) ?? throw new CommandError($"{on.Path} has no layer \"{layer}\"");
        if (index < 0 || index >= l.Strokes.Count) throw new CommandError($"layer \"{layer}\" has {l.Strokes.Count} strokes: no stroke {index}");
        var stroke = l.Strokes[index];
        string json = TerrainFile.StrokeToJson(stroke), tool = stroke.Tool.ToString().ToLowerInvariant();
        string act = s.Word().ToLowerInvariant();
        Command c; string label;
        switch (act)
        {
            case "delete":
                c = new TerrainStrokeEdit(on.Path, layer, index, null, expect: json); label = $"Delete {tool} stroke";
                break;
            case "to":
            {
                string other = s.Text();
                int at = s.AtEnd ? -1 : (int)Num(s);
                if (other == layer) throw new CommandError($"the stroke is in \"{layer}\" already");
                c = new Group($"Move {tool} stroke to {other}", [new TerrainStrokeEdit(on.Path, layer, index, null, expect: json), new TerrainStrokeEdit(on.Path, other, at, json)]);
                label = $"Move {tool} stroke to {other}";
                break;
            }
            case "strength" or "radius":
            {
                var changed = stroke.Clone();
                float v = Num(s);
                if (act == "strength") changed.Strength = v; else changed.Radius = Math.Max(0.1f, v);
                c = new Group($"Stroke {act}", [new TerrainStrokeEdit(on.Path, layer, index, null, expect: json), new TerrainStrokeEdit(on.Path, layer, index, TerrainFile.StrokeToJson(changed))]);
                label = $"{tool} stroke {act}";
                break;
            }
            default: throw new CommandError($"\"{act}\": a stroke takes delete, to \"Layer\" [n], strength s or radius m");
        }
        s.End();
        var e = k.Do(c, who, label);
        return Answer.Yes($"#{e.Seq} {label} ({on.Name}, layer \"{layer}\" stroke {index})");
    }

    string Layers(TerrainBrush.Target t)
    {
        var f = TerrainBrush.Read(k.Workspace, t.Path);
        if (f.Layers.Count == 0) return $"{t.Name} ({t.Path}): no edit layers";
        var sb = new StringBuilder($"{t.Name} ({t.Path}), applied in this order:");
        for (int i = 0; i < f.Layers.Count; i++)
        {
            var l = f.Layers[i];
            sb.Append($"\n  {i} \"{l.Name}\"{(l.Visible ? "" : " hidden")}, opacity {l.Opacity.ToString("0.##", CultureInfo.InvariantCulture)}: ");
            sb.Append(l.Strokes.Count == 0 ? "no strokes" : string.Join(", ", l.Strokes.Select((x, j) => $"{j} {x.Tool.ToString().ToLowerInvariant()}")));
        }
        return sb.ToString();
    }

    string Strokes(TerrainBrush.Target t)
    {
        var f = TerrainBrush.Read(k.Workspace, t.Path);
        var sb = new StringBuilder($"{t.Name} ({t.Path}): {f.Paint.Count} paint layer{(f.Paint.Count == 1 ? "" : "s")}, {f.Detail.Count} detail map{(f.Detail.Count == 1 ? "" : "s")}");
        foreach (var l in f.Layers)
        {
            sb.Append($"; {l.Name}{(l.Visible ? "" : " (hidden)")}: ");
            sb.Append(string.Join(", ", l.Strokes.GroupBy(x => x.Tool).Select(g => $"{g.Count()} {g.Key.ToString().ToLowerInvariant()}")));
        }
        return sb.ToString();
    }
}
