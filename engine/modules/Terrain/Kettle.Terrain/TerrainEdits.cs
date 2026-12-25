using System.Numerics;

namespace Kettle.Terrain;

/// <summary>
/// Brush strokes on the loaded terrains (the kernel's <c>terrain</c> commands write the file; this keeps the running
/// copies in step). A stroke being drawn shows dab by dab: heights move in place (the mesh patches the samples it
/// changed; the collider and the flat/steep split wait for the stroke's end), paint goes into the terrain's ground
/// picture and detail into its detail map, rows at a time, and scatter and erase change the props. Strokes made for now (Live edit off while running) go at Stop or Play.
/// </summary>
public sealed partial class TerrainSystem : ITerrainEditing
{
    TerrainData drawingData, drawnData;
    TerrainStroke drawing, drawn;
    TerrainEditLayer drawingLayer;
    string drawingPath;
    readonly HashSet<string> changedForNow = new();

    TerrainData Loaded(string path, out string key)
    {
        key = path;
        return path != null && loaded.TryGetValue(path, out var d) ? d : null;
    }

    public bool Loaded(string path) => Loaded(path, out _) != null;

    public float Height(string path, float x, float z) => Loaded(path, out _) is { } d ? d.Height(x, z) : float.NaN;

    public bool Begin(string path, string layer, TerrainStroke stroke)
    {
        End(false);
        var d = Loaded(path, out _);
        if (d == null || stroke == null) return false;
        if (d.Heights == null) d.Rebuild();
        drawingData = d; drawingPath = path; drawing = stroke;
        drawingLayer = d.Layer(layer ?? "Layer", true);
        drawingLayer.Strokes.Add(stroke);   // in its place already, so anything that works the terrain out again keeps it
        if (stroke.Tool == TerrainTool.Paint) PaintOf(d)?.Prepare(stroke);
        return true;
    }

    public void Dab(TerrainDab dab)
    {
        if (drawing == null) return;
        drawing.Dabs.Add(dab);
        float opacity = drawingLayer.Visible ? drawingLayer.Opacity : 0;
        switch (drawing.Tool)
        {
            case TerrainTool.Paint: PaintOf(drawingData)?.Dab(drawing, dab, opacity, apply: true); break;
            case TerrainTool.Detail: DetailOf(drawingData, drawing.Kind)?.Dab(drawing, dab, opacity, apply: true); break;
            case TerrainTool.Road: if (opacity >= 0.5f) MaskOf(drawingData, drawing.Kind)?.Segment(drawing, drawing.Dabs.Count - 1, apply: true); break;
            case TerrainTool.Scatter or TerrainTool.Erase: ScatterDab(drawingData, drawing, dab, drawing.Dabs.Count - 1, opacity); break;
            default: drawingData.DrawDab(drawing, dab, opacity); break;
        }
    }

    public void End(bool keep)
    {
        if (drawing == null) return;
        var d = drawingData; var s = drawing;
        drawing = null; drawingData = null;
        if (!keep)
        {
            int at = drawingLayer.Strokes.LastIndexOf(s);
            if (at >= 0) d.RemoveStroke(drawingLayer.Name, at);
            Redo(d, s.Tool);
            if (s.Tool is TerrainTool.Scatter or TerrainTool.Erase) Scatter();   // its props go again
            return;
        }
        // drawn dab by dab over everything (a preview); in a faded or an earlier layer it belongs under what comes after
        if (HeightRaster.Shapes(s.Tool) && drawingLayer.Visible && (drawingLayer.Opacity < 1 || drawingLayer != d.Layers[^1])) d.Rebuild();
        Settled(d, s.Tool);
        drawn = s; drawnData = d;
    }

    public void Added(string path, string layer, int index, TerrainStroke stroke, bool forNow)
    {
        var d = Loaded(path, out var key);
        if (d == null) return;
        if (drawn != null && drawnData == d && TerrainFile.StrokeToJson(drawn) == TerrainFile.StrokeToJson(stroke))
        {
            drawn = null;   // shown as it was drawn already
            if (forNow) changedForNow.Add(key);
            return;
        }
        if (!forNow && changedForNow.Contains(key)) { Reload(path); return; }   // the file is the truth again
        d.InsertStroke(layer, index, stroke);
        Redo(d, stroke.Tool);
        Settled(d, stroke.Tool);
        if (forNow) changedForNow.Add(key);
    }

