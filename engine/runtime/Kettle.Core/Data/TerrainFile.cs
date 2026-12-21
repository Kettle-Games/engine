using System.Numerics;
using System.Text;
using System.Text.Json;

namespace Kettle.Terrain;

// The terrain file's data and its text, in the core so the kernel can edit a terrain file (a brush stroke is a
// command that adds a line) without the Terrain module. The module works the heights out (TerrainData, HeightRaster).

/// <summary>Brush tools. New ones go at the end (files store the names anyway).</summary>
public enum TerrainTool { Raise, Lower, Smooth, Flatten, Paint, Scatter, Erase, Terrace, Roughen, Sharpen, Relax, Grab, Clone, Erode, Set, Detail, Road }

/// <summary>One brush stamp: terrain-local metres (x, z from the terrain's corner) and pressure 0..1.</summary>
public struct TerrainDab
{
    public float X { get; set; }
    public float Z { get; set; }
    public float P { get; set; }
    /// <summary>Grab: how far the ground under the brush is pulled by this dab (metres, from the previous dab).</summary>
    public float DX { get; set; }
    public float DZ { get; set; }
}

/// <summary>A stroke is vector data, never pixels: re-rasterised on load at whatever resolution the terrain has.</summary>
public sealed class TerrainStroke
{
    public TerrainTool Tool { get; set; }
    /// <summary>Brush radius in metres.</summary>
    public float Radius { get; set; } = 12f;
    /// <summary>Raise/lower: metres per dab at full pressure. Smooth, flatten, set, paint, detail: blend per dab (0..1).
    /// Scatter and erase: the share of what the brush could place or take per dab (0..1).</summary>
    public float Strength { get; set; } = 0.25f;
    /// <summary>0 = soft all the way from the centre, 1 = a hard disc (falloff is 1 − hardness).</summary>
    public float Hardness { get; set; } = 0.3f;
    /// <summary>Flatten and set: the height (metres above the terrain origin). Detail: the density sought (0..1). Road: the
    /// metres inside a road's edge its mask's 0 means (a road's dabs are its centre line, its radius half its width).</summary>
    public float Target { get; set; }
    /// <summary>Flatten to a slope (a plane through three points): the target rises this much per metre of x and of z
    /// from the stroke's first dab, where it is <see cref="Target"/>. Both 0 = level.</summary>
    public float PlaneX { get; set; }
    public float PlaneZ { get; set; }
    /// <summary>Terrace: the height of a step (m). Roughen: the noise's feature size (m). Road: the metres its mask's 0..1 spans.</summary>
    public float Step { get; set; }
    /// <summary>Clone: where the ground is copied from, as an offset from each dab (metres).</summary>
    public float OffsetX { get; set; }
    public float OffsetZ { get; set; }
    /// <summary>Paint: a colour ("#rrggbb", sRGB), or the name of one of the terrain's paint layers.</summary>
    public string Color { get; set; }
    public string Paint { get; set; }
    /// <summary>Scatter / erase: the kind of prop ("" or null = erase any). Detail: the detail map's name (null = the first).
    /// Road: the road mask's picture (a project path): red the distance to the nearest road's edge, green and blue its
    /// style (stone, cobbles; a road drawn here is plain, 0), as a game's terrain shader reads them.</summary>
    public string Kind { get; set; }
    /// <summary>Scatter: props per 100 m² at full strength.</summary>
    public float Density { get; set; }
    public List<TerrainDab> Dabs { get; set; } = new List<TerrainDab>();

    /// <summary>A copy (dabs too).</summary>
    public TerrainStroke Clone()
    {
        var c = (TerrainStroke)MemberwiseClone();
        c.Dabs = new List<TerrainDab>(Dabs);
        return c;
    }
}

public sealed class TerrainEditLayer
{
    public string Name { get; set; } = "Layer";
    public bool Visible { get; set; } = true;
    /// <summary>Scales every stroke's effect (0..1): fade a layer instead of repainting it.</summary>
    public float Opacity { get; set; } = 1f;
    public List<TerrainStroke> Strokes { get; set; } = new List<TerrainStroke>();
}

