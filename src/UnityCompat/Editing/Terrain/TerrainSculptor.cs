using System;
using System.Collections.Generic;
using System.Threading.Tasks;
using Kettle.World;
using UnityEngine;

namespace Kettle.Compat.Editing
{
    /// <summary>
    /// Applies vector strokes to one TerrainData. The terrain's heights at attach time are the base; the edited result is
    /// base + every visible layer's strokes in order, so a stroke can be undone, a layer hidden or faded, and the file
    /// re-rasterised on load at any resolution. A dab touches only the samples under it and writes only that rectangle
    /// back (the renderer re-meshes the chunks it touches, physics rebuilds those tiles). Heights are kept in metres and
    /// clamped to the terrain's height range only when written to the TerrainData.
    /// </summary>
    public sealed class TerrainSculptor
    {
        public readonly TerrainData Data;
        public readonly string Key;
        public readonly TerrainEditSet Set;
        readonly int res;
        readonly float stepX, stepZ, sizeY;
        readonly float[] baseH, work;      // metres, res², row = z (base: the generated ground, settled landform included)
        float[] writeBuf = new float[4096];
        readonly HeightRaster raster = new HeightRaster();
        /// <summary>Landform strokes already inside the base heights (the world was regenerated with them).</summary>
        System.Collections.Generic.HashSet<TerrainStroke> settled;

        // the stroke in progress: a whole-terrain snapshot from its start, and the rectangle it has touched
        float[] snapshot;
        RectInt strokeRect;

        public TerrainSculptor(TerrainData data, string key, TerrainEditSet set)
        {
            Data = data; Key = key; Set = set;
            res = data.heightmapResolution;
            var size = data.size;
            stepX = size.x / (res - 1); stepZ = size.z / (res - 1); sizeY = size.y;
            baseH = new float[res * res];
            var h = data.Heights;
            for (int i = 0; i < baseH.Length; i++) baseH[i] = h[i] * sizeY;
            work = (float[])baseH.Clone();
        }

        GroundedProps props;
        TerrainScatter scatter;
        /// <summary>The scatter brush's view of the scene's scatter sets (made on first use).</summary>
        public TerrainScatter Scatter => scatter ??= new TerrainScatter(this);

        /// <summary>The scatter fields back to generated, then every visible scatter stroke again (undo, redo).</summary>
        public void Rescatter()
        {
            Scatter.Reset();
            foreach (var layer in Set.Layers)
            {
                if (!layer.Visible || layer.Opacity <= 0) continue;
                foreach (var st in layer.Strokes)
                    if (st.Tool == TerrainTool.Scatter || st.Tool == TerrainTool.Erase)
                        for (int d = 0; d < st.Dabs.Count; d++) scatter.Dab(st, st.Dabs[d], layer.Opacity);
            }
        }
        /// <summary>Objects that ride the ground (made on the first write, when the scene is in place).</summary>
        public int GroundedCount => props?.Count ?? 0;
        public Terrain Terrain;

        float BaseHeightAt(float x, float z)
        {
            float fx = Math.Clamp(x / stepX, 0, res - 1), fz = Math.Clamp(z / stepZ, 0, res - 1);
            int ix = Math.Min((int)fx, res - 2), iz = Math.Min((int)fz, res - 2);
            float tx = fx - ix, tz = fz - iz;
            int i = iz * res + ix;
            float a = baseH[i] + (baseH[i + 1] - baseH[i]) * tx, b = baseH[i + res] + (baseH[i + res + 1] - baseH[i + res]) * tx;
            return a + (b - a) * tz;
        }

        public int Resolution => res;
        public float MaxHeight => sizeY;
        public float SampleSpacing => stepX;

        /// <summary>The edited height (metres) at terrain-local metres.</summary>
        public float HeightAt(float x, float z)
        {
            float fx = Math.Clamp(x / stepX, 0, res - 1), fz = Math.Clamp(z / stepZ, 0, res - 1);
            int ix = Math.Min((int)fx, res - 2), iz = Math.Min((int)fz, res - 2);
            float tx = fx - ix, tz = fz - iz;
            int i = iz * res + ix;
            float a = work[i] + (work[i + 1] - work[i]) * tx, b = work[i + res] + (work[i + res + 1] - work[i + res]) * tx;
            return Math.Clamp(a + (b - a) * tz, 0, sizeY);
        }