    public void Removed(string path, string layer, int index, bool forNow)
    {
        var d = Loaded(path, out var key);
        if (d == null) return;
        if (!forNow && changedForNow.Contains(key)) { Reload(path); return; }
        var s = d.RemoveStroke(layer, index);
        if (s == null) return;
        Redo(d, s.Tool);
        Settled(d, s.Tool);
    }

    public void Reload(string path)
    {
        var d = Loaded(path, out var key);
        if (d == null) return;
        if (drawingData == d) End(false);
        TerrainFile f;
        try { f = TerrainData.Read(File.ReadAllText(Path.Combine(ProjectRoot, path)), path); }
        catch (Exception e) when (e is IOException or InvalidDataException or System.Text.Json.JsonException) { Log.Warn($"terrain: can't read {path} again: {e.Message}"); return; }
        changedForNow.Remove(key);
        if (drawnData == d) drawn = null;
        try { d.Take(f); }
        catch (Exception e) when (e is IOException or InvalidDataException or UnauthorizedAccessException) { Log.Warn($"terrain: can't build {path} again: {e.Message}"); return; }
        // the pictures' brushes stay (they keep each picture as it loaded); a detail map the file no longer names goes back
        foreach (var k in details.Keys.Where(k => k.data == d && !d.Detail.Any(m => m.Name == k.name)).ToList()) { details[k].PutBack(); runtime.AssetChanged(details[k].Map); details.Remove(k); }
        if (paints.TryGetValue(d, out var paint)) paint.Redo(); else if (Has(d, TerrainTool.Paint)) PaintOf(d, quiet: true)?.Redo();
        foreach (var m in d.Detail) DetailOf(d, m.Name)?.Redo(changed: true);
        RedoMasks(d, changed: true);
        Shaped(d);
        Scatter();
    }

    void IRuntimeSystem.PutBackForNow()
    {
        End(false);
        if (changedForNow.Count == 0) return;
        foreach (var path in changedForNow.ToList()) Reload(path);
        changedForNow.Clear();
    }

    /// <summary>A stroke of this tool came or went somewhere other than the end: what it painted is painted again.</summary>
    void Redo(TerrainData d, TerrainTool tool)
    {
        switch (tool)
        {
            case TerrainTool.Paint: PaintOf(d)?.Redo(); break;
            case TerrainTool.Detail: foreach (var m in d.Detail) DetailOf(d, m.Name)?.Redo(changed: false); break;
            case TerrainTool.Road: RedoMasks(d, changed: false); break;
            case TerrainTool.Scatter or TerrainTool.Erase: break;   // Settled replays them all
        }
    }

    /// <summary>A stroke is done: what waits for the end of one takes it.</summary>
    void Settled(TerrainData d, TerrainTool tool)
    {
        switch (tool)
        {
            case TerrainTool.Paint: break;
            case TerrainTool.Detail: foreach (var m in d.Detail) if (details.TryGetValue((d, m.Name), out var ds)) runtime.AssetChanged(ds.Map); break;   // grass reads its map again
            case TerrainTool.Road: foreach (var (key, m) in masks) if (key.data == d) runtime.AssetChanged(m.Map); break;
            case TerrainTool.Scatter or TerrainTool.Erase: Scatter(); break;
            default: d.Settle(); Shaped(d); break;
        }
    }

    /// <summary>The ground's shape changed: scripts holding the terrain or its data are told (OnValidate, in the editor),
    /// so what they laid on it (Bards' grass and ground fog) is laid again.</summary>
    void Shaped(TerrainData d)
    {
        d.RefreshHeightTexture();
        runtime.AssetChanged(d);
        foreach (var t in Terrain.activeTerrains) if (t.terrainData == d) runtime.AssetChanged(t);
    }

    static bool Has(TerrainData d, TerrainTool tool)
    {
        foreach (var l in d.Layers) foreach (var s in l.Strokes) if (s.Tool == tool) return true;
        return false;
    }

