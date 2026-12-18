using System;
using UnityEngine;
using Kettle.World;

namespace Kettle.Compat.Editing
{
    /// <summary>
    /// The sculpting brush, independent of the input device: anything that can make a ray (the editor's mouse, a VR
    /// controller, a script) calls <see cref="Hit"/>, then <see cref="Begin"/> / <see cref="Move"/> / <see cref="End"/>
    /// with a pressure (pen pressure, trigger travel, 1 for a mouse). Dabs are laid along the path every quarter radius
    /// and rounded to millimetres, so what is drawn live is exactly what the file replays.
    /// </summary>
    public sealed class TerrainBrush
    {
        /// <summary>Every tool in the order the tool wheels (desktop and VR) and the Terrain window show them.</summary>
        public static readonly TerrainTool[] Tools =
        {
            TerrainTool.Raise, TerrainTool.Lower, TerrainTool.Smooth, TerrainTool.Flatten, TerrainTool.Terrace, TerrainTool.Roughen, TerrainTool.Sharpen,
            TerrainTool.Relax, TerrainTool.Grab, TerrainTool.Clone, TerrainTool.Erode, TerrainTool.Paint, TerrainTool.Scatter, TerrainTool.Erase,
        };

        static readonly string[] names = Enum.GetNames(typeof(TerrainTool));
        public static string Name(TerrainTool t) => (uint)t < (uint)names.Length ? names[(int)t] : "?";

        /// <summary>A short line on what the tool does, for tooltips and the wheel's centre.</summary>
        public static string Hint(TerrainTool t) => t switch
        {
            TerrainTool.Raise => "Builds the ground up (Shift lowers)",
            TerrainTool.Lower => "Digs the ground down (Shift raises)",
            TerrainTool.Smooth => "Evens out bumps (Ctrl with any tool)",
            TerrainTool.Flatten => "Levels to the height where the stroke starts",
            TerrainTool.Terrace => "Steps the slope into flat treads",
            TerrainTool.Roughen => "Adds bumpy noise at the chosen scale",
            TerrainTool.Sharpen => "Pinches crests and gullies sharper",
            TerrainTool.Relax => "Takes off small jaggies, keeps the shapes",
            TerrainTool.Grab => "Takes the ground under the brush and pulls it",
            TerrainTool.Clone => "Copies ground from the source (Alt+click sets it)",
            TerrainTool.Erode => "Water and slumping wear the slope down",
            TerrainTool.Paint => "Paints a ground colour",
            TerrainTool.Scatter => "Places props of a kind",
            _ => "Removes props",
        };

        /// <summary>The brush colour each tool shows in the scene (RGB).</summary>
        public static UnityEngine.Color ColorOf(TerrainTool t) => t switch
        {
            TerrainTool.Lower => new UnityEngine.Color(1f, 0.47f, 0.35f), TerrainTool.Smooth => new UnityEngine.Color(0.48f, 0.82f, 1f),
            TerrainTool.Flatten => new UnityEngine.Color(0.7f, 0.94f, 0.48f), TerrainTool.Terrace => new UnityEngine.Color(0.95f, 0.78f, 0.45f),
            TerrainTool.Roughen => new UnityEngine.Color(0.85f, 0.6f, 0.95f), TerrainTool.Sharpen => new UnityEngine.Color(1f, 0.85f, 0.3f),
            TerrainTool.Relax => new UnityEngine.Color(0.6f, 0.95f, 0.9f), TerrainTool.Grab => new UnityEngine.Color(1f, 0.62f, 0.2f),
            TerrainTool.Clone => new UnityEngine.Color(0.55f, 0.7f, 1f), TerrainTool.Erode => new UnityEngine.Color(0.75f, 0.6f, 0.45f),
            TerrainTool.Paint => UnityEngine.Color.white, TerrainTool.Scatter => new UnityEngine.Color(0.5f, 0.9f, 0.5f), TerrainTool.Erase => new UnityEngine.Color(1f, 0.4f, 0.6f),
            _ => new UnityEngine.Color(1f, 0.9f, 0.48f),
        };

        public TerrainTool Tool = TerrainTool.Raise;
        public float Radius = 12f, Strength = 0.3f, Hardness = 0.3f;
        /// <summary>Paint: the colour ("#rrggbb") and its palette name.</summary>
        public string Color = "#5e9c4a", ColorName = "Grass";
        /// <summary>Scatter / erase: the kind ("" erases any) and instances per 100 m².</summary>
        public string Kind = "";
        public float Density = 1f;
        /// <summary>Terrace: the step height (m). Roughen: the noise's feature size (m).</summary>
        public float TerraceStep = 4f, RoughScale = 6f;
        /// <summary>Clone: the world point the ground is copied from, set before the stroke (null = not set).</summary>
        public Vector3? CloneSource;
        /// <summary>Flatten: three points on the ground (world) set a sloped plane to flatten to; fewer = level, at the
        /// height where the stroke starts.</summary>
        public readonly System.Collections.Generic.List<Vector3> PlanePoints = new System.Collections.Generic.List<Vector3>();

