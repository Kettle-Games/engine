using System.Globalization;
using System.Text;
using Kettle.Terrain;

namespace Kettle.Kernel;

/// <summary>
/// The third terrain generator, woods: <c>terrain woods &lt;terrain&gt; in (x, z) (x, z) (x, z) … | along (x, z) …
/// [width m] [spacing m] [edge m] [trees "kind" …] [under "kind" … | under none] [clear m] [slope degrees]
/// [avoid "road mask"] [floor #rrggbb | floor none] [seed n] [in "Edit layer"]</c>: trees inside a polygon, or along a
/// path <c>width</c> metres wide.
/// <list type="bullet">
/// <item>Trees spaced as woods grow (Poisson-disc: none closer than the spacing there): <c>spacing</c> in the core,
/// tighter in groves where crowns overlap and looser between them, widening to 2.6 times towards the edge (over
/// <c>edge</c> metres), so the core is dense and the edges thin out; species in patches; sizes varied, younger and smaller at the edge; each turned its own way.</item>
/// <item>Undergrowth (bushes, ferns, logs: <c>under</c>) round the trees, more of it at the woods' edge.</item>
/// <item>Off roads and rivers by <c>clear</c> metres (their strokes, the scene's river water, and a game's road mask
/// named by <c>avoid</c>), and off slopes steeper than <c>slope</c>.</item>
/// <item>Grass grown under the trees (each detail map) and the ground painted a forest floor round them.</item>
/// </list>
/// Kinds are the game's own prop kinds (its prop field's: Bards' oak, birch, pine, …), picked by name when none are
/// given; a game without a prop field gets Kettle's (<see cref="Kettle.Render.Props"/>, an object "Woods") with its
/// tree and bush prefabs as kinds. Everything goes into an edit layer of its own ("Woods", "Woods 2", …): one History
/// entry, undone together.
/// </summary>
public sealed partial class CommandText
{
    static readonly string[] TreeWords = ["oak", "birch", "pine", "spruce", "willow", "fir", "maple", "beech", "ash", "elm", "tree"];
    static readonly string[] NotTreeWords = ["dead", "log", "stump", "root"];
    static readonly string[] UnderWords = ["bush", "shrub", "fern", "foxglove", "juniper", "mushroom", "stump", "log"];

