using System;
using UnityEngine;

namespace Kettle.Compat.Editing
{
    /// <summary>
    /// The height tools' maths over any grid of heights in metres (row = z, <c>res</c> samples a side, <c>step</c> metres
    /// apart, sample 0 at local 0): the sculptor runs it on the live terrain, the world regenerator on the generator's own
    /// grid (landform strokes go in after Bards' early shapes). One instance per user: it owns its scratch buffers.
    /// </summary>
    public sealed class HeightRaster
    {
        float[] scratch = new float[4096];
        double[] satD = new double[4096];

        /// <summary>True for the tools that change heights (not paint or scatter).</summary>
        public static bool Shapes(TerrainTool t) => t == TerrainTool.Raise || t == TerrainTool.Lower || t == TerrainTool.Smooth || t == TerrainTool.Flatten;

        /// <summary>Applies one dab to <paramref name="h"/>; <paramref name="rect"/> is the samples it may have changed.</summary>
        public void Apply(float[] h, int res, float stepX, float stepZ, TerrainStroke s, TerrainDab d, float opacity, out RectInt rect)
        {
            rect = default;
            if (!Shapes(s.Tool)) return;
            float r = Math.Max(s.Radius, stepX * 0.75f);
            int x0 = Math.Max(0, (int)MathF.Floor((d.X - r) / stepX)), x1 = Math.Min(res - 1, (int)MathF.Ceiling((d.X + r) / stepX));
            int z0 = Math.Max(0, (int)MathF.Floor((d.Z - r) / stepZ)), z1 = Math.Min(res - 1, (int)MathF.Ceiling((d.Z + r) / stepZ));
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
                            float w = TerrainSculptor.Falloff(MathF.Sqrt(dx * dx + dz * dz) * inv, hard);
                            if (w > 0) h[row + x] += sign * amount * w;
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
                            float w = TerrainSculptor.Falloff(MathF.Sqrt(dx * dx + dz * dz) * inv, hard) * k;
                            if (w > 0) h[row + x] += (target - h[row + x]) * w;
                        }
                    }
                    break;
                }
                case TerrainTool.Smooth:
                    Smooth(h, res, stepX, stepZ, rect, d, inv, hard, Math.Clamp(amount, 0, 1), r);
                    break;
            }
        }

        /// <summary>Blends towards a box average (kernel ~ 1/6 of the radius, at least one sample) read from the heights
        /// before this dab, via a summed-area table over the dab's rectangle plus the kernel margin.</summary>
        void Smooth(float[] work, int res, float stepX, float stepZ, RectInt rect, TerrainDab d, float inv, float hard, float k, float r)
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
                    float wt = TerrainSculptor.Falloff(MathF.Sqrt(dx * dx + dz * dz) * inv, hard) * k;
                    if (wt > 0) { int i = gz * res + gx; work[i] += (scratch[z * rw + x] - work[i]) * wt; }
                }
            }
        }
    }
}