        /// <summary>The plane through <see cref="PlanePoints"/>: height = a + bx·x + bz·z (world), or false if they don't make one.</summary>
        public bool Plane(out float a, out float bx, out float bz)
        {
            a = bx = bz = 0;
            if (PlanePoints.Count < 3) return false;
            Vector3 p0 = PlanePoints[0], p1 = PlanePoints[1], p2 = PlanePoints[2];
            float x1 = p1.x - p0.x, z1 = p1.z - p0.z, y1 = p1.y - p0.y, x2 = p2.x - p0.x, z2 = p2.z - p0.z, y2 = p2.y - p0.y;
            float det = x1 * z2 - x2 * z1;
            if (Math.Abs(det) < 1e-3f) return false;   // in a line
            bx = (y1 * z2 - y2 * z1) / det; bz = (x1 * y2 - x2 * y1) / det;
            a = p0.y - bx * p0.x - bz * p0.z;
            return true;
        }
        /// <summary>Spacing between dabs, as a fraction of the radius.</summary>
        public float Spacing = 0.25f;
        /// <summary>Dabs per second while the brush is held still (an airbrush: holding keeps building). 0 = only by distance.</summary>
        public float Rate = 15f;
        /// <summary>Index of the layer new strokes go into (clamped to the terrain's layers).</summary>
        public int LayerIndex;

        readonly TerrainEdits edits;
        TerrainSculptor active;
        TerrainEditLayer layer;
        TerrainStroke stroke;
        Vector3 lastLocal;
        float carry, idle;

        internal TerrainBrush(TerrainEdits e) { edits = e; }

        public bool Stroking => stroke != null;
        public TerrainSculptor Active => active;

        /// <summary>Where a world ray first meets an active terrain (marching the heightfield, then bisecting).</summary>
        public static bool Hit(Ray ray, out Terrain terrain, out Vector3 point, float maxDistance = 4000f)
        {
            terrain = null; point = default;
            float best = maxDistance;
            foreach (var t in Terrain.activeTerrains)
            {
                var d = t ? t.terrainData : null;
                if (d == null) continue;
                if (MarchTerrain(t, d, ray, best, out float dist)) { best = dist; terrain = t; point = ray.GetPoint(dist); }
            }
            return terrain != null;
        }

        static bool MarchTerrain(Terrain t, TerrainData d, Ray ray, float maxDist, out float dist)
        {
            dist = 0;
            var o = t.GetPosition(); var size = d.size;
            float step = Math.Max(0.25f, size.x / (d.heightmapResolution - 1));
            float Above(float s)
            {
                var p = ray.GetPoint(s);
                float nx = (p.x - o.x) / size.x, nz = (p.z - o.z) / size.z;
                if (nx < 0 || nx > 1 || nz < 0 || nz > 1) return float.NaN;
                return p.y - o.y - d.GetInterpolatedHeight(nx, nz);
            }
            float prevS = 0, prev = Above(0);
            for (float s = step; s <= maxDist; s += step)
            {
                float a = Above(s);
                if (!float.IsNaN(a) && !float.IsNaN(prev) && prev > 0 && a <= 0)
                {
                    float lo = prevS, hi = s;
                    for (int i = 0; i < 12; i++) { float m = (lo + hi) * 0.5f; if (Above(m) > 0) lo = m; else hi = m; }
                    dist = hi;
                    return true;
                }
                if (!float.IsNaN(a) && float.IsNaN(prev) && a <= 0) { dist = s; return true; }   // entered from the side, below ground
                prev = a; prevS = s;
                if (s > 64 * step) step *= 1.0f + 0.002f;   // coarser far away
            }
            return false;
        }

        /// <summary>Where a ray aims the brush: before a stroke, the terrain it meets; during one, the horizontal plane through
        /// the stroke's start, so ground that rises under the ray doesn't pull the brush towards the viewer.</summary>
        public bool Aim(Ray ray, out Terrain terrain, out Vector3 point, float maxDistance = 4000f)
        {
            if (stroke == null || strokeTerrain == null) return Hit(ray, out terrain, out point, maxDistance);
            terrain = strokeTerrain; point = default;
            if (Math.Abs(ray.direction.y) < 1e-4f) return false;
            float d = (planeY - ray.origin.y) / ray.direction.y;
            if (d <= 0 || d > maxDistance) return false;
            point = ray.GetPoint(d);
            return true;
        }
        Terrain strokeTerrain;
        float planeY;

