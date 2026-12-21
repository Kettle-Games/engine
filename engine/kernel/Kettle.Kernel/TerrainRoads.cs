using System.Globalization;
using Kettle.Terrain;

namespace Kettle.Kernel;

/// <summary>
/// The first terrain generator, a road: <c>terrain road &lt;terrain&gt; along (x, z) (x, z) … [width m] [shoulder m]
/// [grade m] [color #rrggbb | layer "Paint layer"] [mask "picture" [inside m] [span m]] [in "Edit layer"]</c>. A smooth curve (Catmull-Rom) through the
/// points; the ground along it read from the running terrain and evened out over <c>grade</c> metres; then, into an edit
/// layer of its own ("Road", "Road 2", …), set strokes a few metres long, each a plane level across the road and
/// sloping along it, blending into the ground over the shoulder, and a paint stroke down the middle. One History entry
/// (undo takes the road away), and the road is an ordinary layer after: hide it, fade it, move it, delete it, or edit
/// its strokes. With a <c>mask</c>, the road is drawn into a game's road mask too (a road stroke: the picture its terrain
/// shader draws road surfaces from, red the distance to a road's edge, <c>inside</c> metres in at 0 and <c>span</c>
/// metres over 0..1), so up close it looks like the game's own roads. A terrain with grass (detail maps) has it mown
/// off the road.
/// </summary>
public sealed partial class CommandText
{
    Answer Road(Scanner s, Who who)
    {
        var on = k.Terrain.Find(s.Text());
        var points = new List<(float x, float z)>();
        float width = 4, shoulder = -1, grade = 24;
        string color = null, paint = null, into = null, mask = null;
        float inside = 4, span = 12;
        while (!s.AtEnd)
        {
            string o = s.Word().ToLowerInvariant();
            switch (o)
            {
                case "along":
                    while (s.PeekChar() == '(') points.Add(XZ(s.Value(k)));
                    break;
                case "width": width = Math.Max(0.5f, Num(s)); break;
                case "shoulder": shoulder = Math.Max(0, Num(s)); break;
                case "grade": grade = Math.Max(0, Num(s)); break;
                case "color" or "colour": color = s.Value(k).AsString; break;
                case "layer": paint = s.Text(); break;
                case "in": into = s.Text(); break;
                case "mask": mask = s.Text(); break;
                case "inside": inside = Math.Max(0, Num(s)); break;
                case "span": span = Math.Max(0.5f, Num(s)); break;
                default: throw new CommandError($"\"{o}\" isn't a road option (along, width, shoulder, grade, color, layer, mask, inside, span, in)");
            }
        }
        if (points.Count < 2) throw new CommandError("a road goes along two or more (x, z) points");
        if (shoulder < 0) shoulder = width;
        var t = k.Live?.Runtime.System<ITerrainEditing>();
        if (t == null || !t.Loaded(on.Path)) throw new CommandError($"{on.Name} isn't loaded: a road reads the ground it crosses (open its scene)");
        var f = TerrainBrush.Read(k.Workspace, on.Path);
        if (into == null)
        {
            into = "Road";
            for (int n = 2; f.Layers.Any(l => l.Name == into); n++) into = "Road " + n.ToString(CultureInfo.InvariantCulture);
        }
        else if (f.Layers.Any(l => l.Name == into)) throw new CommandError($"{on.Path} has a layer \"{into}\" already: a road makes its own");

        // the curve, in terrain-local metres, a sample every quarter of the road's width
        float step = Math.Clamp(width / 4, 0.5f, 4);
        var local = points.Select(p => (x: p.x - on.Corner.X, z: p.z - on.Corner.Z)).ToList();
        var path = Curve(local, step);
        // the ground under it, evened out over the grade's length (a moving average, twice: no kinks where it starts)
        var ground = path.Select(p => t.Height(on.Path, p.x, p.z)).ToArray();
        if (ground.Any(float.IsNaN)) throw new CommandError("the road leaves the terrain");
        var h = ground;
        int half = (int)MathF.Round(grade / 2 / step);
        for (int pass = 0; pass < 2 && half > 0; pass++) h = Average(h, half);

        // set strokes a few metres long: level across, sloping along, the hard core the road and the soft edge the shoulder
        // (a deep cut or fill gets a wider shoulder: its banks no steeper than about 1 in 2.5)
        int every = Math.Max(2, (int)MathF.Round(Math.Max(6, width * 1.5f) / step));
        var strokes = new List<TerrainStroke>();
        for (int a = 0; a < path.Count - 1; a += every)
        {
            int b = Math.Min(path.Count - 1, a + every);
            float dx = path[b].x - path[a].x, dz = path[b].z - path[a].z, len = MathF.Sqrt(dx * dx + dz * dz);
            if (len < 1e-3f) continue;
            float slope = (h[b] - h[a]) / len, deep = 0;
            for (int i = a; i <= b; i++) deep = Math.Max(deep, MathF.Abs(h[i] - ground[i]));
            float radius = width / 2 + Math.Max(shoulder, deep * 2.5f), hardness = width / 2 / radius;
            var st = new TerrainStroke { Tool = TerrainTool.Set, Radius = radius, Strength = 1, Hardness = hardness, Target = h[a], PlaneX = slope * dx / len, PlaneZ = slope * dz / len };
            for (int i = a; i <= b; i++) st.Dabs.Add(new TerrainDab { X = path[i].x, Z = path[i].z, P = 1 });
            strokes.Add(st);
        }
        var surface = new TerrainStroke { Tool = TerrainTool.Paint, Radius = width / 2 + width * 0.15f, Strength = 0.9f, Hardness = 0.7f, Paint = paint, Color = paint == null ? color ?? "#8C6A48" : null };
        foreach (var p in path) surface.Dabs.Add(new TerrainDab { X = p.x, Z = p.z, P = 1 });
        strokes.Add(surface);
        // the terrain's grass (its detail maps) mown off the road
        foreach (var m in f.Detail)
        {
            var mow = new TerrainStroke { Tool = TerrainTool.Detail, Radius = width / 2 + 0.5f, Strength = 1, Hardness = 0.8f, Target = 0, Kind = m.Name };
            foreach (var p in path) mow.Dabs.Add(new TerrainDab { X = p.x, Z = p.z, P = 1 });
            strokes.Add(mow);
        }
        if (mask != null)
        {
            var road = new TerrainStroke { Tool = TerrainTool.Road, Radius = width / 2, Strength = 1, Hardness = 1, Target = inside, Step = span, Kind = mask };
            foreach (var p in path) road.Dabs.Add(new TerrainDab { X = p.x, Z = p.z, P = 1 });
            strokes.Add(road);
        }

        var commands = new List<Command> { new TerrainLayerEdit(on.Path, into, "layer", Value.ParseJson("{\"name\": \"\", \"opacity\": 1, \"strokes\": []}")) };
        foreach (var st in strokes) commands.Add(new TerrainStrokeEdit(on.Path, into, -1, TerrainFile.StrokeToJson(st)));
        float length = 0;
        for (int i = 1; i < path.Count; i++) length += MathF.Sqrt((path[i].x - path[i - 1].x) * (path[i].x - path[i - 1].x) + (path[i].z - path[i - 1].z) * (path[i].z - path[i - 1].z));
        string label = $"Road {length:F0} m on {on.Name}";
        var e = k.Do(new Group(label, commands), who, label);
        return Answer.Yes($"#{e.Seq} road on {on.Name}: {length:F0} m, {width:0.#} m wide, in layer \"{into}\" ({strokes.Count(x => x.Tool == TerrainTool.Set)} set strokes, a paint stroke{(f.Detail.Count > 0 ? ", its grass mown" : "")}{(mask != null ? ", its mask" : "")})");
    }

