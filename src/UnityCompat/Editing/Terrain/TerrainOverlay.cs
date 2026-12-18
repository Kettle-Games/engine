using System;
using UnityEngine;
using Kettle.World;

namespace Kettle.Compat.Editing
{
    /// <summary>What the terrain overlay shows (T2 views); any mix.</summary>
    [Flags] public enum TerrainOverlayMode { Off = 0, Slope = 1, Height = 2, Contours = 4, Water = 8 }

    /// <summary>
    /// Terrain overlays (docs/TerrainEditor.md, Views): slope bands, height bands and contour lines over the ground around
    /// the brush. The terrain draws through the project's own shader, so the overlay is a separate patch — a grid mesh draped on
    /// the heightfield a little above it, wearing a texture computed here one texel per height sample, drawn with
    /// Sprites/Default (alpha-blended, no depth write). Rebuilt only when the focus moves far, the heights change or the
    /// mode changes; nothing per frame otherwise.
    /// </summary>
    public static class TerrainOverlay
    {
        public static TerrainOverlayMode Mode
        {
            get => mode;
            set { if (mode == value) return; mode = value; dirty = true; Hook(); }
        }
        /// <summary>Where the overlay centres (the brush's last point on the ground); null = under the main camera's view.</summary>
        public static Vector3? Focus;
        /// <summary>Contour spacing in metres (a heavier line every fifth).</summary>
        public static float ContourStep = 5f;
        /// <summary>Set by the host: the surface height of the water nearest a world point (x, z), or NaN where no water
        /// is near. The Water overlay tints ground below it blue (deeper, darker) and draws the shoreline.</summary>
        public static Func<float, float, float> WaterLevel;
        static float[] levels;

        const int S = 256;          // height samples per side of the patch
        const int Sub = 2;          // texels per sample (contours are drawn anti-aliased at this resolution)
        const int N = S * Sub;      // texels per side
        const int V = S + 1;        // vertices per side: one per sample, so the patch follows the ground exactly
        const float Lift = 0.25f;

        static TerrainOverlayMode mode;
        static bool hooked, dirty = true;
        static GameObject go;
        static Mesh mesh;
        static Texture2D tex;
        static Vector3[] verts;
        static Vector2[] uvs;
        static Color[] colors;
        static int[] tris;
        static Terrain shownOn;
        static int shownVersion = int.MinValue, ox = int.MinValue, oz = int.MinValue;

        static void Hook()
        {
            if (hooked) return;
            hooked = true;
            PlayerLoop.PreLateUpdate += Update;
        }

        static void Update()
        {
            if (mode == TerrainOverlayMode.Off) { if (go) go.SetActive(false); return; }
            if (!FindFocus(out var t, out var local)) { if (go) go.SetActive(false); return; }
            var d = t.terrainData;
            int res = d.heightmapResolution;
            float sx = d.size.x / (res - 1), sz = d.size.z / (res - 1);
            int cx = (int)(local.x / sx), cz = (int)(local.z / sz);
            // re-centre only when the focus has wandered a quarter of the patch away
            bool far = Math.Abs(cx - (ox + S / 2)) > S / 4 || Math.Abs(cz - (oz + S / 2)) > S / 4;
            if (!dirty && !far && t == shownOn && d.version == shownVersion) { if (!go.activeSelf) go.SetActive(true); return; }
            if (far || t != shownOn) { ox = Math.Clamp(cx - S / 2, 0, Math.Max(0, res - 1 - S)); oz = Math.Clamp(cz - S / 2, 0, Math.Max(0, res - 1 - S)); }
            Build(t, d, res, sx, sz);
            shownOn = t; shownVersion = d.version; dirty = false;
        }

        static bool FindFocus(out Terrain terrain, out Vector3 local)
        {
            terrain = null; local = default;
            Vector3 p;
            if (Focus.HasValue) p = Focus.Value;
            else
            {
                var cam = Camera.main;
                if (!cam) return false;
                var ray = new Ray(cam.transform.position, cam.transform.forward);
                if (!TerrainBrush.Hit(ray, out terrain, out p, 600f)) p = cam.transform.position;
            }
            foreach (var t in Terrain.activeTerrains)
            {
                if (!t || t.terrainData == null) continue;
                var o = t.GetPosition(); var s = t.terrainData.size;
                if (p.x >= o.x && p.z >= o.z && p.x <= o.x + s.x && p.z <= o.z + s.z) { terrain = t; local = p - o; return true; }
            }
            return false;
        }