    /// <summary>A loaded terrain's painted pictures and props, from its strokes (as it loads, and as scenes load).</summary>
    void Strokes(TerrainData d)
    {
        bool paint = false, detail = false, road = false;
        foreach (var l in d.Layers)
            foreach (var s in l.Strokes) { paint |= s.Tool == TerrainTool.Paint; detail |= s.Tool == TerrainTool.Detail; road |= s.Tool == TerrainTool.Road; }
        if (paint) PaintOf(d)?.Redo();
        if (road) RedoMasks(d, changed: true);
        if (detail) foreach (var m in d.Detail) DetailOf(d, m.Name)?.Redo(changed: true);
    }

    // ---- paint: the ground picture ----

    readonly Dictionary<TerrainData, PictureBrush> paints = new();
    readonly Dictionary<(TerrainData data, string name), PictureBrush> details = new();
    readonly HashSet<string> warned = new();

    void NotYet(string what)
    {
        if (warned.Add(what)) Log.Warn("not yet: " + what);
    }

    /// <summary>The terrain's ground picture brush: its first paint layer's picture when it covers the terrain once (a
    /// converted Unity terrain's baked ground map, as Bards' is). A picture that tiles is first laid out over the whole
    /// terrain as one picture of its own (<see cref="TerrainData.PaintedGround"/>, at the tile's own detail up to
    /// <see cref="MaxGround"/> a side), which is painted and drawn instead.</summary>
    PictureBrush PaintOf(TerrainData d, bool quiet = false)
    {
        if (paints.TryGetValue(d, out var p)) return p;
        var layers = d.terrainLayers;
        var t = layers.Length > 0 ? layers[0].diffuseTexture : null;
        if (t == null || d.Paint.Count == 0) { if (!quiet) NotYet($"painting a terrain with no ground picture ({d.name})"); return null; }
        var tile = d.Paint[0].TileSize;
        if (MathF.Abs(tile.X - d.Size.X) > 0.01f * d.Size.X || MathF.Abs(tile.Y - d.Size.Z) > 0.01f * d.Size.Z)
            t = d.PaintedGround = LaidOut(d, t, tile);
        return paints[d] = new PictureBrush(this, d, t, -1);
    }

    /// <summary>The largest side of a tiled ground laid out to be painted (16 MB a picture).</summary>
    public const int MaxGround = 2048;

    /// <summary>A tiled picture as the terrain draws it, laid out over the whole terrain once: the renderer repeats it
    /// <c>size.x / tile.x</c> times along both sides, rows down (GPU), and pictures here keep rows up.</summary>
    static Texture2D LaidOut(TerrainData d, Texture2D pic, Vector2 tile)
    {
        float tiling = d.Size.X / Math.Max(tile.X, 0.01f);
        int w = Math.Clamp((int)MathF.Ceiling(pic.width * tiling), 16, MaxGround);
        int h = Math.Clamp((int)MathF.Ceiling(pic.height * tiling * d.Size.Z / d.Size.X), 16, MaxGround);
        var o = new Texture2D(w, h) { name = pic.name + " (painted)", wrapMode = TextureWrapMode.Clamp };
        var src = pic.Pixels; var dst = o.PixelsToChange;
        int sw = pic.width, sh = pic.height;
        for (int y = 0; y < h; y++)
        {
            float vg = (1 - (y + 0.5f) / h) * tiling;            // the GPU's v at this row
            float vb = 1 - (vg - MathF.Floor(vg));                // as a row of the picture, counted up
            int sy = Math.Clamp((int)(vb * sh), 0, sh - 1);
            for (int x = 0; x < w; x++)
            {
                float u = (x + 0.5f) / w * tiling;
                int sx = Math.Clamp((int)((u - MathF.Floor(u)) * sw), 0, sw - 1);
                src.Slice((sy * sw + sx) * 4, 4).CopyTo(dst.Slice((y * w + x) * 4, 4));
            }
        }
        o.Apply();
        return o;
    }

    PictureBrush DetailOf(TerrainData d, string name)
    {
        TerrainDetail m = null;
        foreach (var x in d.Detail) if (name == null || x.Name == name) { m = x; break; }
        if (m == null) { NotYet($"a detail stroke on {d.name}, which has no detail map{(name == null ? "" : " " + name)}"); return null; }
        if (details.TryGetValue((d, m.Name), out var b)) return b;
        var t = runtime.Asset<Texture2D>(m.Map);
        if (t == null) { NotYet($"detail map {m.Map} (can't load it)"); return null; }
        return details[(d, m.Name)] = new PictureBrush(this, d, t, m.Channel) { Name = m.Name };
    }

