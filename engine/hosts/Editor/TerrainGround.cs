using System.Numerics;



/// <summary>The editor's ground under the pointer: the first terrain a ray meets (so a prefab dropped from the library
/// lands on the hills, not under them at y = 0). Marches the ray a metre at a time over each enabled terrain, then
/// halves the step to the surface. Nothing allocates.</summary>
static class TerrainGround
{
    const float Far = 2000, Step = 1;

    public static Vector3? Hit(Vector3 from, Vector3 dir)
    {
        Vector3? best = null;
        float bestT = float.MaxValue;
        foreach (var t in Kettle.Terrain.Terrain.activeTerrains)
        {
            if (t == null || t.terrainData is not { } data) continue;
            var at = t.transform.position;
            var size = data.size * t.transform.lossyScale;
            bool Inside(Vector3 p) => p.X >= at.X && p.Z >= at.Z && p.X <= at.X + size.X && p.Z <= at.Z + size.Z;
            float Above(Vector3 p) => p.Y - (at.Y + t.SampleHeight(p));
            float prev = 0;
            bool wasAbove = false, wasInside = false;
            for (float s = 0; s <= MathF.Min(Far, bestT); s += Step)
            {
                var p = from + dir * s;
                bool inside = Inside(p);
                if (inside)
                {
                    bool above = Above(p) >= 0;
                    if (wasInside && wasAbove && !above)
                    {
                        float lo = prev, hi = s;
                        for (int i = 0; i < 14; i++)
                        {
                            float mid = (lo + hi) / 2;
                            if (Above(from + dir * mid) >= 0) lo = mid; else hi = mid;
                        }
                        if (hi < bestT) { bestT = hi; best = from + dir * hi; }
                        break;
                    }
                    wasAbove = above;
                }
                wasInside = inside;
                prev = s;
            }
        }
        return best;
    }
}
