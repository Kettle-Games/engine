using System.Globalization;
using System.Text;
using Kettle.Terrain;

namespace Kettle.Kernel;

/// <summary>
/// The second terrain generator, a river: <c>terrain river &lt;terrain&gt; along (x, z) (x, z) … [width m] [depth m]
/// [bank m] [water "material"] [color #rrggbb] [in "Edit layer"]</c>, the points given from its source downstream.
/// <list type="bullet">
/// <item>A smooth curve (Catmull-Rom) through the points.</item>
/// <item>A surface that only ever falls: under the ground it runs through by a lip, never above the water upstream.</item>
/// <item>Into an edit layer of its own ("River", "River 2", …): set strokes that carve a channel to <c>depth</c> under
/// the surface, its banks blending into the ground over <c>bank</c> metres. A paint stroke darkens the wet bed and
/// banks, and grass (detail maps) is mown off it.</item>
/// <item>An object with a <see cref="Kettle.Render.River"/>: the water's ribbon, at the surface, drawn with the
/// <c>water</c> material (one on "Kettle/Water" looks like the game's water).</item>
/// </list>
/// One History entry: undo takes the channel and the water away together.
/// </summary>
public sealed partial class CommandText
{
    Answer River(Scanner s, Who who)
    {
        var on = k.Terrain.Find(s.Text());
        var points = new List<(float x, float z)>();
        float width = 6, depth = 1.5f, bank = -1;
        string water = null, color = null, into = null;
        while (!s.AtEnd)
        {
            string o = s.Word().ToLowerInvariant();
            switch (o)
            {
                case "along":
                    while (s.PeekChar() == '(') points.Add(XZ(s.Value(k)));
                    break;
                case "width": width = Math.Max(1, Num(s)); break;
                case "depth": depth = Math.Max(0.2f, Num(s)); break;
                case "bank": bank = Math.Max(0.5f, Num(s)); break;
                case "water": water = s.Text(); break;
                case "color" or "colour": color = s.Value(k).AsString; break;
                case "in": into = s.Text(); break;
                default: throw new CommandError($"\"{o}\" isn't a river option (along, width, depth, bank, water, color, in)");
            }
        }
        if (points.Count < 2) throw new CommandError("a river runs along two or more (x, z) points, from its source down");
        if (bank < 0) bank = width;
        var t = k.Live?.Runtime.System<ITerrainEditing>();
        if (t == null || !t.Loaded(on.Path)) throw new CommandError($"{on.Name} isn't loaded: a river reads the ground it runs through (open its scene)");
        var f = TerrainBrush.Read(k.Workspace, on.Path);
        if (into == null)
        {
            into = "River";
            for (int n = 2; f.Layers.Any(l => l.Name == into); n++) into = "River " + n.ToString(CultureInfo.InvariantCulture);
        }
        else if (f.Layers.Any(l => l.Name == into)) throw new CommandError($"{on.Path} has a layer \"{into}\" already: a river makes its own");

        // the curve, in terrain-local metres
        float step = Math.Clamp(width / 4, 0.5f, 4);
        var local = points.Select(p => (x: p.x - on.Corner.X, z: p.z - on.Corner.Z)).ToList();
        var path = Curve(local, step);
        var ground = path.Select(p => t.Height(on.Path, p.x, p.z)).ToArray();
        if (ground.Any(float.IsNaN)) throw new CommandError("the river leaves the terrain");
        // the bed at its full depth a cell and a half past the water's edge, then rising to the bank: every triangle of
        // the ground under the water's ribbon (as wide as the river) is then under its surface, so the ribbon's own
        // smooth, soft edge is the river's edge, not where the water plane cuts the ground's cells (a staircase on a
        // coarse terrain: Bards' are 2.3 m)
        float cell = Math.Max(f.Size.X, f.Size.Z) / Math.Max(1, f.Resolution - 1);
        float bedFlat = width / 2 + cell * 1.5f, bedRadius = bedFlat + Math.Max(Math.Max(cell, 1), depth);
        // the surface: the lowest of the ground under it and either side (half-way up the bank and at its top: a river
        // across a slope sits as low as its low side), a little evened out, a lip under that, and never rising downstream
        float lip = Math.Max(0.3f, depth * 0.25f), shelf = Math.Min(0.35f, depth * 0.5f);
        var low = new float[path.Count];
        for (int i = 0; i < path.Count; i++)
        {
            var a = path[Math.Max(0, i - 1)]; var b = path[Math.Min(path.Count - 1, i + 1)];
            float dx = b.x - a.x, dz = b.z - a.z, len = Math.Max(1e-4f, MathF.Sqrt(dx * dx + dz * dz));
            float sx = dz / len, sz = -dx / len;
            low[i] = ground[i];
            foreach (float off in new[] { bedRadius + bank / 2, bedRadius + bank, -(bedRadius + bank / 2), -(bedRadius + bank) })
            {
                float g = t.Height(on.Path, path[i].x + sx * off, path[i].z + sz * off);
                if (!float.IsNaN(g)) low[i] = Math.Min(low[i], g);
            }
        }
        var even = Average(low, Math.Max(1, (int)MathF.Round(width / step)));
        var surface = new float[path.Count];
        for (int i = 0; i < path.Count; i++)
        {
            float under = Math.Min(even[i], low[i]) - lip;
            surface[i] = i == 0 ? under : Math.Min(surface[i - 1], under);
        }

        // the channel, a few metres at a time, each stroke sloping with the surface and level across: the ground set to
        // the water's surface over its width, blending back into the ground over the bank, then the bed carved under it
        // to the depth (a rounded bed: its falloff starts past halfway out)
        int every = Math.Max(2, (int)MathF.Round(Math.Max(6, width * 1.5f) / step));
        var strokes = new List<TerrainStroke>();
        var shelves = new List<TerrainStroke>();   // after every bank stroke: a later bank would fill an earlier bed
        var beds = new List<TerrainStroke>();      // and the beds after the shelves
        // each stretch's surface a plane through its ends, lowered till it is nowhere above the surface worked out, its
        // start where the last one ended: the water's ribbon follows the same planes, so it lies on what was carved
        var level = new float[path.Count];
        float start = surface[0];
        level[0] = start;
        for (int a = 0; a < path.Count - 1; a += every)
        {
            int b = Math.Min(path.Count - 1, a + every);
            float dx = path[b].x - path[a].x, dz = path[b].z - path[a].z, len = MathF.Sqrt(dx * dx + dz * dz);
            if (len < 1e-3f) { for (int i = a + 1; i <= b; i++) level[i] = start; continue; }
            float ux = dx / len, uz = dz / len;
            float end = Math.Min(surface[b], start), slope = (end - start) / len;
            float At(int i) => start + slope * ((path[i].x - path[a].x) * ux + (path[i].z - path[a].z) * uz);
            float over = 0;
            for (int i = a; i <= b; i++) over = Math.Max(over, At(i) - surface[i]);
            start -= over;
            for (int i = a + 1; i <= b; i++) level[i] = At(i);
            if (a == 0) level[0] = start;
            TerrainStroke Set(float radius, float hardness, float target)
            {
                var st = new TerrainStroke { Tool = TerrainTool.Set, Radius = radius, Strength = 1, Hardness = hardness, Target = target, PlaneX = slope * ux, PlaneZ = slope * uz };
                for (int i = a; i <= b; i++) st.Dabs.Add(new TerrainDab { X = path[i].x, Z = path[i].z, P = 1 });
                return st;
            }
            // the bank a lip over the water: where two stretches' planes overlap at a bend or a change of slope, the later
            // one's bank still stands over the earlier one's water (inside the bed's radius every bed is carved after)
            strokes.Add(Set(bedRadius + bank, bedRadius / (bedRadius + bank), start + lip));
            // the shelf: shallows just under the water out to the bed's flat edge, rising to the bank past it; then the
            // bed, its full depth across the river's width and rising to the shelf (no dry ground left under the water's
            // reach, nor a deep trench beside it)
            shelves.Add(Set(bedRadius, bedFlat / bedRadius, start - shelf));
            beds.Add(Set(bedFlat, width / 2 / bedFlat, start - depth));
            start = level[b];
        }
        strokes.AddRange(shelves);
        strokes.AddRange(beds);
        // the wet bank: a narrow strip of earth along the water's reach, both sides alike (Bards' own riverbanks)
        var wet = new TerrainStroke { Tool = TerrainTool.Paint, Radius = bedFlat + cell * 0.5f, Strength = 0.85f, Hardness = 0.7f, Color = color ?? "#7A5A3E" };
        foreach (var p in path) wet.Dabs.Add(new TerrainDab { X = p.x, Z = p.z, P = 1 });
        strokes.Add(wet);
        // scattered props (flowers, plants, trees) off the bed and banks: every kind
        var clear = new TerrainStroke { Tool = TerrainTool.Erase, Radius = bedRadius + bank * 0.25f, Strength = 1, Hardness = 1 };
        foreach (var p in path) clear.Dabs.Add(new TerrainDab { X = p.x, Z = p.z, P = 1 });
        strokes.Add(clear);
        foreach (var m in f.Detail)
        {
            var mow = new TerrainStroke { Tool = TerrainTool.Detail, Radius = bedFlat + 1, Strength = 1, Hardness = 0.7f, Target = 0, Kind = m.Name };
            foreach (var p in path) mow.Dabs.Add(new TerrainDab { X = p.x, Z = p.z, P = 1 });
            strokes.Add(mow);
        }

        var commands = new List<Command> { new TerrainLayerEdit(on.Path, into, "layer", Value.ParseJson("{\"name\": \"\", \"opacity\": 1, \"strokes\": []}")) };
        foreach (var st in strokes) commands.Add(new TerrainStrokeEdit(on.Path, into, -1, TerrainFile.StrokeToJson(st)));

        // the water: a ribbon at the surface as wide as the river, over the bed's flat (its edge fades into the shallows:
        // River), in world space (the object at the world's origin), a point every few metres
        // its edges fade over a cell past the river's width (the bed's flat is a cell and a half): the ground's cells
        // meet the water under the fade, never at a hard edge
        float fade = Math.Max(0.6f, cell);
        var sb = new StringBuilder("[");
        var ws = new StringBuilder("[");
        int stride = Math.Max(1, (int)MathF.Round(2 / step));
        var at = new List<int>();
        for (int i = 0; i < path.Count; i += stride) at.Add(i);
        if (at[^1] != path.Count - 1) at.Add(path.Count - 1);
        foreach (int i in at)
        {
            if (i > 0) { sb.Append(", "); ws.Append(", "); }
            sb.Append(FormattableString.Invariant($"[{path[i].x + on.Corner.X:0.###}, {level[i] + on.Corner.Y:0.###}, {path[i].z + on.Corner.Z:0.###}]"));
            ws.Append(FormattableString.Invariant($"{width + 2 * fade:0.###}"));
        }
        sb.Append(']'); ws.Append(']');
        var scene = k.Scene;
        string name = into;
        for (int n = 2; scene.Objects.Any(o => o.Name == name); n++) name = into + " " + n.ToString(CultureInfo.InvariantCulture);
        var snap = new Snapshot { Id = ObjectId.New(), Name = name };
        snap.Components.Add(new ComponentData { Type = "Transform", Id = ObjectId.New() });
        var river = new ComponentData { Type = "River", Id = ObjectId.New() };
        river.Fields.Add(new("points", Value.ParseJson(sb.ToString())));
        river.Fields.Add(new("widths", Value.ParseJson(ws.ToString())));
        river.Fields.Add(new("edge", Value.Of(fade)));
        if (water != null) river.Fields.Add(new("water", Value.Of(water)));
        snap.Components.Add(river);
        commands.Add(new CreateObject(k.ActiveScene, snap, ObjectId.None));

        float length = 0;
        for (int i = 1; i < path.Count; i++) length += MathF.Sqrt((path[i].x - path[i - 1].x) * (path[i].x - path[i - 1].x) + (path[i].z - path[i - 1].z) * (path[i].z - path[i - 1].z));
        string label = $"River {length:F0} m on {on.Name}";
        var e = k.Do(new Group(label, commands), who, label);
        return Answer.Yes($"#{e.Seq} river on {on.Name}: {length:F0} m, {width:0.#} m wide, {depth:0.#} m deep, falling {level[0] - level[^1]:0.#} m, in layer \"{into}\" ({strokes.Count(x => x.Tool == TerrainTool.Set)} set strokes, the wet ground painted{(f.Detail.Count > 0 ? ", its grass mown" : "")}) and its water {name} #{snap.Id}");
    }
}
