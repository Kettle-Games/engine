using System;

namespace Kettle.World
{
    /// <summary>
    /// The height tools' maths over any grid of heights in metres (row = z, <c>res</c> samples a side, <c>step</c> metres
    /// apart, sample 0 at local 0): the sculptor runs it on the live terrain, the world regenerator on the generator's own
    /// grid (landform strokes go in after a generator's early shapes). One instance per user: it owns its scratch buffers.
    /// </summary>
    /// <summary>A rectangle of grid samples (x, z: the first column and row; w, h: how many).</summary>
    public readonly struct GridRect
    {
        public readonly int X, Z, W, H;
        public GridRect(int x, int z, int w, int h) { X = x; Z = z; W = w; H = h; }
        public int XMax => X + W;
        public int ZMax => Z + H;
        public bool IsEmpty => W <= 0 || H <= 0;
    }

    public sealed class HeightRaster
    {
        float[] scratch = new float[4096];
        double[] satD = new double[4096];

        /// <summary>A brush's weight at <paramref name="t"/> = distance / radius: 1 inside the hard core, a smoothstep to 0 at
        /// the edge.</summary>
        public static float Falloff(float t, float hardness)
        {
            if (t >= 1f) return 0f;
            if (t <= hardness) return 1f;
            float u = (t - hardness) / Math.Max(1e-4f, 1f - hardness);
            return 1f - u * u * (3f - 2f * u);
        }

        /// <summary>True for the tools that change heights (not paint or scatter).</summary>
        public static bool Shapes(TerrainTool t) => t != TerrainTool.Paint && t != TerrainTool.Scatter && t != TerrainTool.Erase;

        /// <summary>The tools whose strength is metres per dab (the rest blend 0..1).</summary>
        public static bool Additive(TerrainTool t) => t == TerrainTool.Raise || t == TerrainTool.Lower || t == TerrainTool.Roughen;