        static void Build(Terrain t, TerrainData d, int res, float sx, float sz)
        {
            if (go == null)
            {
                go = new GameObject("Terrain Overlay") { hideFlags = HideFlags.DontSave };
                go.AddComponent<MeshFilter>().sharedMesh = mesh = new Mesh { name = "Terrain Overlay", indexFormat = UnityEngine.Rendering.IndexFormat.UInt32 };
                tex = new Texture2D(N, N, TextureFormat.RGBA32, false) { name = "Terrain Overlay", wrapMode = TextureWrapMode.Clamp, filterMode = FilterMode.Bilinear };
                var mat = new Material(Shader.Find("Sprites/Default")) { name = "Terrain Overlay", mainTexture = tex };
                var mr = go.AddComponent<MeshRenderer>();
                mr.sharedMaterial = mat;
                mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
                mr.receiveShadows = false;
                verts = new Vector3[V * V]; uvs = new Vector2[V * V]; colors = new Color[V * V]; tris = new int[(V - 1) * (V - 1) * 6];
                int k = 0;
                for (int z = 0; z < V - 1; z++)
                    for (int x = 0; x < V - 1; x++)
                    {
                        int a = z * V + x;
                        tris[k++] = a; tris[k++] = a + V; tris[k++] = a + 1;
                        tris[k++] = a + 1; tris[k++] = a + V; tris[k++] = a + V + 1;
                    }
                for (int i = 0; i < colors.Length; i++) colors[i] = Color.white;
            }
            go.SetActive(true);
            var h = d.Heights;
            float hy = d.size.y;
            var o = t.GetPosition();
            for (int z = 0; z < V; z++)
                for (int x = 0; x < V; x++)
                {
                    int gx = Math.Min(res - 1, ox + x), gz = Math.Min(res - 1, oz + z);
                    float y = h[gz * res + gx] * hy;
                    // lift more on steep ground, where the terrain's own triangulation and LOD can sit above this one
                    float dx = (h[gz * res + Math.Min(res - 1, gx + 1)] - h[gz * res + Math.Max(0, gx - 1)]) * hy * 0.5f;
                    float dz = (h[Math.Min(res - 1, gz + 1) * res + gx] - h[Math.Max(0, gz - 1) * res + gx]) * hy * 0.5f;
                    verts[z * V + x] = new Vector3(o.x + gx * sx, o.y + y + Lift + 0.35f * MathF.Sqrt(dx * dx + dz * dz), o.z + gz * sz);
                    uvs[z * V + x] = new Vector2((x * Sub + 0.5f) / N, (z * Sub + 0.5f) / N);
                }
            mesh.vertices = verts; mesh.uv = uvs; mesh.colors = colors; mesh.triangles = tris;
            mesh.RecalculateBounds();

            // water levels, one per height sample of the patch (the host's lookup is not cheap)
            bool water = (mode & TerrainOverlayMode.Water) != 0 && WaterLevel != null;
            if (water)
            {
                levels ??= new float[S * S];
                for (int z = 0; z < S; z++)
                    for (int x = 0; x < S; x++)
                        levels[z * S + x] = WaterLevel(o.x + (ox + x) * sx, o.z + (oz + z) * sz);
            }
            var px = tex.Pixels32;
            float step = Math.Max(0.5f, ContourStep);
            float texel = Math.Min(sx, sz) / Sub;   // metres a texel covers
            for (int z = 0; z < N; z++)
                for (int x = 0; x < N; x++)
                {
                    // the height at this texel's centre, bilinear between samples, and its gradient (metres per metre)
                    float fx = ox + (x + 0.5f) / Sub - 0.5f, fz = oz + (z + 0.5f) / Sub - 0.5f;
                    int ix = Math.Clamp((int)fx, 0, res - 2), iz = Math.Clamp((int)fz, 0, res - 2);
                    float tx = Math.Clamp(fx - ix, 0, 1), tz = Math.Clamp(fz - iz, 0, 1);
                    int k = iz * res + ix;
                    float h00 = h[k] * hy, h10 = h[k + 1] * hy, h01 = h[k + res] * hy, h11 = h[k + res + 1] * hy;
                    float y0 = (h00 + (h10 - h00) * tx) + ((h01 + (h11 - h01) * tx) - (h00 + (h10 - h00) * tx)) * tz;
                    float gxm = ((h10 - h00) * (1 - tz) + (h11 - h01) * tz) / sx, gzm = ((h01 - h00) * (1 - tx) + (h11 - h10) * tx) / sz;
                    float grad = MathF.Sqrt(gxm * gxm + gzm * gzm);
                    float r = 0, g = 0, b = 0, a = 0;
                    if ((mode & TerrainOverlayMode.Slope) != 0)
                    {
                        float deg = MathF.Atan(grad) * (180f / MathF.PI);
                        // flat: faint green · walkable: yellow · steep: orange · cliff: red
                        if (deg < 15) { r = 0.35f; g = 0.9f; b = 0.4f; a = 0.15f; }
                        else if (deg < 30) { r = 1f; g = 0.9f; b = 0.25f; a = 0.4f; }
                        else if (deg < 45) { r = 1f; g = 0.5f; b = 0.15f; a = 0.5f; }
                        else { r = 1f; g = 0.15f; b = 0.15f; a = 0.6f; }
                    }
                    else if ((mode & TerrainOverlayMode.Height) != 0)
                    {
                        // 10 m bands, hue around the wheel every 120 m
                        float band = MathF.Floor(y0 / 10f);
                        float hue = (band * 10f / 120f) % 1f; if (hue < 0) hue += 1;
                        var c = Color.HSVToRGB(hue, 0.65f, 1f);
                        r = c.r; g = c.g; b = c.b; a = (band % 2 == 0) ? 0.35f : 0.25f;
                    }
                    if (water)
                    {
                        float lv = levels[Math.Min(S - 1, z / Sub) * S + Math.Min(S - 1, x / Sub)];
                        if (!float.IsNaN(lv))
                        {
                            float depth = lv - (y0 + o.y);
                            if (depth > 0)
                            {
                                // under the water's level: blue, darker with depth (down to 8 m)
                                float kd = Math.Clamp(depth / 8f, 0, 1);
                                float wr = 0.25f - 0.2f * kd, wg = 0.6f - 0.35f * kd, wb = 1f - 0.3f * kd, wa = 0.35f + 0.35f * kd;
                                r = r * (1 - wa) + wr * wa; g = g * (1 - wa) + wg * wa; b = b * (1 - wa) + wb * wa; a = a + (1 - a) * wa;
                            }
                            // the shoreline: where the ground crosses the level, a texel and a half wide
                            float sd = Math.Abs(depth) / Math.Max(grad, 1e-3f);
                            float la = Math.Clamp(1 - (sd - texel) / texel, 0, 1) * 0.9f;
                            if (la > 0) { r = r * (1 - la) + 0.1f * la; g = g * (1 - la) + 0.85f * la; b = b * (1 - la) + 1f * la; a = a + (1 - a) * la; }
                        }
                    }
                    if ((mode & TerrainOverlayMode.Contours) != 0 && grad > 1e-4f)
                    {
                        // distance (metres across the ground) to the nearest contour, from the height's distance to a
                        // multiple of the step over the gradient; lines a texel and a half wide, anti-aliased
                        float q = y0 / step, f = q - MathF.Floor(q);
                        float nearest = f < 0.5f ? MathF.Floor(q) : MathF.Floor(q) + 1;
                        float dist = MathF.Min(f, 1 - f) * step / grad;
                        bool major = ((int)nearest % 5) == 0;
                        float width = texel * (major ? 1.1f : 0.7f);
                        float la = Math.Clamp(1 - (dist - width) / texel, 0, 1) * (major ? 0.85f : 0.6f);
                        if (la > 0)
                        {
                            const float lc = 0.08f;
                            r = r * (1 - la) + lc * la; g = g * (1 - la) + lc * la; b = b * (1 - la) + lc * la; a = a + (1 - a) * la;
                        }
                    }
                    // straight alpha: Sprites/Default premultiplies in its fragment shader
                    px[z * N + x] = new Color32((byte)(r * 255), (byte)(g * 255), (byte)(b * 255), (byte)(a * 255));
                }
            tex.Apply();
        }
    }
}