    /// <summary>
    /// Paints strokes into a picture spread over the whole terrain: the ground's colours (<see cref="channel"/> -1) or a
    /// detail map's density (a channel). The picture as loaded is kept, so strokes can be painted again from it.
    /// </summary>
    sealed class PictureBrush
    {
        readonly TerrainSystem system;
        readonly TerrainData data;
        public readonly Texture2D Map;
        readonly byte[] original;
        readonly int channel;
        readonly byte growHeight;   // detail: the next channel's typical value where something grows (Bards' grass height)
        public string Name;
        // a paint stroke's colour source
        byte r, g, b;
        byte[] source; int sourceW, sourceH; Vector2 tile, offset; bool fromOriginal;

        public PictureBrush(TerrainSystem system, TerrainData data, Texture2D map, int channel)
        {
            this.system = system; this.data = data; Map = map; this.channel = channel;
            original = map.Pixels.ToArray();
            if (channel >= 0 && channel < 3)
            {
                var px = map.Pixels;
                var counts = new int[256];
                int n = 0;
                for (int i = 0; i < px.Length; i += 4) if (px[i + channel] > 0) { counts[px[i + channel + 1]]++; n++; }
                for (int v = 0, seen = 0; v < 256 && n > 0; v++) { seen += counts[v]; if (seen * 2 >= n) { growHeight = (byte)v; break; } }
            }
        }

        public void PutBack() { original.CopyTo(Map.PixelsToChange); Map.Apply(); }

        /// <summary>Every stroke of this kind painted again over the picture as loaded.</summary>
        public void Redo(bool changed = false)
        {
            // what it was, to send only the rectangle that changed (a 2048² ground is 16 MB: a whole Apply sent all of
            // it at a stroke's undo, 30 ms and more in one frame where uploads are slow)
            if (before == null || before.Length != Map.Pixels.Length) before = new byte[Map.Pixels.Length];
            Map.Pixels.CopyTo(before);
            original.CopyTo(Map.PixelsToChange);
            foreach (var l in data.Layers)
            {
                if (!l.Visible) continue;
                foreach (var s in l.Strokes)
                {
                    if (!Mine(s)) continue;
                    Prepare(s);
                    foreach (var d in s.Dabs) Dab(s, d, l.Opacity, apply: false);
                }
            }
            if (Changed(before, Map.Pixels, Map.width, out int x0, out int y0, out int x1, out int y1)) Map.ApplyRegion(x0, y0, x1, y1);
            if (changed) system.runtime.AssetChanged(Map);
        }

        byte[] before;   // the picture before a Redo (kept: one copy a picture)

        /// <summary>The rectangle of pixels where two pictures (RGBA, rows of <paramref name="width"/>) differ; false
        /// when they're the same.</summary>
        static bool Changed(ReadOnlySpan<byte> was, ReadOnlySpan<byte> now, int width, out int x0, out int y0, out int x1, out int y1)
        {
            int row = width * 4, rows = now.Length / row;
            x0 = width; y0 = -1; x1 = -1; y1 = -1;
            for (int y = 0; y < rows; y++)
            {
                var a = was.Slice(y * row, row); var b = now.Slice(y * row, row);
                int first = a.CommonPrefixLength(b);
                if (first == row) continue;
                int last = row - 1;
                while (last > first && a[last] == b[last]) last--;
                if (y0 < 0) y0 = y;
                y1 = y; x0 = Math.Min(x0, first / 4); x1 = Math.Max(x1, last / 4);
            }
            return y0 >= 0;
        }

        bool Mine(TerrainStroke s) => channel < 0 ? s.Tool == TerrainTool.Paint : s.Tool == TerrainTool.Detail && (s.Kind == null || s.Kind == Name);