        /// <summary>Re-applies every visible layer from the base and writes the whole terrain.</summary>
        public void Rebuild()
        {
            Array.Copy(baseH, work, work.Length);
            foreach (var m in Maps()) { Array.Copy(m.Base, m.Tex.Pixels32, m.Base.Length); MarkPaint(m); }
            if (scatter != null) scatter.Reset(); else if (HasScatterStrokes()) scatter = new TerrainScatter(this);
            foreach (var layer in Set.Layers)
            {
                if (!layer.Visible || layer.Opacity <= 0) continue;
                foreach (var s in layer.Strokes)
                    for (int d = 0; d < s.Dabs.Count; d++) ApplyDab(s, s.Dabs[d], layer.Opacity, out _);
            }
            Write(new RectInt(0, 0, res, res));
        }

        // ------------------------------------------------------------------ T3: a regenerated world swapped in

        /// <summary>The heights the world was generated with (metres, res², the same grid as the terrain).</summary>
        public float[] BaseHeights => baseH;

        /// <summary>
        /// Swaps in a regenerated world: new base heights (holding <paramref name="settledStrokes"/>, the landform strokes
        /// it was generated with), a new unpainted colour map and linked masks (<see cref="LinkedMaps"/>' order; null =
        /// keep), then everything else again on top (finish strokes, landform strokes made since, paint, scatter) and the
        /// whole terrain written. <paramref name="scatterRebuilt"/>: the scene's scatter sets were replaced (they get
        /// re-read, and the objects riding the ground re-measured).
        /// </summary>
        public void SwapBase(float[] heights, HashSet<TerrainStroke> settledStrokes, Color32[] colourBase, IReadOnlyList<Color32[]> linkedBases, bool scatterRebuilt)
        {
            if (heights.Length != baseH.Length) throw new ArgumentException($"regenerated heights are {heights.Length} samples, the terrain {baseH.Length}");
            Array.Copy(heights, baseH, baseH.Length);
            settled = settledStrokes;
            EnsurePaint();
            if (colourBase != null && colour != null && colourBase.Length == colour.Base.Length) colour.Base = colourBase;
            if (linkedBases != null)
                for (int i = 0; i < linkedBases.Count && i < links.Count; i++)
                    if (linkedBases[i] != null && linkedBases[i].Length == links[i].Base.Length) links[i].Base = linkedBases[i];
            if (scatterRebuilt) { scatter = null; props?.ResetScatter(); }
            Rebuild();
        }

        /// <summary>Moves an object standing on this terrain to <paramref name="world"/> (over the ground as it is now); if it
        /// rides the ground (T2), it rides it at the new place from now on.</summary>
        public void Relocate(Transform t, Vector3 world)
        {
            if (!t) return;
            t.position = world;
            if (props == null || !Terrain) return;
            var o = Terrain.GetPosition();
            float lx = world.x - o.x, lz = world.z - o.z;
            props.Relocate(t, lx, lz, world.y, HeightAt(lx, lz) + o.y);
        }

        /// <summary>The colour map paint recolours (a generator bakes at its size), null when the terrain has none.</summary>
        public Texture2D ColourMap { get { EnsurePaint(); return colour?.Tex; } }
        /// <summary>The masks paint clears (<see cref="PaintLinks"/>), in a fixed order.</summary>
        public IReadOnlyList<Texture2D> LinkedMaps { get { EnsurePaint(); var l = new List<Texture2D>(links.Count); foreach (var m in links) l.Add(m.Tex); return l; } }

        // ------------------------------------------------------------------ paint (T5): the baked ground colour map

        // A paint stroke recolours the terrain layer's colour map (layer 0's diffuse texture covering the whole terrain,
        // e.g. a generated ground colour map), and pushes each linked mask (PaintLinks: anything painting the ground
        // should take away, such as roads or decals drawn from a mask) towards its cleared value.
        sealed class PaintMap { public Texture2D Tex; public Color32[] Base; public bool Dirty; public int Channel = -1; public byte Cleared; }

        /// <summary>A texture whose <see cref="Channel"/> (0..3 = r, g, b, a) paint strokes push towards <see cref="Cleared"/>.</summary>
        public readonly struct PaintLink
        {
            public readonly Texture2D Texture; public readonly int Channel; public readonly byte Cleared;
            public PaintLink(Texture2D texture, int channel, byte cleared) { Texture = texture; Channel = channel; Cleared = cleared; }
        }
        /// <summary>Each gives the masks a paint stroke clears on this terrain (a plugin registers them).</summary>
        public static readonly List<Func<TerrainSculptor, IEnumerable<PaintLink>>> PaintLinks = new List<Func<TerrainSculptor, IEnumerable<PaintLink>>>();

