using System.Numerics;

namespace Kettle.Terrain;

/// <summary>
/// Road strokes (<see cref="TerrainTool.Road"/>): a road drawn into a game's road mask, the picture its terrain shader
/// draws road surfaces from (Bards' "Road Mask": red the distance to the nearest road's edge, green and blue the road's
/// stone and cobbles). A road's dabs are its centre line and its radius half its width; red becomes the nearer of the
/// distance already there and this road's (to <c>Target</c> metres inside its edge, over <c>Step</c> metres), and
/// where this road is the nearer its style is plain (green and blue 0). The mask as loaded is kept: hiding, undoing
/// or deleting a road paints every road again from it. Texel k sits k / (side − 1) across the terrain, as the
/// shader reads it, rows up (row 0 at the terrain's z 0).
/// </summary>
public sealed partial class TerrainSystem
{
    readonly Dictionary<(TerrainData data, string path), RoadMask> masks = new();

    RoadMask MaskOf(TerrainData d, string path)
    {
        if (string.IsNullOrEmpty(path)) { NotYet($"a road stroke on {d.name} with no road mask"); return null; }
        if (masks.TryGetValue((d, path), out var m)) return m;
        var t = runtime.Asset<Texture2D>(path);
        if (t == null) { NotYet($"road mask {path} (can't load it)"); return null; }
        return masks[(d, path)] = new RoadMask(d, t, path);
    }

    /// <summary>A road mask's red at a terrain-local point (0..1: how far from the nearest road's edge, over the mask's
    /// span; see the class), as its roads are drawn now; NaN where the terrain isn't loaded or the mask can't be read.
    /// The woods generator keeps its trees off a game's roads with it.</summary>
    public float RoadMaskAt(string terrainPath, string maskPath, float x, float z)
    {
        if (Loaded(terrainPath, out _) is not { } d || MaskOf(d, maskPath) is not { } m) return float.NaN;
        int w = m.Map.width, h = m.Map.height;
        if (w < 2 || h < 2 || d.Size.X <= 0 || d.Size.Z <= 0) return float.NaN;
        int px = Math.Clamp((int)MathF.Round(x / d.Size.X * (w - 1)), 0, w - 1), pz = Math.Clamp((int)MathF.Round(z / d.Size.Z * (h - 1)), 0, h - 1);
        return m.Map.Pixels[(pz * w + px) * 4] / 255f;
    }

    /// <summary>Every road mask of the terrain painted again from its strokes (one the strokes no longer name, put back).</summary>
    void RedoMasks(TerrainData d, bool changed)
    {
        foreach (var l in d.Layers)
            foreach (var s in l.Strokes)
                if (s.Tool == TerrainTool.Road) MaskOf(d, s.Kind);
        foreach (var (key, m) in masks)
        {
            if (key.data != d) continue;
            m.Redo();
            if (changed) runtime.AssetChanged(m.Map);
        }
    }

    sealed class RoadMask
    {
        readonly TerrainData data;
        public readonly Texture2D Map;
        readonly string path;
        readonly byte[] original;

        public RoadMask(TerrainData data, Texture2D map, string path)
        {
            this.data = data; Map = map; this.path = path;
            original = map.Pixels.ToArray();
        }

        public void Redo()
        {
            original.CopyTo(Map.PixelsToChange);
            foreach (var l in data.Layers)
            {
                if (!l.Visible || l.Opacity < 0.5f) continue;   // a road is there or not: a faded layer's below half is gone
                foreach (var s in l.Strokes)
                    if (s.Tool == TerrainTool.Road && s.Kind == path)
                        for (int i = 0; i < s.Dabs.Count; i++) Segment(s, i, apply: false);
            }
            Map.Apply();
        }

        /// <summary>The stretch of road from dab <paramref name="i"/> − 1 to dab i (dab 0: a disc). Allocates nothing.</summary>
        public void Segment(TerrainStroke s, int i, bool apply)
        {
            int w = Map.width, h = Map.height;
            if (w < 2 || h < 2) return;
            var b = s.Dabs[i];
            var a = i > 0 ? s.Dabs[i - 1] : b;
            float half = Math.Max(s.Radius, 0.01f), inside = s.Target, span = s.Step > 0 ? s.Step : 12;
            float outside = span - inside;   // red 1: this far past the edge, or further
            float reach = half + Math.Max(outside, 0);
            float ppx = (w - 1) / data.Size.X, ppz = (h - 1) / data.Size.Z;   // texels a metre, texel k at k / (side − 1)
            int x0 = Math.Max(0, (int)MathF.Floor((MathF.Min(a.X, b.X) - reach) * ppx)), x1 = Math.Min(w - 1, (int)MathF.Ceiling((MathF.Max(a.X, b.X) + reach) * ppx));
            int y0 = Math.Max(0, (int)MathF.Floor((MathF.Min(a.Z, b.Z) - reach) * ppz)), y1 = Math.Min(h - 1, (int)MathF.Ceiling((MathF.Max(a.Z, b.Z) + reach) * ppz));
            if (x1 < x0 || y1 < y0) return;
            float abx = b.X - a.X, abz = b.Z - a.Z, len2 = abx * abx + abz * abz;
            var px = Map.PixelsToChange;
            for (int y = y0; y <= y1; y++)
            {
                float wz = y / ppz;
                for (int x = x0; x <= x1; x++)
                {
                    float wx = x / ppx;
                    float t = len2 > 1e-8f ? Math.Clamp(((wx - a.X) * abx + (wz - a.Z) * abz) / len2, 0, 1) : 0;
                    float dx = wx - (a.X + abx * t), dz = wz - (a.Z + abz * t);
                    float edge = MathF.Sqrt(dx * dx + dz * dz) - half;   // metres to this road's edge, negative on it
                    if (edge >= outside) continue;
                    int red = Math.Clamp((int)MathF.Round((edge + inside) / span * 255), 0, 255);
                    int k = (y * w + x) * 4;
                    if (red >= px[k]) continue;
                    px[k] = (byte)red;
                    px[k + 1] = 0; px[k + 2] = 0;   // this road is the nearest: its style, plain
                }
            }
            if (apply) Map.ApplyRegion(x0, y0, x1, y1);
        }
    }
}