        /// <summary>Where a paint stroke's colour comes from: its colour, a paint layer's colour or picture, or (the
        /// first layer) the picture as loaded, which paints the strokes away.</summary>
        public void Prepare(TerrainStroke s)
        {
            if (channel >= 0) return;
            source = null; fromOriginal = false;
            if (s.Color != null) { (r, g, b) = Hex(s.Color); return; }
            int li = data.Paint.FindIndex(p => p.Name == s.Paint);
            if (li <= 0) { fromOriginal = true; if (li < 0 && s.Paint != null) system.NotYet($"paint layer \"{s.Paint}\" on {data.name}"); return; }
            var layer = data.Paint[li];
            if (layer.Diffuse != null && data.terrainLayers[li].diffuseTexture is { } pic)
            {
                source = pic.Pixels.ToArray(); sourceW = pic.width; sourceH = pic.height;
                tile = new Vector2(Math.Max(layer.TileSize.X, 0.01f), Math.Max(layer.TileSize.Y, 0.01f)); offset = layer.TileOffset;
                return;
            }
            (r, g, b) = Hex(layer.Color ?? "#808080");
        }

        static (byte, byte, byte) Hex(string hex)
        {
            if (!ColorUtility.TryParseHtmlString(hex, out var c)) c = new Color(0.5f, 0.5f, 0.5f);
            Color32 c32 = c;
            return (c32.r, c32.g, c32.b);
        }

        /// <summary>One dab into the picture. Allocates nothing.</summary>
        public void Dab(TerrainStroke s, TerrainDab d, float opacity, bool apply)
        {
            int w = Map.width, h = Map.height;
            float rad = Math.Max(s.Radius, 0.01f);
            float ppx = w / data.Size.X, ppz = h / data.Size.Z;   // pixels a metre; pixel (0, 0) at the terrain's corner, row 0 at z 0
            int x0 = Math.Max(0, (int)MathF.Floor((d.X - rad) * ppx)), x1 = Math.Min(w - 1, (int)MathF.Ceiling((d.X + rad) * ppx));
            int y0 = Math.Max(0, (int)MathF.Floor((d.Z - rad) * ppz)), y1 = Math.Min(h - 1, (int)MathF.Ceiling((d.Z + rad) * ppz));
            if (x1 < x0 || y1 < y0) return;
            float amount = Math.Clamp(s.Strength * Math.Clamp(d.P, 0, 1) * Math.Clamp(opacity, 0, 1), 0, 1);
            if (amount <= 0) return;
            float inv = 1 / rad, hard = Math.Clamp(s.Hardness, 0, 1), target = Math.Clamp(s.Target, 0, 1) * 255;
            var px = Map.PixelsToChange;
            for (int y = y0; y <= y1; y++)
            {
                float wz = (y + 0.5f) / ppz, dz = wz - d.Z;
                for (int x = x0; x <= x1; x++)
                {
                    float wx = (x + 0.5f) / ppx, dx = wx - d.X;
                    float k = HeightRaster.Falloff(MathF.Sqrt(dx * dx + dz * dz) * inv, hard) * amount;
                    if (k <= 0) continue;
                    int i = (y * w + x) * 4;
                    if (channel >= 0)
                    {
                        int was = px[i + channel];
                        px[i + channel] = (byte)Math.Clamp((int)MathF.Round(was + (target - was) * k), 0, 255);
                        if (was == 0 && px[i + channel] > 0 && channel < 3 && px[i + channel + 1] == 0) px[i + channel + 1] = growHeight;
                        continue;
                    }
                    byte sr = r, sg = g, sb = b;
                    if (fromOriginal) { sr = original[i]; sg = original[i + 1]; sb = original[i + 2]; }
                    else if (source != null)
                    {
                        float u = (wx + offset.X) / tile.X, v = (wz + offset.Y) / tile.Y;
                        int sx = (int)((u - MathF.Floor(u)) * sourceW) % sourceW, sy = (int)((v - MathF.Floor(v)) * sourceH) % sourceH;
                        int j = (sy * sourceW + sx) * 4;
                        sr = source[j]; sg = source[j + 1]; sb = source[j + 2];
                    }
                    px[i] = (byte)(px[i] + (sr - px[i]) * k + 0.5f);
                    px[i + 1] = (byte)(px[i + 1] + (sg - px[i + 1]) * k + 0.5f);
                    px[i + 2] = (byte)(px[i + 2] + (sb - px[i + 2]) * k + 0.5f);
                }
            }
            if (apply) Map.ApplyRegion(x0, y0, x1, y1);
        }
    }
}