/// <summary>A picture painted over a terrain, as its file names it: the picture's project path, tiled every
/// <see cref="TileSize"/> metres from <see cref="TileOffset"/>, or a plain <see cref="Color"/>.</summary>
public sealed class TerrainPaint
{
    public string Name, Diffuse;
    /// <summary>A plain colour ("#rrggbb"), for a layer with no picture.</summary>
    public string Color;
    public Vector2 TileSize = new(15, 15), TileOffset;
}

/// <summary>A map of how much of something grows where, over the whole terrain (Bards' grass: R = tufts, G = height):
/// what detail strokes paint.</summary>
public sealed class TerrainDetail
{
    public string Name, Map;
    /// <summary>Which of the picture's channels holds the density (0 = red).</summary>
    public int Channel;
}

/// <summary>
/// A <c>*.terrain.json</c> file: a size, a resolution, a base (flat at a height, or a 16-bit raw heightmap beside the
/// file), the pictures painted over it, its detail maps, then layers of strokes. Each stroke is a line of its own, so
/// two people's strokes merge like text.
/// </summary>
public class TerrainFile
{
    /// <summary>Samples a side (at least 2).</summary>
    public int Resolution = 129;
    /// <summary>Width (x), the height a raw base's full value means (y), and depth (z), in metres.</summary>
    public Vector3 Size = new(128, 32, 128);
    /// <summary>A flat base's height.</summary>
    public float BaseHeight;
    /// <summary>A raw base: 16-bit little-endian samples, Resolution², row = z, relative to the file (null: flat).</summary>
    public string BaseFile;
    /// <summary>The pictures painted over the terrain (<c>"paint"</c>): the first covers it all (a converted Unity
    /// terrain's layers).</summary>
    public readonly List<TerrainPaint> Paint = new();
    /// <summary>Detail maps (<c>"detail"</c>): grass and the like.</summary>
    public readonly List<TerrainDetail> Detail = new();
    public readonly List<TerrainEditLayer> Layers = new();