        /// <summary>Applies one dab to <paramref name="h"/>; <paramref name="rect"/> is the samples it may have changed.</summary>
        public void Apply(float[] h, int res, float stepX, float stepZ, TerrainStroke s, TerrainDab d, float opacity, out GridRect rect)
        {
            rect = default;
            if (!Shapes(s.Tool)) return;
            float r = Math.Max(s.Radius, stepX * 0.75f);
            if (s.Tool == TerrainTool.Grab && d.DX == 0 && d.DZ == 0) return;
            // Grab and erode reach past the brush (what is pulled in, where sediment settles)
            float reach = s.Tool == TerrainTool.Grab ? r + MathF.Sqrt(d.DX * d.DX + d.DZ * d.DZ) : r;
            int x0 = Math.Max(0, (int)MathF.Floor((d.X - reach) / stepX)), x1 = Math.Min(res - 1, (int)MathF.Ceiling((d.X + reach) / stepX));
            int z0 = Math.Max(0, (int)MathF.Floor((d.Z - reach) / stepZ)), z1 = Math.Min(res - 1, (int)MathF.Ceiling((d.Z + reach) / stepZ));
            if (x1 < x0 || z1 < z0) return;
            rect = new GridRect(x0, z0, x1 - x0 + 1, z1 - z0 + 1);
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
                            if (w > 0) h[row + x] += sign * amount * w;
                        }
                    }
                    break;
                }
                case TerrainTool.Flatten:
                {
                    float target = s.Target, k = Math.Clamp(amount, 0, 1);
                    // a sloped plane is measured from the stroke's first dab (the same in either grid)
                    float px0 = s.Dabs.Count > 0 ? s.Dabs[0].X : d.X, pz0 = s.Dabs.Count > 0 ? s.Dabs[0].Z : d.Z;
                    for (int z = z0; z <= z1; z++)
                    {
                        float dz = z * stepZ - d.Z;
                        int row = z * res;
                        float rowTarget = target + s.PlaneZ * (z * stepZ - pz0);
                        for (int x = x0; x <= x1; x++)
                        {
                            float dx = x * stepX - d.X;
                            float w = Falloff(MathF.Sqrt(dx * dx + dz * dz) * inv, hard) * k;
                            if (w > 0) h[row + x] += (rowTarget + s.PlaneX * (x * stepX - px0) - h[row + x]) * w;
                        }
                    }
                    break;
                }
                case TerrainTool.Smooth:
                    Smooth(h, res, stepX, stepZ, rect, d, inv, hard, Math.Clamp(amount, 0, 1), r, 0);
                    break;
                case TerrainTool.Relax:
                    // a one-sample kernel: takes the jaggies off and keeps the big shapes
                    Smooth(h, res, stepX, stepZ, rect, d, inv, hard, Math.Clamp(amount, 0, 1), r, 1);
                    break;
                case TerrainTool.Sharpen:
                    // the other way from smoothing: away from the local average (crests rise, gullies sink)
                    Smooth(h, res, stepX, stepZ, rect, d, inv, hard, -Math.Clamp(amount, 0, 1) * 0.5f, r, 0);
                    break;
                case TerrainTool.Terrace:
                {
                    float step = s.Step > 0.05f ? s.Step : 4f, k = Math.Clamp(amount, 0, 1);
                    for (int z = z0; z <= z1; z++)
                    {
                        float dz = z * stepZ - d.Z;
                        int row = z * res;
                        for (int x = x0; x <= x1; x++)
                        {
                            float dx = x * stepX - d.X;
                            float w = Falloff(MathF.Sqrt(dx * dx + dz * dz) * inv, hard) * k;
                            if (w <= 0) continue;
                            float v = h[row + x] / step, fl = MathF.Floor(v), f = v - fl;
                            f = f * f * f * f;   // flat treads, the rise at the top of each band
                            h[row + x] += ((fl + f) * step - h[row + x]) * w;
                        }
                    }
                    break;
                }
                case TerrainTool.Roughen:
                {
                    float scale = s.Step > 0.1f ? s.Step : 6f, f = 1f / scale;
                    for (int z = z0; z <= z1; z++)
                    {
                        float dz = z * stepZ - d.Z;
                        int row = z * res;
                        for (int x = x0; x <= x1; x++)
                        {
                            float dx = x * stepX - d.X;
                            float w = Falloff(MathF.Sqrt(dx * dx + dz * dz) * inv, hard);
                            if (w > 0) h[row + x] += amount * w * Fbm(x * stepX * f, z * stepZ * f);
                        }
                    }
                    break;
                }
                case TerrainTool.Grab:
                    Grab(h, res, stepX, stepZ, rect, d, inv, hard, Math.Clamp(s.Strength * Math.Clamp(opacity, 0, 1), 0, 1));
                    break;
                case TerrainTool.Clone:
                {
                    float k = Math.Clamp(amount, 0, 1);
                    for (int z = z0; z <= z1; z++)
                    {
                        float dz = z * stepZ - d.Z;
                        int row = z * res;
                        for (int x = x0; x <= x1; x++)
                        {
                            float dx = x * stepX - d.X;
                            float w = Falloff(MathF.Sqrt(dx * dx + dz * dz) * inv, hard) * k;
                            if (w > 0) h[row + x] += (Sample(h, res, (x * stepX + s.OffsetX) / stepX, (z * stepZ + s.OffsetZ) / stepZ) - h[row + x]) * w;
                        }
                    }
                    break;
                }
                case TerrainTool.Erode:
                    Erode(h, res, stepX, stepZ, rect, d, inv, hard, Math.Clamp(amount, 0, 1));
                    break;
            }
        }

        /// <summary>Bilinear height at fractional sample coordinates (clamped to the grid).</summary>
        static float Sample(float[] h, int res, float fx, float fz)
        {
            fx = Math.Clamp(fx, 0, res - 1.001f); fz = Math.Clamp(fz, 0, res - 1.001f);
            int ix = (int)fx, iz = (int)fz; float tx = fx - ix, tz = fz - iz;
            int i = iz * res + ix;
            float a = h[i] + (h[i + 1] - h[i]) * tx, b = h[i + res] + (h[i + res + 1] - h[i + res]) * tx;
            return a + (b - a) * tz;
        }

        /// <summary>Value noise, 3 octaves, about -1..1; a pure function of the position so replays match.</summary>
        static float Fbm(float x, float z)
        {
            float sum = 0, amp = 0.6f;
            for (int o = 0; o < 3; o++) { sum += amp * Value(x, z); x = x * 2.03f + 17.1f; z = z * 2.03f - 9.7f; amp *= 0.5f; }
            return sum;
        }

        static float Value(float x, float z)
        {
            int ix = (int)MathF.Floor(x), iz = (int)MathF.Floor(z);
            float tx = x - ix, tz = z - iz;
            tx = tx * tx * (3 - 2 * tx); tz = tz * tz * (3 - 2 * tz);
            float a = Hash(ix, iz), b = Hash(ix + 1, iz), c = Hash(ix, iz + 1), e = Hash(ix + 1, iz + 1);
            return (a + (b - a) * tx) + ((c + (e - c) * tx) - (a + (b - a) * tx)) * tz;
        }

        static float Hash(int x, int z)
        {
            uint h = (uint)x * 0x8da6b343u ^ (uint)z * 0xd8163841u;
            h ^= h >> 13; h *= 0x5bd1e995u; h ^= h >> 15;
            return (h & 0xFFFFFF) / (float)0x7FFFFF - 1f;
        }

        /// <summary>Pulls the ground: each sample takes the height from where the pull came from, weighted by the brush
        /// (read from the heights before this dab).</summary>
        void Grab(float[] h, int res, float stepX, float stepZ, GridRect rect, TerrainDab d, float inv, float hard, float k)
        {
            int rw = rect.W, rh = rect.H;
            if (scratch.Length < rw * rh) scratch = new float[Math.Max(rw * rh, scratch.Length * 2)];
            for (int z = 0; z < rh; z++) Array.Copy(h, (rect.Z + z) * res + rect.X, scratch, z * rw, rw);
            float SampleOld(float fx, float fz)
            {
                fx = Math.Clamp(fx - rect.X, 0, rw - 1.001f); fz = Math.Clamp(fz - rect.Z, 0, rh - 1.001f);
                int ix = (int)fx, iz = (int)fz; float tx = fx - ix, tz = fz - iz;
                int i = iz * rw + ix;
                if (rw < 2 || rh < 2) return scratch[i];
                float a = scratch[i] + (scratch[i + 1] - scratch[i]) * tx, b = scratch[i + rw] + (scratch[i + rw + 1] - scratch[i + rw]) * tx;
                return a + (b - a) * tz;
            }
            // the brush sits where the pull ends: the ground under it came from (p - pull)
            float cx = d.X + d.DX, cz = d.Z + d.DZ;
            for (int z = rect.Z; z < rect.ZMax; z++)
            {
                float dz = z * stepZ - cz;
                for (int x = rect.X; x < rect.XMax; x++)
                {
                    float dx = x * stepX - cx;
                    float w = Falloff(MathF.Sqrt(dx * dx + dz * dz) * inv, hard) * k;
                    if (w <= 0) continue;
                    h[z * res + x] = SampleOld((x * stepX - d.DX * w) / stepX, (z * stepZ - d.DZ * w) / stepZ);
                }
            }
        }

        /// <summary>A 5×5 disc kernel that sums to 1.</summary>
        static readonly float[] Disc = MakeDisc();
        static float[] MakeDisc()
        {
            var k = new float[25]; float sum = 0;
            for (int z = -2; z <= 2; z++) for (int x = -2; x <= 2; x++) { float q = Math.Max(0, 2.5f - MathF.Sqrt(x * x + z * z)); k[(z + 2) * 5 + x + 2] = q; sum += q; }
            for (int i = 0; i < 25; i++) k[i] /= sum;
            return k;
        }

        /// <summary>Local erosion: water droplets that pick up ground on steep runs and drop it where they slow
        /// (hydraulic), then a pass that slumps slopes past the angle of repose (thermal). Seeded from the dab, so a replay
        /// erodes the same way.</summary>
        void Erode(float[] h, int res, float stepX, float stepZ, GridRect rect, TerrainDab d, float inv, float hard, float k)
        {
            if (k <= 0) return;
            uint seed = (uint)(d.X * 1000) * 2654435761u ^ (uint)(d.Z * 1000) * 40503u;
            float Rand() { seed ^= seed << 13; seed ^= seed >> 17; seed ^= seed << 5; return (seed & 0xFFFFFF) / 16777216f; }
            float r = 1f / inv;
            int drops = 12 + (int)(36 * k);
            for (int n = 0; n < drops; n++)
            {
                float a = Rand() * MathF.PI * 2, rr = r * MathF.Sqrt(Rand());
                float px = (d.X + MathF.Cos(a) * rr) / stepX, pz = (d.Z + MathF.Sin(a) * rr) / stepZ;
                float vx = 0, vz = 0, speed = 1, water = 1, sediment = 0;
                for (int life = 0; life < 40; life++)
                {
                    int ix = (int)px, iz = (int)pz;
                    if (ix < rect.X || iz < rect.Z || ix >= rect.XMax - 1 || iz >= rect.ZMax - 1) break;
                    float tx = px - ix, tz = pz - iz;
                    int i = iz * res + ix;
                    float h00 = h[i], h10 = h[i + 1], h01 = h[i + res], h11 = h[i + res + 1];
                    float gx = (h10 - h00) * (1 - tz) + (h11 - h01) * tz, gz = (h01 - h00) * (1 - tx) + (h11 - h10) * tx;
                    float here = h00 + (h10 - h00) * tx + ((h01 + (h11 - h01) * tx) - (h00 + (h10 - h00) * tx)) * tz;
                    vx = vx * 0.3f - gx * 0.7f; vz = vz * 0.3f - gz * 0.7f;
                    float len = MathF.Sqrt(vx * vx + vz * vz);
                    if (len < 1e-5f) break;
                    vx /= len; vz /= len;
                    float nx = px + vx, nz = pz + vz;
                    if (nx < rect.X || nz < rect.Z || nx >= rect.XMax - 1 || nz >= rect.ZMax - 1) break;
                    float there = Sample(h, res, nx, nz), dh = there - here;
                    float wb = Falloff(MathF.Sqrt((px * stepX - d.X) * (px * stepX - d.X) + (pz * stepZ - d.Z) * (pz * stepZ - d.Z)) * inv, hard);
                    float capacity = Math.Max(-dh, 0.01f) * speed * water * 4f;
                    // ground is taken and laid over a small disc around the drop (at one point it digs pits and
                    // leaves grit, not rills and fans)
                    float change = sediment > capacity || dh > 0
                        ? (dh > 0 ? Math.Min(dh, sediment) : (sediment - capacity) * 0.3f)
                        : -Math.Min((capacity - sediment) * 0.3f, -dh) * k * wb;
                    sediment -= change;
                    for (int oz = -2; oz <= 2; oz++)
                        for (int ox = -2; ox <= 2; ox++)
                        {
                            float q = Disc[(oz + 2) * 5 + ox + 2];
                            int qx = ix + ox, qz = iz + oz;
                            if (q > 0 && qx >= rect.X && qz >= rect.Z && qx < rect.XMax && qz < rect.ZMax) h[qz * res + qx] += change * q;
                        }
                    speed = MathF.Sqrt(Math.Max(0.01f, speed * speed - dh * 4f));
                    water *= 0.97f;
                    px = nx; pz = nz;
                }
            }
            // thermal: slopes steeper than ~38 degrees slump towards their lowest neighbour
            float talus = 0.78f * stepX;
            int rw = rect.W, rh = rect.H;
            if (scratch.Length < rw * rh) scratch = new float[Math.Max(rw * rh, scratch.Length * 2)];
            for (int z = 0; z < rh; z++) Array.Copy(h, (rect.Z + z) * res + rect.X, scratch, z * rw, rw);
            Span<int> offsets = stackalloc int[] { -1, 1, -rw, rw };
            for (int z = 1; z < rh - 1; z++)
            {
                float dz = (rect.Z + z) * stepZ - d.Z;
                for (int x = 1; x < rw - 1; x++)
                {
                    float dx = (rect.X + x) * stepX - d.X;
                    float w = Falloff(MathF.Sqrt(dx * dx + dz * dz) * inv, hard) * k;
                    if (w <= 0) continue;
                    int c = z * rw + x;
                    int lo = c; float drop = 0;
                    foreach (int o in offsets)
                        if (scratch[c] - scratch[c + o] > drop) { drop = scratch[c] - scratch[c + o]; lo = c + o; }
                    if (drop <= talus) continue;
                    float move = (drop - talus) * 0.25f * w;
                    int gc = (rect.Z + z) * res + rect.X + x, gl = (rect.Z + lo / rw) * res + rect.X + lo % rw;
                    h[gc] -= move; h[gl] += move;
                }
            }
        }

        /// <summary>Blends towards a box average (kernel ~ 1/6 of the radius, at least one sample) read from the heights
        /// before this dab, via a summed-area table over the dab's rectangle plus the kernel margin.</summary>
        void Smooth(float[] work, int res, float stepX, float stepZ, GridRect rect, TerrainDab d, float inv, float hard, float k, float r, int kernel)
        {
            int kr = kernel > 0 ? kernel : Math.Max(1, (int)MathF.Round(r / stepX / 6f));
            int ax0 = Math.Max(0, rect.X - kr), az0 = Math.Max(0, rect.Z - kr);
            int ax1 = Math.Min(res - 1, rect.XMax - 1 + kr), az1 = Math.Min(res - 1, rect.ZMax - 1 + kr);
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
            int rw = rect.W, rh = rect.H;
            if (scratch.Length < rw * rh) scratch = new float[Math.Max(rw * rh, scratch.Length * 2)];
            for (int z = 0; z < rh; z++)
            {
                int gz = rect.Z + z;
                int lz0 = Math.Max(az0, gz - kr) - az0, lz1 = Math.Min(az1, gz + kr) - az0 + 1;
                for (int x = 0; x < rw; x++)
                {
                    int gx = rect.X + x;
                    int lx0 = Math.Max(ax0, gx - kr) - ax0, lx1 = Math.Min(ax1, gx + kr) - ax0 + 1;
                    double sum = satD[lz1 * sw + lx1] - satD[lz0 * sw + lx1] - satD[lz1 * sw + lx0] + satD[lz0 * sw + lx0];
                    scratch[z * rw + x] = (float)(sum / ((lx1 - lx0) * (lz1 - lz0)));
                }
            }
            for (int z = 0; z < rh; z++)
            {
                int gz = rect.Z + z;
                float dz = gz * stepZ - d.Z;
                for (int x = 0; x < rw; x++)
                {
                    int gx = rect.X + x;
                    float dx = gx * stepX - d.X;
                    float wt = Falloff(MathF.Sqrt(dx * dx + dz * dz) * inv, hard) * k;
                    if (wt > 0) { int i = gz * res + gx; work[i] += (scratch[z * rw + x] - work[i]) * wt; }
                }
            }
        }
    }
}