        PaintMap colour;
        readonly List<PaintMap> links = new List<PaintMap>();
        bool paintHooked, paintTried;

        bool EnsurePaint()
        {
            if (colour != null) return true;
            if (paintTried) return false;
            paintTried = true;
            var layers = Data.terrainLayers;
            var g = layers.Length > 0 ? layers[0]?.diffuseTexture as Texture2D : null;
            if (g == null || g.Pixels32 == null) { Log.Warn("terrain edits: the terrain has no colour map to paint"); return false; }
            colour = new PaintMap { Tex = g, Base = (Color32[])g.Pixels32.Clone() };
            foreach (var provider in PaintLinks)
            {
                try
                {
                    foreach (var l in provider(this))
                        if (l.Texture != null && l.Texture.Pixels32 != null && (uint)l.Channel < 4)
                            links.Add(new PaintMap { Tex = l.Texture, Base = (Color32[])l.Texture.Pixels32.Clone(), Channel = l.Channel, Cleared = l.Cleared });
                }
                catch (Exception e) { Log.Exception(e, "terrain paint links"); }
            }
            Log.Info($"terrain edits: painting {g.name} ({g.width}x{g.height}){(links.Count > 0 ? $" and clearing {links.Count} linked mask(s)" : "")}");
            return true;
        }

        /// <summary>A paint stroke's extent in terrain-local metres (x, z, width, depth).</summary>
        public static Rect PaintArea(TerrainStroke s)
        {
            if (s.Dabs.Count == 0) return default;
            float x0 = float.MaxValue, z0 = float.MaxValue, x1 = float.MinValue, z1 = float.MinValue;
            foreach (var d in s.Dabs) { x0 = Math.Min(x0, d.X); x1 = Math.Max(x1, d.X); z0 = Math.Min(z0, d.Z); z1 = Math.Max(z1, d.Z); }
            float r = s.Radius + 0.1f;
            return new Rect(x0 - r, z0 - r, x1 - x0 + 2 * r, z1 - z0 + 2 * r);
        }

        RectInt Pixels(PaintMap m, Rect area)
        {
            var size = Data.size; int w = m.Tex.width, h = m.Tex.height;
            int px0 = Math.Max(0, (int)MathF.Floor(area.xMin / size.x * w) - 1), px1 = Math.Min(w - 1, (int)MathF.Ceiling(area.xMax / size.x * w) + 1);
            int py0 = Math.Max(0, (int)MathF.Floor(area.yMin / size.z * h) - 1), py1 = Math.Min(h - 1, (int)MathF.Ceiling(area.yMax / size.z * h) + 1);
            return px1 < px0 || py1 < py0 ? default : new RectInt(px0, py0, px1 - px0 + 1, py1 - py0 + 1);
        }

        /// <summary>Paints an area again from the unpainted maps with every visible paint stroke (exact: paint only reads
        /// the pixel it writes) — undo and redo of a paint stroke.</summary>
        public void Repaint(Rect area)
        {
            if (!EnsurePaint()) return;
            foreach (var m in Maps())
            {
                var r = Pixels(m, area);
                int w = m.Tex.width;
                for (int y = r.yMin; y < r.yMax; y++) Array.Copy(m.Base, y * w + r.xMin, m.Tex.Pixels32, y * w + r.xMin, r.width);
                MarkPaint(m);
            }
            foreach (var layer in Set.Layers)
            {
                if (!layer.Visible || layer.Opacity <= 0) continue;
                foreach (var s in layer.Strokes)
                    if (s.Tool == TerrainTool.Paint)
                        for (int d = 0; d < s.Dabs.Count; d++) PaintDab(s, s.Dabs[d], layer.Opacity, area);
            }
        }

        IEnumerable<PaintMap> Maps() { if (colour != null) yield return colour; foreach (var m in links) yield return m; }

        void PaintDab(TerrainStroke s, TerrainDab d, float opacity, Rect clip)
        {
            if (!EnsurePaint()) return;
            if (!TryColor(s.Color, out byte cr, out byte cg, out byte cb)) return;
            float r = Math.Max(s.Radius, 0.3f), hard = Math.Clamp(s.Hardness, 0, 1);
            float k = Math.Clamp(s.Strength * Math.Clamp(d.P, 0, 1) * Math.Clamp(opacity, 0, 1), 0, 1);
            var area = new Rect(Math.Max(clip.xMin, d.X - r), Math.Max(clip.yMin, d.Z - r), 0, 0);
            area.xMax = Math.Min(clip.xMax, d.X + r); area.yMax = Math.Min(clip.yMax, d.Z + r);
            if (area.width <= 0 || area.height <= 0) return;
            PaintInto(colour, area, d, r, hard, k, cr, cg, cb);
            foreach (var m in links) PaintInto(m, area, d, r, hard, k, 0, 0, 0);
        }