    /// <summary>Reads a terrain file's text into <paramref name="into"/> (a new <see cref="TerrainFile"/> when null).</summary>
    public static T Parse<T>(string json, string where, T into) where T : TerrainFile
    {
        using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true, CommentHandling = JsonCommentHandling.Skip });
        var r = doc.RootElement;
        if (!r.TryGetProperty("kettle", out var k) || k.GetString() != "terrain") throw new InvalidDataException($"{where}: not a terrain file (\"kettle\": \"terrain\")");
        int version = r.TryGetProperty("version", out var v) ? v.GetInt32() : 1;
        if (version != 1) throw new InvalidDataException($"{where}: terrain version {version} is newer than this engine reads (1)");
        var d = into;
        if (r.TryGetProperty("resolution", out var res)) d.Resolution = res.GetInt32();
        if (r.TryGetProperty("size", out var size)) d.Size = new Vector3(size[0].GetSingle(), size[1].GetSingle(), size[2].GetSingle());
        if (r.TryGetProperty("base", out var b))
        {
            if (b.TryGetProperty("height", out var bh)) d.BaseHeight = bh.GetSingle();
            if (b.TryGetProperty("heights", out var bf)) d.BaseFile = bf.GetString();
        }
        if (r.TryGetProperty("paint", out var paint))
            foreach (var p in paint.EnumerateArray())
            {
                var tp = new TerrainPaint();
                if (p.TryGetProperty("name", out var pn)) tp.Name = pn.GetString();
                if (p.TryGetProperty("diffuse", out var pd)) tp.Diffuse = pd.GetString();
                if (p.TryGetProperty("color", out var pc)) tp.Color = pc.GetString();
                if (p.TryGetProperty("tileSize", out var ts)) tp.TileSize = new Vector2(ts[0].GetSingle(), ts[1].GetSingle());
                if (p.TryGetProperty("tileOffset", out var to)) tp.TileOffset = new Vector2(to[0].GetSingle(), to[1].GetSingle());
                d.Paint.Add(tp);
            }
        if (r.TryGetProperty("detail", out var detail))
            foreach (var p in detail.EnumerateArray())
            {
                var td = new TerrainDetail();
                if (p.TryGetProperty("name", out var pn)) td.Name = pn.GetString();
                if (p.TryGetProperty("map", out var pm)) td.Map = pm.GetString();
                if (p.TryGetProperty("channel", out var ch)) td.Channel = Math.Clamp(ch.GetInt32(), 0, 3);
                d.Detail.Add(td);
            }
        if (r.TryGetProperty("layers", out var layers))
            foreach (var l in layers.EnumerateArray()) d.Layers.Add(ReadLayer(l, where));
        return d;
    }

    static TerrainEditLayer ReadLayer(JsonElement l, string where)
    {
        var layer = new TerrainEditLayer();
        if (l.TryGetProperty("name", out var n)) layer.Name = n.GetString();
        if (l.TryGetProperty("visible", out var vis)) layer.Visible = vis.GetBoolean();
        if (l.TryGetProperty("opacity", out var op)) layer.Opacity = op.GetSingle();
        if (l.TryGetProperty("strokes", out var strokes))
            foreach (var s in strokes.EnumerateArray()) layer.Strokes.Add(ReadStroke(s, where));
        return layer;
    }

    /// <summary>One edit layer from its JSON (as the file writes it: name, visible, opacity, strokes).</summary>
    public static TerrainEditLayer LayerFromJson(string json, string where = "layer")
    {
        using var doc = JsonDocument.Parse(json);
        return ReadLayer(doc.RootElement, where);
    }

    /// <summary>One edit layer's JSON, as the file writes it.</summary>
    public static string LayerToJson(TerrainEditLayer l)
    {
        var sb = new StringBuilder();
        WriteLayer(sb, l, "    ");
        return sb.ToString();
    }

    public static TerrainFile Parse(string json, string where = "terrain") => Parse(json, where, new TerrainFile());

    /// <summary>One stroke from its JSON (a line of the file, or a command's value).</summary>
    public static TerrainStroke StrokeFromJson(string json, string where = "stroke")
    {
        using var doc = JsonDocument.Parse(json);
        return ReadStroke(doc.RootElement, where);
    }

    /// <summary>One stroke's JSON, on one line (as the file has it).</summary>
    public static string StrokeToJson(TerrainStroke s)
    {
        var sb = new StringBuilder();
        WriteStroke(sb, s);
        return sb.ToString();
    }

    static TerrainStroke ReadStroke(JsonElement s, string where)
    {
        var t = new TerrainStroke();
        string tool = s.GetProperty("tool").GetString();
        if (!Enum.TryParse(tool, out TerrainTool parsed) || !Enum.IsDefined(parsed)) throw new InvalidDataException($"{where}: no terrain tool \"{tool}\"");
        t.Tool = parsed;
        float F(string name, float fallback) => s.TryGetProperty(name, out var e) ? e.GetSingle() : fallback;
        string S(string name) => s.TryGetProperty(name, out var e) ? e.GetString() : null;
        t.Radius = F("radius", t.Radius); t.Strength = F("strength", t.Strength); t.Hardness = F("hardness", t.Hardness);
        t.Target = F("target", 0); t.PlaneX = F("planeX", 0); t.PlaneZ = F("planeZ", 0); t.Step = F("step", 0);
        t.OffsetX = F("offsetX", 0); t.OffsetZ = F("offsetZ", 0); t.Density = F("density", 0);
        t.Color = S("color"); t.Paint = S("paint"); t.Kind = S("kind");
        if (s.TryGetProperty("dabs", out var dabs))
            foreach (var a in dabs.EnumerateArray())
            {
                int n = a.GetArrayLength();
                t.Dabs.Add(new TerrainDab
                {
                    X = a[0].GetSingle(), Z = a[1].GetSingle(), P = n > 2 ? a[2].GetSingle() : 1,
                    DX = n > 4 ? a[3].GetSingle() : 0, DZ = n > 4 ? a[4].GetSingle() : 0,
                });
            }
        return t;
    }

    static string N(float f) => Value.FormatNumber(Math.Round(f, 4));

    /// <summary>The file's text: one line per stroke.</summary>
    public string ToJson()
    {
        var sb = new StringBuilder();
        sb.Append("{\n  \"kettle\": \"terrain\",\n  \"version\": 1,\n");
        sb.Append($"  \"size\": [{N(Size.X)}, {N(Size.Y)}, {N(Size.Z)}],\n");
        sb.Append($"  \"resolution\": {Resolution},\n");
        sb.Append("  \"base\": ");
        if (BaseFile != null) { sb.Append("{\"heights\": "); Value.WriteString(sb, BaseFile); sb.Append("},\n"); }
        else sb.Append($"{{\"height\": {N(BaseHeight)}}},\n");
        if (Paint.Count > 0)
        {
            sb.Append("  \"paint\": [");
            for (int i = 0; i < Paint.Count; i++)
            {
                var p = Paint[i];
                sb.Append(i == 0 ? "\n    {" : ",\n    {");
                if (p.Name != null) { sb.Append("\"name\": "); Value.WriteString(sb, p.Name); sb.Append(", "); }
                if (p.Diffuse != null) { sb.Append("\"diffuse\": "); Value.WriteString(sb, p.Diffuse); sb.Append(", "); }
                if (p.Color != null) { sb.Append("\"color\": "); Value.WriteString(sb, p.Color); sb.Append(", "); }
                sb.Append($"\"tileSize\": [{N(p.TileSize.X)}, {N(p.TileSize.Y)}], \"tileOffset\": [{N(p.TileOffset.X)}, {N(p.TileOffset.Y)}]}}");
            }
            sb.Append("\n  ],\n");
        }
        if (Detail.Count > 0)
        {
            sb.Append("  \"detail\": [");
            for (int i = 0; i < Detail.Count; i++)
            {
                var p = Detail[i];
                sb.Append(i == 0 ? "\n    {\"name\": " : ",\n    {\"name\": ");
                Value.WriteString(sb, p.Name ?? "");
                sb.Append(", \"map\": "); Value.WriteString(sb, p.Map ?? "");
                if (p.Channel != 0) sb.Append($", \"channel\": {p.Channel}");
                sb.Append('}');
            }
            sb.Append("\n  ],\n");
        }
        sb.Append("  \"layers\": [");
        for (int li = 0; li < Layers.Count; li++)
        {
            sb.Append(li == 0 ? "\n" : ",\n").Append("    ");
            WriteLayer(sb, Layers[li], "    ");
        }
        sb.Append(Layers.Count > 0 ? "\n  ]\n}\n" : "]\n}\n");
        return sb.ToString();
    }

    static void WriteLayer(StringBuilder sb, TerrainEditLayer l, string indent)
    {
        sb.Append("{\"name\": ");
        Value.WriteString(sb, l.Name);
        if (!l.Visible) sb.Append(", \"visible\": false");
        sb.Append($", \"opacity\": {N(l.Opacity)}, \"strokes\": [");
        for (int si = 0; si < l.Strokes.Count; si++)
        {
            sb.Append(si == 0 ? "\n" : ",\n").Append(indent).Append("  ");
            WriteStroke(sb, l.Strokes[si]);
        }
        sb.Append(l.Strokes.Count > 0 ? "\n" + indent + "]}" : "]}");
    }

    static void WriteStroke(StringBuilder sb, TerrainStroke s)
    {
        sb.Append($"{{\"tool\": \"{s.Tool}\", \"radius\": {N(s.Radius)}, \"strength\": {N(s.Strength)}, \"hardness\": {N(s.Hardness)}");
        void Opt(string name, float v) { if (v != 0) sb.Append($", \"{name}\": {N(v)}"); }
        void OptS(string name, string v) { if (v != null) { sb.Append($", \"{name}\": "); Value.WriteString(sb, v); } }
        if (s.Tool is TerrainTool.Flatten or TerrainTool.Set or TerrainTool.Detail) sb.Append($", \"target\": {N(s.Target)}"); else Opt("target", s.Target);
        Opt("planeX", s.PlaneX); Opt("planeZ", s.PlaneZ); Opt("step", s.Step);
        Opt("offsetX", s.OffsetX); Opt("offsetZ", s.OffsetZ); Opt("density", s.Density);
        OptS("color", s.Color); OptS("paint", s.Paint); OptS("kind", s.Kind);
        sb.Append(", \"dabs\": [");
        for (int i = 0; i < s.Dabs.Count; i++)
        {
            var d = s.Dabs[i];
            if (i > 0) sb.Append(", ");
            sb.Append($"[{N(d.X)}, {N(d.Z)}, {N(d.P)}");
            if (d.DX != 0 || d.DZ != 0) sb.Append($", {N(d.DX)}, {N(d.DZ)}");
            sb.Append(']');
        }
        sb.Append("]}");
    }
}