    Answer Woods(Scanner s, Who who)
    {
        var on = k.Terrain.Find(s.Text());
        var polygon = new List<(float x, float z)>();
        var along = new List<(float x, float z)>();
        float width = 30, spacing = 6, edge = -1, clear = 4, slope = 35;
        string into = null, avoid = null, floor = "#4A4A2C";
        int seed = 1;
        List<string> trees = null, under = null;
        List<string> Names()
        {
            var names = new List<string>();
            while (!s.AtEnd && s.PeekChar() == '"') names.Add(s.Text());
            return names;
        }
        while (!s.AtEnd)
        {
            string o = s.Word().ToLowerInvariant();
            switch (o)
            {
                case "in" when s.PeekChar() == '(':
                    while (s.PeekChar() == '(') polygon.Add(XZ(s.Value(k)));
                    break;
                case "in": into = s.Text(); break;
                case "along":
                    while (s.PeekChar() == '(') along.Add(XZ(s.Value(k)));
                    break;
                case "width": width = Math.Max(4, Num(s)); break;
                case "spacing": spacing = Math.Max(1.5f, Num(s)); break;
                case "edge": edge = Math.Max(0, Num(s)); break;
                case "clear": clear = Math.Max(0, Num(s)); break;
                case "slope": slope = Math.Clamp(Num(s), 1, 89); break;
                case "seed": seed = (int)Num(s); break;
                case "avoid": avoid = s.Text(); break;
                case "floor":
                    floor = s.PeekChar() == '#' ? s.Value(k).AsString : s.Word();
                    if (floor == "none") floor = null;
                    break;
                case "trees": trees = Names(); break;
                case "under":
                    if (s.PeekChar() != '"') { if (s.Word() != "none") throw new CommandError("under \"kind\" … or under none"); under = []; }
                    else under = Names();
                    break;
                default: throw new CommandError($"\"{o}\" isn't a woods option (in, along, width, spacing, edge, trees, under, clear, slope, avoid, floor, seed, in \"layer\")");
            }
        }
        if (polygon.Count > 0 && along.Count > 0) throw new CommandError("woods grow in a polygon or along a path, not both");
        if (polygon.Count is > 0 and < 3) throw new CommandError("a woods' polygon has three or more (x, z) corners");
        if (polygon.Count == 0 && along.Count < 2) throw new CommandError("woods grow in (x, z) (x, z) (x, z) … (a polygon) or along (x, z) (x, z) … (a path)");
        var sys = k.Live?.Runtime.System<ITerrainEditing>();
        if (sys == null || !sys.Loaded(on.Path)) throw new CommandError($"{on.Name} isn't loaded: woods read the ground they grow on (open its scene)");
        var terrain = sys;
        var f = TerrainBrush.Read(k.Workspace, on.Path);
        if (into == null)
        {
            into = "Woods";
            for (int n = 2; f.Layers.Any(l => l.Name == into); n++) into = "Woods " + n.ToString(CultureInfo.InvariantCulture);
        }
        else if (f.Layers.Any(l => l.Name == into)) throw new CommandError($"{on.Path} has a layer \"{into}\" already: woods make their own");

        // ---- the kinds: the game's prop field's, or prefabs into Kettle's own Props ----
        var have = sys.PropKinds.ToList();
        var commands = new List<Command> { new TerrainLayerEdit(on.Path, into, "layer", Value.ParseJson("{\"name\": \"\", \"opacity\": 1, \"strokes\": []}")) };
        var prefabs = new List<(string name, string path)>();   // kinds Kettle's Props must have
        string Kind(string given)
        {
            if (have.Contains(given)) return given;
            if (Runtime.IsPrefabPath(given))
            {
                string n = Path.GetFileName(given)[..^".prefab.json".Length];
                if (k.Workspace.Files.Get(given) == null && !System.IO.File.Exists(Path.Combine(k.Workspace.Root ?? ".", given))) throw new CommandError($"no prefab {given}");
                if (!prefabs.Any(p => p.name == n)) prefabs.Add((n, given));
                return n;
            }
            throw new CommandError($"no prop kind \"{given}\" ({(have.Count > 0 ? string.Join(", ", have) : "this game has no prop field: name prefabs, \"prefabs/pine.prefab.json\"")})");
        }
        static bool Like(string name, string[] words, string[] not = null)
        {
            string l = name.ToLowerInvariant();
            return words.Any(l.Contains) && (not == null || !not.Any(l.Contains));
        }
        List<string> treeKinds, underKinds;
        if (have.Count > 0 || trees != null && trees.All(t => !Runtime.IsPrefabPath(t)))
        {
            treeKinds = trees?.Select(Kind).ToList() ?? have.Where(n => Like(n, TreeWords, NotTreeWords)).ToList();
            underKinds = under?.Select(Kind).ToList() ?? have.Where(n => Like(n, UnderWords)).ToList();
        }
        else
        {
            // no prop field: the project's own prefabs by their names
            var all = k.Workspace.Files.All.Select(e => e.Path).Where(Runtime.IsPrefabPath).OrderBy(p => p, StringComparer.Ordinal).ToList();
            string Stem(string p) => Path.GetFileName(p)[..^".prefab.json".Length];
            treeKinds = (trees ?? all.Where(p => Like(Stem(p), TreeWords, NotTreeWords)).ToList()).Select(Kind).ToList();
            underKinds = (under ?? all.Where(p => Like(Stem(p), UnderWords)).ToList()).Select(Kind).ToList();
        }
        if (treeKinds.Count == 0) throw new CommandError($"no tree kinds to grow (name them: trees \"oak\" \"birch\"; the game has {(have.Count > 0 ? string.Join(", ", have) : "no prop field and no tree prefabs")})");

        // ---- where: inside the polygon (or the path's band), how far in from its edge ----
        var poly = polygon.Select(p => (x: p.x - on.Corner.X, z: p.z - on.Corner.Z)).ToList();
        var path = along.Count > 0 ? Curve(along.Select(p => (x: p.x - on.Corner.X, z: p.z - on.Corner.Z)).ToList(), 2) : null;
        float minX, minZ, maxX, maxZ;
        var outline = path ?? poly;
        float reach = path != null ? width / 2 : 0;
        minX = outline.Min(p => p.x) - reach; maxX = outline.Max(p => p.x) + reach;
        minZ = outline.Min(p => p.z) - reach; maxZ = outline.Max(p => p.z) + reach;
        if (edge < 0) edge = Math.Clamp(Math.Min(maxX - minX, maxZ - minZ) / 4, 4, 20);
        float Inside(float x, float z)   // metres in from the edge (negative: outside)
        {
            if (path != null) return width / 2 - DistanceToLine(path, x, z, closed: false);
            float d = DistanceToLine(poly, x, z, closed: true);
            return InPolygon(poly, x, z) ? d : -d;
        }

        // ---- what's in the way: roads, rivers and the water's banks, a game's road mask, steep ground ----
        var keepOff = new List<(List<(float x, float z)> line, float half)>();
        foreach (var l in f.Layers)
        {
            if (!l.Visible || l.Opacity < 0.5f) continue;
            bool roadLayer = l.Name.StartsWith("Road", StringComparison.OrdinalIgnoreCase);
            foreach (var st in l.Strokes)
            {
                bool off = st.Tool is TerrainTool.Road or TerrainTool.Erase
                    || st.Tool == TerrainTool.Detail && st.Target <= 0
                    || roadLayer && st.Tool == TerrainTool.Paint;
                if (off && st.Dabs.Count > 0) keepOff.Add((st.Dabs.Select(d => (d.X, d.Z)).ToList(), Math.Max(0.5f, st.Radius)));
            }
        }
        foreach (var o in k.Scene.Objects)
            foreach (var c in o.Components)
            {
                if (c.Type != "River" || c.Get("points") is not { Kind: ValueKind.Array } pts || pts.Count == 0) continue;
                var at = o.Components.FirstOrDefault(x => x.Type == "Transform")?.Get("localPosition");
                float ox = at is { Kind: ValueKind.Array, Count: 3 } ? (float)at[0].AsNumber : 0, oz = at is { Kind: ValueKind.Array, Count: 3 } ? (float)at[2].AsNumber : 0;
                float half = c.Get("widths") is { Kind: ValueKind.Array, Count: > 0 } ws ? (float)Enumerable.Range(0, ws.Count).Max(i => ws[i].AsNumber) / 2 : 2;
                var line = new List<(float x, float z)>();
                for (int i = 0; i < pts.Count; i++) line.Add(((float)pts[i][0].AsNumber + ox - on.Corner.X, (float)pts[i][2].AsNumber + oz - on.Corner.Z));
                keepOff.Add((line, half));
            }
        float cell = Math.Max(f.Size.X, f.Size.Z) / Math.Max(1, f.Resolution - 1);
        float tanSlope = MathF.Tan(slope * MathF.PI / 180), probe = Math.Max(1, cell);
        int steep = 0, blocked = 0;
        bool Ground(float x, float z, float margin)
        {
            foreach (var (line, half) in keepOff)
                if (DistanceToLine(line, x, z, closed: false) < half + margin) { blocked++; return false; }
            if (avoid != null && terrain != null)
            {
                float red = terrain.RoadMaskAt(on.Path, avoid, x, z);
                if (!float.IsNaN(red) && red * 12 < margin + 4) { blocked++; return false; }   // the road command's span 12, inside 4
            }
            float h = sys.Height(on.Path, x, z);
            float hx = sys.Height(on.Path, x + probe, z) - sys.Height(on.Path, x - probe, z);
            float hz = sys.Height(on.Path, x, z + probe) - sys.Height(on.Path, x, z - probe);
            if (float.IsNaN(h) || float.IsNaN(hx) || float.IsNaN(hz)) return false;
            if (MathF.Sqrt(hx * hx + hz * hz) / (2 * probe) > tanSlope) { steep++; return false; }
            return true;
        }

        // ---- the trees: dart throwing, the spacing wider at the edge and in slow patches ----
        uint rng = (uint)seed * 0x9E3779B9u + 0x7F4A7C15u;
        float Next() { rng ^= rng << 13; rng ^= rng >> 17; rng ^= rng << 5; return (rng >> 8) / 16777216f; }
        // the spacing here: the given one in the core, up to 2.6 times it at the edge; tighter in groves (16 m noise:
        // crowns overlapping) and looser between them, a little in broad patches (40 m) too; never under 0.65 of it
        float Spacing(float x, float z, float inside)
        {
            float core = Smooth(Math.Clamp(inside / Math.Max(edge, 0.01f), 0, 1));
            float grove = Noise(x / 16, z / 16, seed + 7), patch = Noise(x / 40, z / 40, seed);
            return spacing * (1 + 1.6f * (1 - core)) * (0.72f + 0.56f * (1 - grove)) * (0.9f + 0.2f * (1 - patch));
        }
        var placed = new List<(float x, float z, float r, int kind, float size)>();
        var grid = new Dictionary<(int, int), List<int>>();
        float rMax = spacing * 2.6f * 1.28f * 1.1f;
        (int, int) Key(float x, float z) => ((int)MathF.Floor(x / spacing), (int)MathF.Floor(z / spacing));
        bool Free(float x, float z, float r)
        {
            int span = (int)MathF.Ceiling(rMax / spacing);
            var (cx, cz) = Key(x, z);
            for (int gx = cx - span; gx <= cx + span; gx++)
                for (int gz = cz - span; gz <= cz + span; gz++)
                {
                    if (!grid.TryGetValue((gx, gz), out var list)) continue;
                    foreach (int i in list)
                    {
                        var q = placed[i];
                        float need = (r + q.r) / 2, dx = q.x - x, dz = q.z - z;
                        if (dx * dx + dz * dz < need * need) return false;
                    }
                }
            return true;
        }
        float area = (maxX - minX) * (maxZ - minZ);
        int tries = (int)Math.Min(400_000, area / (spacing * spacing) * 14);
        for (int i = 0; i < tries; i++)
        {
            float x = minX + Next() * (maxX - minX), z = minZ + Next() * (maxZ - minZ);
            float inside = Inside(x, z);
            if (inside < 0.5f) continue;
            float r = Spacing(x, z, inside);
            if (!Free(x, z, r) || !Ground(x, z, clear)) continue;
            // the species in patches (a slow noise each, the highest wins), the size younger towards the edge
            int kind = 0; float best = float.MinValue;
            for (int t = 0; t < treeKinds.Count; t++)
            {
                float v = Noise(x / 55 + t * 17.3f, z / 55 - t * 9.1f, seed + 31 * (t + 1)) + Next() * 0.25f;
                if (v > best) { best = v; kind = t; }
            }
            float core = Smooth(Math.Clamp(inside / Math.Max(edge, 0.01f), 0, 1));
            float size = (0.72f + 0.2f * core) * (0.85f + 0.4f * Next());
            grid.TryAdd(Key(x, z), new List<int>());
            grid[Key(x, z)].Add(placed.Count);
            placed.Add((x, z, r, kind, size));
        }
        if (placed.Count == 0) throw new CommandError($"no room for trees there ({steep} places too steep, {blocked} on roads or rivers)");

        // ---- the undergrowth: round the trees, more at the woods' edge, not on a trunk ----
        var underPlaced = new List<(float x, float z, int kind, float size)>();
        if (underKinds.Count > 0)
        {
            float us = Math.Max(2, spacing * 0.7f);
            int uTries = (int)Math.Min(300_000, area / (us * us) * 6);
            var ugrid = new Dictionary<(int, int), List<int>>();
            (int, int) UKey(float x, float z) => ((int)MathF.Floor(x / us), (int)MathF.Floor(z / us));
            int most = Math.Max(1, (int)(placed.Count * 0.6f));   // about one for every other tree or so
            for (int i = 0; i < uTries && underPlaced.Count < most; i++)
            {
                float x = minX + Next() * (maxX - minX), z = minZ + Next() * (maxZ - minZ);
                float inside = Inside(x, z);
                if (inside < 0.3f) continue;
                float margin = 1 - Smooth(Math.Clamp(inside / Math.Max(edge, 0.01f), 0, 1));   // 1 at the edge
                if (Next() > 0.12f + 0.45f * margin) continue;
                // near a tree, but not on its trunk
                bool near = false, onTrunk = false;
                var (cx, cz) = Key(x, z);
                for (int gx = cx - 2; gx <= cx + 2 && !onTrunk; gx++)
                    for (int gz = cz - 2; gz <= cz + 2 && !onTrunk; gz++)
                        if (grid.TryGetValue((gx, gz), out var list))
                            foreach (int t in list)
                            {
                                float dx = placed[t].x - x, dz = placed[t].z - z, d2 = dx * dx + dz * dz;
                                if (d2 < 1.6f * 1.6f) { onTrunk = true; break; }
                                if (d2 < spacing * spacing * 1.2f) near = true;
                            }
                if (onTrunk || !near && margin < 0.5f) continue;
                var (ux, uz) = UKey(x, z);
                bool free = true;
                for (int gx = ux - 1; gx <= ux + 1 && free; gx++)
                    for (int gz = uz - 1; gz <= uz + 1 && free; gz++)
                        if (ugrid.TryGetValue((gx, gz), out var list))
                            foreach (int t in list)
                            {
                                float dx = underPlaced[t].x - x, dz = underPlaced[t].z - z;
                                if (dx * dx + dz * dz < us * us) { free = false; break; }
                            }
                if (!free || !Ground(x, z, clear * 0.75f)) continue;
                int kind = 0; float best = float.MinValue;
                for (int t = 0; t < underKinds.Count; t++)
                {
                    float v = Noise(x / 25 + t * 7.7f, z / 25 + t * 3.3f, seed + 101 * (t + 1)) + Next() * 0.35f;
                    if (v > best) { best = v; kind = t; }
                }
                ugrid.TryAdd((ux, uz), new List<int>());
                ugrid[(ux, uz)].Add(underPlaced.Count);
                underPlaced.Add((x, z, kind, 0.7f + 0.5f * Next()));
            }
        }

        // ---- the strokes: one a kind, a dab a prop (its pressure its size) ----
        var strokes = new List<TerrainStroke>();
        float soft = Math.Min(spacing * 0.8f, Math.Max(1, clear * 0.9f));   // under the trees, never reaching a road or river
        if (floor != null)
        {
            var paint = new TerrainStroke { Tool = TerrainTool.Paint, Radius = soft, Strength = 0.4f, Hardness = 0.15f, Color = floor };
            foreach (var p in placed) paint.Dabs.Add(new TerrainDab { X = p.x, Z = p.z, P = 1 });
            strokes.Add(paint);
        }
        foreach (var m in f.Detail)
        {
            var grass = new TerrainStroke { Tool = TerrainTool.Detail, Radius = soft, Strength = 0.6f, Hardness = 0.3f, Target = 1, Kind = m.Name };
            foreach (var p in placed) grass.Dabs.Add(new TerrainDab { X = p.x, Z = p.z, P = 1 });
            strokes.Add(grass);
        }
        void Props(List<string> kinds, IEnumerable<(float x, float z, int kind, float size)> props)
        {
            for (int t = 0; t < kinds.Count; t++)
            {
                var st = new TerrainStroke { Tool = TerrainTool.Scatter, Radius = 0, Strength = 1, Hardness = 1, Density = 1, Kind = kinds[t] };
                foreach (var p in props) if (p.kind == t) st.Dabs.Add(new TerrainDab { X = MathF.Round(p.x, 2), Z = MathF.Round(p.z, 2), P = MathF.Round(p.size, 3) });
                if (st.Dabs.Count > 0) strokes.Add(st);
            }
        }
        Props(treeKinds, placed.Select(p => (p.x, p.z, p.kind, p.size)));
        Props(underKinds, underPlaced);

        // Kettle's own prop field, when the kinds are prefabs: the scene's "Woods" object if it has one, given the kinds
        // it lacks, or a new one
        string fieldNote = "";
        if (prefabs.Count > 0)
        {
            ObjectData holder = null; ComponentData field = null;
            foreach (var o in k.Scene.Objects)
                foreach (var c in o.Components)
                    if (c.Type == "Props" && holder == null) { holder = o; field = c; }
            if (field == null)
            {
                var snap = new Snapshot { Id = ObjectId.New(), Name = "Woods" };
                snap.Components.Add(new ComponentData { Type = "Transform", Id = ObjectId.New() });
                var props = new ComponentData { Type = "Props", Id = ObjectId.New() };
                props.Fields.Add(new("kinds", KindsJson(prefabs)));
                snap.Components.Add(props);
                commands.Add(new CreateObject(k.ActiveScene, snap, ObjectId.None));
                fieldNote = $", into Woods #{snap.Id}";
            }
            else
            {
                var had = new List<(string name, string path)>();
                if (field.Get("kinds") is { Kind: ValueKind.Array } ks)
                    for (int i = 0; i < ks.Count; i++) had.Add((ks[i].Get("name")?.AsString ?? "", ks[i].Get("prefab")?.AsString ?? ""));
                var missing = prefabs.Where(p => !had.Any(h => h.name == p.name)).ToList();
                if (missing.Count > 0) commands.Add(new SetField(k.ActiveScene, holder.Id, field.Id, "kinds", KindsJson(had.Concat(missing).ToList())));
                fieldNote = $", into {holder.Name} #{holder.Id}";
            }
        }
        foreach (var st in strokes) commands.Add(new TerrainStrokeEdit(on.Path, into, -1, TerrainFile.StrokeToJson(st)));

        string label = $"Woods of {placed.Count} trees on {on.Name}";
        var e = k.Do(new Group(label, commands), who, label);
        var counts = string.Join(", ", treeKinds.Select((n, t) => $"{placed.Count(p => p.kind == t)} {n}").Concat(underKinds.Select((n, t) => $"{underPlaced.Count(p => p.kind == t)} {n}")));
        return Answer.Yes($"#{e.Seq} woods on {on.Name}: {placed.Count} trees and {underPlaced.Count} undergrowth ({counts}), in layer \"{into}\"{fieldNote}; kept off {keepOff.Count} roads and rivers{(avoid != null ? " and the road mask" : "")} ({blocked} places), {steep} places too steep{(f.Detail.Count > 0 ? ", grass grown under them" : "")}{(floor != null ? ", a forest floor painted" : "")}");
    }

    static Value KindsJson(List<(string name, string path)> kinds)
    {
        var sb = new StringBuilder("[");
        for (int i = 0; i < kinds.Count; i++)
        {
            if (i > 0) sb.Append(", ");
            sb.Append("{\"name\": ").Append(Value.Of(kinds[i].name).ToJson()).Append(", \"prefab\": ").Append(Value.Of(kinds[i].path).ToJson()).Append('}');
        }
        return Value.ParseJson(sb.Append(']').ToString());
    }

    static float Smooth(float t) => t * t * (3 - 2 * t);

    /// <summary>Smooth value noise, 0..1, about one feature a unit.</summary>
    static float Noise(float x, float z, int seed)
    {
        int ix = (int)MathF.Floor(x), iz = (int)MathF.Floor(z);
        float fx = Smooth(x - ix), fz = Smooth(z - iz);
        float H(int a, int b)
        {
            uint h = (uint)a * 0x8DA6B343u ^ (uint)b * 0xD8163841u ^ (uint)seed * 0xCB1AB31Fu;
            h ^= h >> 13; h *= 0x5BD1E995u; h ^= h >> 15;
            return (h & 0xFFFFFF) / 16777215f;
        }
        float a0 = H(ix, iz) + (H(ix + 1, iz) - H(ix, iz)) * fx;
        float a1 = H(ix, iz + 1) + (H(ix + 1, iz + 1) - H(ix, iz + 1)) * fx;
        return a0 + (a1 - a0) * fz;
    }

    static float DistanceToLine(List<(float x, float z)> line, float x, float z, bool closed)
    {
        float best = float.MaxValue;
        int n = line.Count;
        if (n == 1) return MathF.Sqrt((line[0].x - x) * (line[0].x - x) + (line[0].z - z) * (line[0].z - z));
        for (int i = 0; i < (closed ? n : n - 1); i++)
        {
            var a = line[i]; var b = line[(i + 1) % n];
            float dx = b.x - a.x, dz = b.z - a.z, len2 = dx * dx + dz * dz;
            float t = len2 > 0 ? Math.Clamp(((x - a.x) * dx + (z - a.z) * dz) / len2, 0, 1) : 0;
            float px = a.x + dx * t - x, pz = a.z + dz * t - z;
            best = Math.Min(best, px * px + pz * pz);
        }
        return MathF.Sqrt(best);
    }

    static bool InPolygon(List<(float x, float z)> poly, float x, float z)
    {
        bool inside = false;
        for (int i = 0, j = poly.Count - 1; i < poly.Count; j = i++)
            if ((poly[i].z > z) != (poly[j].z > z) && x < (poly[j].x - poly[i].x) * (z - poly[i].z) / (poly[j].z - poly[i].z) + poly[i].x)
                inside = !inside;
        return inside;
    }
}