        void PaintInto(PaintMap m, Rect area, TerrainDab d, float r, float hard, float k, byte cr, byte cg, byte cb)
        {
            var size = Data.size; int w = m.Tex.width, h = m.Tex.height;
            float ppmX = w / size.x, ppmZ = h / size.z, inv = 1f / r;
            int x0 = Math.Max(0, (int)MathF.Floor(area.xMin * ppmX)), x1 = Math.Min(w - 1, (int)MathF.Ceiling(area.xMax * ppmX));
            int y0 = Math.Max(0, (int)MathF.Floor(area.yMin * ppmZ)), y1 = Math.Min(h - 1, (int)MathF.Ceiling(area.yMax * ppmZ));
            var px = m.Tex.Pixels32;
            for (int y = y0; y <= y1; y++)
            {
                float cz = (y + 0.5f) / ppmZ;
                if (cz < area.yMin || cz >= area.yMax) continue;
                float dz = cz - d.Z;
                for (int x = x0; x <= x1; x++)
                {
                    float cx = (x + 0.5f) / ppmX;
                    if (cx < area.xMin || cx >= area.xMax) continue;
                    float dx = cx - d.X;
                    float wt = Falloff(MathF.Sqrt(dx * dx + dz * dz) * inv, hard) * k;
                    if (wt <= 0) continue;
                    ref var c = ref px[y * w + x];
                    if (m.Channel >= 0)
                    {
                        ref byte ch = ref m.Channel == 0 ? ref c.r : ref m.Channel == 1 ? ref c.g : ref m.Channel == 2 ? ref c.b : ref c.a;
                        ch = (byte)Math.Clamp(ch + (m.Cleared - ch) * wt + 0.5f, 0, 255);
                        continue;
                    }
                    // a little per-pixel variation, fixed by position, so painted ground isn't flat
                    uint hsh = (uint)(x * 73856093) ^ (uint)(y * 19349663); hsh ^= hsh >> 13; hsh *= 0x5bd1e995; hsh ^= hsh >> 15;
                    float v = 0.93f + 0.14f * (hsh & 1023) / 1023f;
                    c.r = (byte)Math.Clamp(c.r + (Math.Min(255f, cr * v) - c.r) * wt + 0.5f, 0, 255);
                    c.g = (byte)Math.Clamp(c.g + (Math.Min(255f, cg * v) - c.g) * wt + 0.5f, 0, 255);
                    c.b = (byte)Math.Clamp(c.b + (Math.Min(255f, cb * v) - c.b) * wt + 0.5f, 0, 255);
                }
            }
            MarkPaint(m);
        }

        void MarkPaint(PaintMap m)
        {
            m.Dirty = true;
            if (!paintHooked) { paintHooked = true; PlayerLoop.PreLateUpdate += FlushPaint; }
        }

        /// <summary>At most one upload of each map a frame.</summary>
        void FlushPaint()
        {
            foreach (var m in Maps()) if (m.Dirty) { m.Dirty = false; m.Tex.Apply(); }
        }

        static bool TryColor(string hex, out byte r, out byte g, out byte b)
        {
            r = g = b = 0;
            if (string.IsNullOrEmpty(hex) || hex[0] != '#' || hex.Length < 7) return false;
            if (!uint.TryParse(hex.AsSpan(1, 6), System.Globalization.NumberStyles.HexNumber, null, out var v)) return false;
            r = (byte)(v >> 16); g = (byte)(v >> 8); b = (byte)v;
            return true;
        }

        /// <summary>A checksum of the edited heights (tests: live strokes and a reload must agree exactly).</summary>
        public ulong Checksum()
        {
            ulong h = 14695981039346656037UL;
            for (int i = 0; i < work.Length; i++) { h ^= BitConverter.SingleToUInt32Bits(work[i]); h *= 1099511628211UL; }
            return h;
        }

        bool HasScatterStrokes() { foreach (var l in Set.Layers) foreach (var st in l.Strokes) if (st.Tool == TerrainTool.Scatter || st.Tool == TerrainTool.Erase) return true; return false; }

        public int StrokeCount { get { int n = 0; foreach (var l in Set.Layers) n += l.Strokes.Count; return n; } }

        // ------------------------------------------------------------------ strokes