    /// <summary>A Catmull-Rom curve through the points (the ends repeated), a sample every <paramref name="step"/> metres
    /// or so, the points themselves included.</summary>
    static List<(float x, float z)> Curve(List<(float x, float z)> p, float step)
    {
        var o = new List<(float x, float z)> { p[0] };
        for (int i = 0; i < p.Count - 1; i++)
        {
            var p0 = p[Math.Max(0, i - 1)]; var p1 = p[i]; var p2 = p[i + 1]; var p3 = p[Math.Min(p.Count - 1, i + 2)];
            float len = MathF.Sqrt((p2.x - p1.x) * (p2.x - p1.x) + (p2.z - p1.z) * (p2.z - p1.z));
            int n = Math.Max(1, (int)MathF.Ceiling(len / step));
            for (int j = 1; j <= n; j++)
            {
                float u = j / (float)n, u2 = u * u, u3 = u2 * u;
                float C(float a, float b, float c, float d) => 0.5f * (2 * b + (-a + c) * u + (2 * a - 5 * b + 4 * c - d) * u2 + (-a + 3 * b - 3 * c + d) * u3);
                o.Add((C(p0.x, p1.x, p2.x, p3.x), C(p0.z, p1.z, p2.z, p3.z)));
            }
        }
        return o;
    }

    static float[] Average(float[] h, int half)
    {
        var o = new float[h.Length];
        for (int i = 0; i < h.Length; i++)
        {
            int a = Math.Max(0, i - half), b = Math.Min(h.Length - 1, i + half);
            double sum = 0;
            for (int j = a; j <= b; j++) sum += h[j];
            o[i] = (float)(sum / (b - a + 1));
        }
        return o;
    }
}
