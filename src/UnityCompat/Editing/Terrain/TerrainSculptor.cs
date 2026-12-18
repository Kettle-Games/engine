using System;
using System.Collections.Generic;
using System.Threading.Tasks;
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
        readonly float[] baseH, work;      // metres, res², row = z
        float[] scratch = new float[4096], writeBuf = new float[4096];
        double[] satD = new double[4096];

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
        /// <summary>The scatter brush's view of the scene's ScatterFields (made on first use).</summary>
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
            scatter?.Reset();
            foreach (var layer in Set.Layers)
            {
                if (!layer.Visible || layer.Opacity <= 0) continue;
                foreach (var s in layer.Strokes)
                    for (int d = 0; d < s.Dabs.Count; d++) ApplyDab(s, s.Dabs[d], layer.Opacity, out _);
            }
            Write(new RectInt(0, 0, res, res));
        }

        // ------------------------------------------------------------------ paint (T5): the baked ground colour map

        // A paint stroke recolours the terrain layer's colour map (Bards: Generated/Ground.png over the whole terrain) and
        // takes roads off the ground under it: Bards' GroundDetail draws stones from a road mask (Generated/Road Mask.png,
        // R = signed distance to a road's edge, 255 = far outside), which the paint pushes towards "far".
        sealed class PaintMap { public Texture2D Tex; public Color32[] Base; public bool Dirty; public bool IsMask; }
        PaintMap colour, mask;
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
            foreach (var mb in PlayerLoop.AllScripts)
            {
                if (mb == null || mb.GetType().Name != "GroundDetail") continue;
                var f = mb.GetType().GetField("roadMask", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic | System.Reflection.BindingFlags.Public);
                if (f?.GetValue(mb) is Texture2D m && m.Pixels32 != null) { mask = new PaintMap { Tex = m, Base = (Color32[])m.Pixels32.Clone(), IsMask = true }; break; }
            }
            Log.Info($"terrain edits: painting {g.name} ({g.width}x{g.height}){(mask != null ? $" and clearing roads in {mask.Tex.name}" : "")}");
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

        System.Collections.Generic.IEnumerable<PaintMap> Maps() { if (colour != null) yield return colour; if (mask != null) yield return mask; }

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
            if (mask != null) PaintInto(mask, area, d, r, hard, k, 0, 0, 0);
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
                    if (m.IsMask) { c.r = (byte)Math.Clamp(c.r + (255f - c.r) * wt + 0.5f, 0, 255); continue; }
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
        public static float Falloff(float t, float hardness)
        {
            if (t >= 1f) return 0f;
            if (t <= hardness) return 1f;
            float u = (t - hardness) / Math.Max(1e-4f, 1f - hardness);
            return 1f - u * u * (3f - 2f * u);
        }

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
            float r = Math.Max(s.Radius, stepX * 0.75f);
            int x0 = Math.Max(0, (int)MathF.Floor((d.X - r) / stepX)), x1 = Math.Min(res - 1, (int)MathF.Ceiling((d.X + r) / stepX));
            int z0 = Math.Max(0, (int)MathF.Floor((d.Z - r) / stepZ)), z1 = Math.Min(res - 1, (int)MathF.Ceiling((d.Z + r) / stepZ));
            rect = default;
            if (x1 < x0 || z1 < z0) return;
            rect = new RectInt(x0, z0, x1 - x0 + 1, z1 - z0 + 1);
            float amount = s.Strength * Math.Clamp(d.P, 0, 1) * Math.Clamp(opacity, 0, 1);
            float inv = 1f / r, hard = Math.Clamp(s.Hardness, 0, 1);
            switch (s.Tool)
            {
                case TerrainTool.Raise:
                case TerrainTool.Lower:
                {
                    float sign = s.Tool == TerrainTool.Raise ? 1f : -1f;
                    for (int z = z0; z <= z1; z++)
                    {
                        float dz = z * stepZ - d.Z;
                        int row = z * res;
                        for (int x = x0; x <= x1; x++)
                        {
                            float dx = x * stepX - d.X;
                            float w = Falloff(MathF.Sqrt(dx * dx + dz * dz) * inv, hard);
                            if (w > 0) work[row + x] += sign * amount * w;
                        }
                    }
                    break;
                }
                case TerrainTool.Flatten:
                {
                    float target = s.Target, k = Math.Clamp(amount, 0, 1);
                    for (int z = z0; z <= z1; z++)
                    {
                        float dz = z * stepZ - d.Z;
                        int row = z * res;
                        for (int x = x0; x <= x1; x++)
                        {
                            float dx = x * stepX - d.X;
                            float w = Falloff(MathF.Sqrt(dx * dx + dz * dz) * inv, hard) * k;
                            if (w > 0) work[row + x] += (target - work[row + x]) * w;
                        }
                    }
                    break;
                }
                case TerrainTool.Smooth:
                    Smooth(rect, d, inv, hard, Math.Clamp(amount, 0, 1), r);
                    break;
            }
        }

        /// <summary>Blends towards a box average (kernel ~ 1/6 of the radius, at least one sample) read from the heights
        /// before this dab, via a summed-area table over the dab's rectangle plus the kernel margin.</summary>
        void Smooth(RectInt rect, TerrainDab d, float inv, float hard, float k, float r)
        {
            int kr = Math.Max(1, (int)MathF.Round(r / stepX / 6f));
            int ax0 = Math.Max(0, rect.x - kr), az0 = Math.Max(0, rect.y - kr);
            int ax1 = Math.Min(res - 1, rect.xMax - 1 + kr), az1 = Math.Min(res - 1, rect.yMax - 1 + kr);
            int w = ax1 - ax0 + 1, h = az1 - az0 + 1, sw = w + 1;
            int n = sw * (h + 1);
            if (satD.Length < n) satD = new double[Math.Max(n, satD.Length * 2)];
            for (int i = 0; i < sw; i++) satD[i] = 0;
            for (int z = 0; z < h; z++)
            {
                double rowSum = 0;
                int o = (z + 1) * sw, src = (az0 + z) * res + ax0;
                satD[o] = 0;
                for (int x = 0; x < w; x++) { rowSum += work[src + x]; satD[o + x + 1] = satD[o - sw + x + 1] + rowSum; }
            }
            // results first (the blur reads the pre-dab heights), then write
            int rw = rect.width, rh = rect.height;
            if (scratch.Length < rw * rh) scratch = new float[Math.Max(rw * rh, scratch.Length * 2)];
            for (int z = 0; z < rh; z++)
            {
                int gz = rect.y + z;
                int lz0 = Math.Max(az0, gz - kr) - az0, lz1 = Math.Min(az1, gz + kr) - az0 + 1;
                for (int x = 0; x < rw; x++)
                {
                    int gx = rect.x + x;
                    int lx0 = Math.Max(ax0, gx - kr) - ax0, lx1 = Math.Min(ax1, gx + kr) - ax0 + 1;
                    double sum = satD[lz1 * sw + lx1] - satD[lz0 * sw + lx1] - satD[lz1 * sw + lx0] + satD[lz0 * sw + lx0];
                    scratch[z * rw + x] = (float)(sum / ((lx1 - lx0) * (lz1 - lz0)));
                }
            }
            for (int z = 0; z < rh; z++)
            {
                int gz = rect.y + z;
                float dz = gz * stepZ - d.Z;
                for (int x = 0; x < rw; x++)
                {
                    int gx = rect.x + x;
                    float dx = gx * stepX - d.X;
                    float wt = Falloff(MathF.Sqrt(dx * dx + dz * dz) * inv, hard) * k;
                    if (wt > 0) { int i = gz * res + gx; work[i] += (scratch[z * rw + x] - work[i]) * wt; }
                }
            }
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
