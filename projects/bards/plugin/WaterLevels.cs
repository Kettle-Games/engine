using System;
using Kettle.Compat.Editing;
using UnityEngine;

namespace Bards.Host
{
    /// <summary>
    /// The terrain overlay's water level (docs/TerrainEditor.md, Views: "water level"): the surface of the water nearest a
    /// point, from Bards' WaterBody components: lakes, ponds, the moat and swamps within 60 m of their edge, rivers within
    /// 40 m of their banks (the surface along the river, between its points). NaN elsewhere.
    /// </summary>
    static class WaterLevels
    {
        const float Reach = 60f, RiverReach = 40f;

        public static void Install() => TerrainOverlay.WaterLevel = Level;

        static float Level(float x, float z)
        {
            float best = float.MaxValue, level = float.NaN;
            foreach (var w in WaterBody.All)
            {
                if (!w || !w.isActiveAndEnabled) continue;
                switch (w.outline)
                {
                    case WaterBody.Outline.Circle:
                    {
                        float d = Mathf.Sqrt((x - w.centre.x) * (x - w.centre.x) + (z - w.centre.y) * (z - w.centre.y));
                        float edge = d > w.radius ? d - w.radius : w.innerRadius > 0 && d < w.innerRadius ? w.innerRadius - d : 0f;
                        if (edge < Reach && edge < best) { best = edge; level = w.surface; }
                        break;
                    }
                    case WaterBody.Outline.Rectangle:
                    {
                        var local = Quaternion.Euler(0, -w.yaw, 0) * new Vector3(x - w.centre.x, 0, z - w.centre.y);
                        float ex = Math.Max(0, Math.Abs(local.x) - w.size.x * 0.5f), ez = Math.Max(0, Math.Abs(local.z) - w.size.y * 0.5f);
                        float edge = Mathf.Sqrt(ex * ex + ez * ez);
                        if (edge < Reach && edge < best) { best = edge; level = w.surface; }
                        break;
                    }
                    case WaterBody.Outline.River:
                    {
                        var p = w.riverPoints;
                        if (p == null || p.Length < 2) break;
                        for (int i = 0; i + 1 < p.Length; i++)
                        {
                            float ax = p[i].x, az = p[i].z, dx = p[i + 1].x - ax, dz = p[i + 1].z - az, len2 = dx * dx + dz * dz;
                            if (len2 < 1e-4f) continue;
                            float t = Mathf.Clamp01(((x - ax) * dx + (z - az) * dz) / len2);
                            float qx = ax + dx * t - x, qz = az + dz * t - z;
                            float half = w.riverWidths != null && w.riverWidths.Length > i + 1 ? Mathf.Lerp(w.riverWidths[i], w.riverWidths[i + 1], t) * 0.5f : 3f;
                            float edge = Math.Max(0, Mathf.Sqrt(qx * qx + qz * qz) - half);
                            if (edge < RiverReach && edge < best) { best = edge; level = Mathf.Lerp(p[i].y, p[i + 1].y, t); }
                        }
                        break;
                    }
                }
            }
            return level;
        }
    }
}