        /// <summary>Starts a stroke at a world point on a terrain.</summary>
        public void Begin(Terrain t, Vector3 worldPoint, float pressure = 1f)
        {
            End();
            active = edits.For(t.terrainData, t);
            if (active == null) return;
            var layers = active.Set.Layers;
            LayerIndex = Math.Clamp(LayerIndex, 0, layers.Count - 1);
            layer = layers[LayerIndex];
            var local = worldPoint - t.GetPosition();
            stroke = new TerrainStroke
            {
                Tool = Tool, Radius = Round(Radius), Strength = Round(Strength), Hardness = Round(Hardness),
                Target = Tool == TerrainTool.Flatten ? Round(active.HeightAt(local.x, local.z)) : 0,
                Color = Tool == TerrainTool.Paint ? Color : null, Paint = Tool == TerrainTool.Paint ? ColorName : null,
                Kind = Tool == TerrainTool.Scatter || Tool == TerrainTool.Erase ? Kind ?? "" : null,
                Density = Tool == TerrainTool.Scatter ? Density : 0,
                Step = Tool == TerrainTool.Terrace ? Round(TerraceStep) : Tool == TerrainTool.Roughen ? Round(RoughScale) : 0,
            };
            if (Tool == TerrainTool.Flatten && Plane(out float pa, out float pbx, out float pbz))
            {
                var o = t.GetPosition();
                stroke.Target = Round(pa + pbx * worldPoint.x + pbz * worldPoint.z - o.y);
                stroke.PlaneX = MathF.Round(pbx, 5); stroke.PlaneZ = MathF.Round(pbz, 5);
            }
            if (Tool == TerrainTool.Clone)
            {
                // the source keeps its offset from the stroke's start (a cloning brush, like an image editor's)
                var src = CloneSource ?? worldPoint + new Vector3(Radius * 2.5f, 0, 0);
                stroke.OffsetX = Round(src.x - worldPoint.x); stroke.OffsetZ = Round(src.z - worldPoint.z);
            }
            active.BeginStroke();
            strokeTerrain = t; planeY = worldPoint.y;
            lastLocal = local; carry = 0; idle = 0; grabFrom = local;
            AddDab(local, pressure);
        }

        /// <summary>Continues the stroke to a new point, laying dabs along the way; `dt` (seconds since the last call) lays
        /// more while the brush stays put (see <see cref="Rate"/>).</summary>
        public void Move(Terrain t, Vector3 worldPoint, float pressure = 1f, float dt = 0f)
        {
            if (stroke == null || t == null || t.terrainData != active.Data) return;
            var local = worldPoint - t.GetPosition();
            var a = new Vector2(lastLocal.x, lastLocal.z); var b = new Vector2(local.x, local.z);
            float len = Vector2.Distance(a, b), spacing = Math.Max(0.05f, stroke.Radius * Spacing);
            float s = spacing - carry;
            while (s <= len)
            {
                var p = Vector2.Lerp(a, b, s / Math.Max(1e-5f, len));
                AddDab(new Vector3(p.x, 0, p.y), pressure);
                s += spacing;
            }
            bool laid = s > spacing;
            carry = len - (s - spacing);
            lastLocal = local;
            if (laid) idle = 0;
            else if (Rate > 0 && dt > 0)
            {
                idle += dt;
                float interval = 1f / Rate;
                for (int n = 0; idle >= interval && n < 8; n++) { idle -= interval; AddDab(local, pressure); }
            }
        }

        public void End()
        {
            if (stroke == null) return;
            var patch = active.EndStroke();
            layer.Strokes.Add(stroke);
            edits.StrokeDone(active, layer, stroke, patch);
            stroke = null; layer = null; strokeTerrain = null;
        }

        Vector3 grabFrom;

        void AddDab(Vector3 local, float pressure)
        {
            var d = new TerrainDab { X = Round(local.x), Z = Round(local.z), P = MathF.Round(Math.Clamp(pressure, 0, 1), 3) };
            if (stroke.Tool == TerrainTool.Grab)
            {
                // a grab dab is a pull, from where the brush was to where it is; held still, nothing moves
                float dx = Round(local.x - grabFrom.x), dz = Round(local.z - grabFrom.z);
                if (dx == 0 && dz == 0 && stroke.Dabs.Count > 0) return;
                d = new TerrainDab { X = Round(grabFrom.x), Z = Round(grabFrom.z), P = d.P, DX = dx, DZ = dz };
                grabFrom = local;
            }
            stroke.Dabs.Add(d);
            if (layer.Visible) active.Dab(stroke, d, layer.Opacity);
        }

        static float Round(float v) => MathF.Round(v, 3);
    }
}