        public void BeginStroke()
        {
            if (snapshot == null) snapshot = new float[work.Length];
            Array.Copy(work, snapshot, work.Length);
            strokeRect = default;
        }

        /// <summary>Applies one dab of a stroke in progress (the stroke already holds it) and writes the touched samples.</summary>
        public void Dab(TerrainStroke s, TerrainDab d, float opacity)
        {
            ApplyDab(s, d, opacity, out var r);
            if (r.width <= 0) return;
            strokeRect = strokeRect.width <= 0 ? r : Union(strokeRect, r);
            Write(r);
        }

        /// <summary>Ends the stroke: returns the samples it replaced (for undo).</summary>
        public Patch EndStroke()
        {
            var p = Patch.Take(snapshot, res, strokeRect);
            return p;
        }

        /// <summary>Puts a patch's heights back (undo of a stroke that was the last change there).</summary>
        public void Restore(Patch p)
        {
            if (p == null || p.Rect.width <= 0) return;
            var r = p.Rect;
            for (int z = 0; z < r.height; z++) Array.Copy(p.Heights, z * r.width, work, (r.y + z) * res + r.x, r.width);
            Write(r);
        }

        /// <summary>Re-applies a whole stroke (redo), returning what it replaced.</summary>
        public Patch Reapply(TerrainStroke s, float opacity)
        {
            BeginStroke();
            for (int i = 0; i < s.Dabs.Count; i++) Dab(s, s.Dabs[i], opacity);
            return EndStroke();
        }

        public sealed class Patch
        {
            public RectInt Rect;
            public float[] Heights;
            public static Patch Take(float[] src, int res, RectInt r)
            {
                var p = new Patch { Rect = r, Heights = new float[Math.Max(0, r.width * r.height)] };
                for (int z = 0; z < r.height; z++) Array.Copy(src, (r.y + z) * res + r.x, p.Heights, z * r.width, r.width);
                return p;
            }
        }

        // ------------------------------------------------------------------ the maths

        /// <summary>Brush weight at distance t (0..1 of the radius): flat to `hardness`, then a smoothstep down to 0.</summary>
        public static float Falloff(float t, float hardness) => HeightRaster.Falloff(t, hardness);

        void ApplyDab(TerrainStroke s, TerrainDab d, float opacity, out RectInt rect)
        {
            if (s.Tool == TerrainTool.Scatter || s.Tool == TerrainTool.Erase)
            {
                rect = default;
                (scatter ??= new TerrainScatter(this)).Dab(s, d, opacity);
                return;
            }
            if (s.Tool == TerrainTool.Paint)
            {
                rect = default;
                if (EnsurePaint()) PaintDab(s, d, opacity, new Rect(0, 0, Data.size.x, Data.size.z));
                return;
            }
            // landform strokes the regenerated base already holds aren't applied again
            if (settled != null && settled.Contains(s)) { rect = default; return; }
            raster.Apply(work, res, stepX, stepZ, s, d, opacity, out var g);
            rect = new RectInt(g.X, g.Z, g.W, g.H);
        }

        /// <summary>Copies a rectangle of the edited heights into the TerrainData (normalized, clamped).</summary>
        void Write(RectInt r)
        {
            int n = r.width * r.height;
            if (n <= 0) return;
            if (writeBuf.Length < n) writeBuf = new float[Math.Max(n, writeBuf.Length * 2)];
            float inv = 1f / sizeY;
            if (n > 65536)
                Parallel.For(0, r.height, z => { for (int x = 0; x < r.width; x++) writeBuf[z * r.width + x] = work[(r.y + z) * res + r.x + x] * inv; });
            else
                for (int z = 0; z < r.height; z++) for (int x = 0; x < r.width; x++) writeBuf[z * r.width + x] = work[(r.y + z) * res + r.x + x] * inv;
            Data.SetHeightsRaw(r.x, r.y, r.width, r.height, new ReadOnlySpan<float>(writeBuf, 0, n));
            if (Terrain)
            {
                if (props == null) { props = new GroundedProps(this, Terrain, BaseHeightAt); Log.Info($"terrain edits: {props.Count} object(s) ride the ground of '{Terrain.name}'"); }
                props.Follow(r, r.width >= res && r.height >= res);
            }
        }

        static RectInt Union(RectInt a, RectInt b)
        {
            int x0 = Math.Min(a.xMin, b.xMin), y0 = Math.Min(a.yMin, b.yMin), x1 = Math.Max(a.xMax, b.xMax), y1 = Math.Max(a.yMax, b.yMax);
            return new RectInt(x0, y0, x1 - x0, y1 - y0);
        }
    }
}
