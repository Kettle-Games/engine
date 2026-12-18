using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using Kettle;
using Kettle.Compat;
using Kettle.Compat.Editing;
using Kettle.Compat.Loading;
using UnityEngine;
using Kettle.World;

namespace Bards.Host
{
    /// <summary>
    /// docs/TerrainEditor.md T3, background regeneration: when the landform stage changes (a sculpt stroke in a landform
    /// layer, its undo, a landform layer shown or hidden…), Bards' own generator runs again on a worker thread with the
    /// landform strokes put into the ground right after its early shapes, so lakes, rivers and roads route and grade over
    /// the sculpted hills; then the maps Bards' Generate Open World bakes (ground colour, road mask, grass, mist, the
    /// players' map), the props, the river surfaces and the road network are rebuilt from the result, and the settled
    /// ground swaps in, finish-stage strokes, paint and scatter strokes on top.
    ///
    /// Bards is not changed: <c>WorldGenerator.Generate</c> is one call, so its stage sequence is mirrored here (the
    /// private stages through delegates). A fingerprint of Generate's IL is checked at start; if Bards changes it, a
    /// warning says the mirror may be out of date (and what to update).
    /// The editor-only half of Generate Open World (PNG files, asset import, scene objects) isn't needed: the live
    /// textures and components are updated in place.
    /// </summary>
    static class WorldRegen
    {
        // the private stages of WorldGenerator.Generate
        static Action<WorldResult, string, float, float, Action<string, float>> applyShapes;
        static Action<WorldResult> applyRoads, applyLandmarkGround, clampHeights, paint, cutCaves, scatter;
        static Func<AreaSpec, int, float, float, int, float[]> rasterFull;
        static bool ready;

        static TerrainSculptor pending;
        static float due;
        static Task<Result> running;
        static CancellationTokenSource cancel;
        static int runs;
        static bool waitForIt;

        // what the swap writes to, found once
        static Texture2D grassMap, mistMap;
        static GrassField grass;
        static WorldMap worldMap;
        static RoadNetwork roads;
        static ScatterField props;

        sealed class Result
        {
            public WorldResult R;
            public HashSet<TerrainStroke> Settled;
            public byte[] Colour, Mask, Grass, Mist, Map;
            public int ColourRes, MaskRes, GrassRes, MistRes, MapRes;
            public long GenerateMs, BakeMs;
            public TerrainSculptor Sculptor;
        }

        /// <summary>The plan to generate from, when the editor holds an edited one (T4); null = the plan file.</summary>
        public static Func<string> PlanText;
        /// <summary>The engine's own shapes and lines (T5), snapshotted on the main thread when a run starts: what they add to
        /// the laid-out plan (shapes, roads, rivers, landmarks), and what they do to the ground right after the early shapes.</summary>
        public static Func<(Action<WorldPlan, WorldOps> AfterLayout, Action<WorldResult> AfterEarlyShapes)> Features;
        /// <summary>Raised on the main thread with the new world, before its heights replace the terrain's and after.</summary>
        public static event Action<WorldResult, TerrainSculptor> BeforeSwap, AfterSwap;
        public static bool Ready => ready;
        public static bool Busy => running != null || pending != null;

        /// <summary>Regenerates soon (the plan changed). <paramref name="wait"/>: now, and block until it's in (scripts).</summary>
        public static void Request(bool wait = false)
        {
            if (!ready) return;
            var t = Terrain.activeTerrain;
            var s = t ? TerrainEdits.Instance?.For(t.terrainData, t) : null;
            if (s == null) { Log.Warn("world regen: no terrain"); return; }
            pending = s; cancel?.Cancel();
            due = wait ? 0 : Time.realtimeSinceStartup + 0.3f;
            if (wait) { waitForIt = true; Poll(); }
        }

        public static void Install(EngineOptions o)
        {
            try { Bind(); }
            catch (Exception e) { Log.Warn("world regen: Bards' generator stages not found, landform strokes stay on top of the baked world: " + e.Message); return; }
            ready = true;
            TerrainEdits.DefaultStage = "landform";
            TerrainEdits.LandformChanged += s => { pending = s; due = Time.realtimeSinceStartup + 0.6f; cancel?.Cancel(); };
            PlayerLoop.EarlyUpdate += Poll;
            var previous = EditScript.Extension;
            EditScript.Extension = (op, c) =>
            {
                if (op != "terrain-regen") return previous?.Invoke(op, c) ?? false;
                // { "do": "terrain-regen" }: regenerate now and wait for it (scripted checks)
                Request(wait: true);
                return true;
            };
        }

        static void Bind()
        {
            var g = typeof(WorldGenerator);
            const BindingFlags F = BindingFlags.NonPublic | BindingFlags.Static;
            T D<T>(string name) where T : Delegate => (T)(g.GetMethod(name, F) ?? throw new MissingMethodException("WorldGenerator." + name)).CreateDelegate(typeof(T));
            applyShapes = D<Action<WorldResult, string, float, float, Action<string, float>>>("ApplyShapes");
            applyRoads = D<Action<WorldResult>>("ApplyRoads");
            applyLandmarkGround = D<Action<WorldResult>>("ApplyLandmarkGround");
            clampHeights = D<Action<WorldResult>>("ClampHeights");
            paint = D<Action<WorldResult>>("Paint");
            cutCaves = D<Action<WorldResult>>("CutCaves");
            scatter = D<Action<WorldResult>>("Scatter");
            rasterFull = D<Func<AreaSpec, int, float, float, int, float[]>>("RasterFull");
            // the mirror below follows Generate as of this fingerprint; a different one means Bards changed the sequence
            var il = g.GetMethod("Generate", BindingFlags.Public | BindingFlags.Static).GetMethodBody().GetILAsByteArray();
            uint h = 2166136261; foreach (var b in il) h = (h ^ b) * 16777619;
            if (il.Length != KnownIlLength) Log.Warn($"world regen: WorldGenerator.Generate changed since the engine mirrored it (IL {il.Length} bytes, hash {h:x8}); check hosts/Bards/World/WorldRegen.cs Generate() against it");
        }
        const int KnownIlLength = 1272;   // Generate as mirrored below (hash 00f4bf20)

        // ------------------------------------------------------------------ the main thread: start, swap

        static void Poll()
        {
            if (running != null)
            {
                if (waitForIt && !running.IsCompleted) ((IAsyncResult)running).AsyncWaitHandle.WaitOne();   // (a cancelled run doesn't throw here)
                if (!running.IsCompleted) return;
                var t = running; running = null;
                if (t.IsCanceled || (t.IsFaulted && System.Linq.Enumerable.All(t.Exception.Flatten().InnerExceptions, e => e is OperationCanceledException))) { }
                else if (t.IsFaulted) Log.Exception(t.Exception.InnerException ?? t.Exception, "world regen");
                else Swap(t.Result);
                waitForIt = pending != null && waitForIt;
            }
            if (pending == null || Time.realtimeSinceStartup < due) return;
            Start(pending);
            pending = null;
            if (waitForIt) Poll();
        }

        static void Start(TerrainSculptor s)
        {
            string json = PlanText?.Invoke() ?? File.ReadAllText(PlanPath());

            // the landform strokes as they are now (strokes don't change once made; the lists do)
            var strokes = new List<(TerrainStroke, float)>();
            foreach (var l in s.Set.Layers)
                if (l.Stage == "landform" && l.Visible && l.Opacity > 0)
                    foreach (var st in l.Strokes) if (HeightRaster.Shapes(st.Tool)) strokes.Add((st, l.Opacity));
            FindTargets();
            var linked = s.LinkedMaps;
            var sizes = (colour: s.ColourMap ? s.ColourMap.width : 0, mask: linked.Count > 0 && linked[0] ? linked[0].width : 0);
            int grassRes = grassMap ? grassMap.width : 0, mistRes = mistMap ? mistMap.width : 0;
            int mapRes = worldMap && worldMap.Image ? worldMap.Image.width : 0;
            int res = s.Resolution;
            float spacing = s.SampleSpacing;
            var features = Features?.Invoke() ?? default;
            cancel = new CancellationTokenSource();
            var token = cancel.Token;
            int run = ++runs;
            Log.Info($"world regen #{run}: generating with {strokes.Count} landform stroke(s)…");
            running = Task.Run(() =>
            {
                var sw = Stopwatch.StartNew();
                var plan = WorldPlan.Parse(json);
                var r = Generate(plan, strokes, features.AfterLayout, features.AfterEarlyShapes, token);
                if (r.n != res) throw new InvalidOperationException($"the plan makes a {r.n}² world, the terrain is {res}²: not swapped");
                var result = new Result { R = r, Sculptor = s, Settled = new HashSet<TerrainStroke>(), GenerateMs = sw.ElapsedMilliseconds };
                foreach (var (st, _) in strokes) result.Settled.Add(st);
                sw.Restart();
                // the bakes Generate Open World writes to Generated/*.png, at the sizes the scene's textures have
                var jobs = new List<Action>();
                if (sizes.colour > 0) jobs.Add(() => { result.ColourRes = sizes.colour; result.Colour = WorldMapImage.BakeGround(r, sizes.colour); });
                if (sizes.mask > 0) jobs.Add(() => { result.MaskRes = sizes.mask; result.Mask = WorldRoadSurface.BakeMask(r, sizes.mask); });
                if (grassRes > 0) jobs.Add(() =>
                {
                    var table = WorldGrassTable.Current;
                    result.GrassRes = grassRes;
                    result.Grass = WorldGrass.Bake(r, grassRes, table.ForBake(), table.maxSlope, table.roadClearance, WorldGroundTable.Current.reclaim);
                });
                if (mistRes > 0) jobs.Add(() => { result.MistRes = mistRes; result.Mist = WorldMist.Bake(r, mistRes); });
                if (mapRes > 0) jobs.Add(() => { result.MapRes = mapRes; result.Map = WorldMapImage.RenderPlayerMap(r, mapRes); });
                Parallel.ForEach(jobs, j => { token.ThrowIfCancellationRequested(); j(); });
                result.BakeMs = sw.ElapsedMilliseconds;
                return result;
            }, token);
        }

        /// <summary>The plan file: the edit layer's copy when there is one, else Bards' own.</summary>
        public static string PlanPath()
        {
            var db = AssetLoader.Db;
            string planPath = Path.Combine(db.EditRoot ?? db.ProjectRoot, "Assets/World/Overworld.json");
            return File.Exists(planPath) ? planPath : Path.Combine(db.ProjectRoot, "Assets/World/Overworld.json");
        }

        static void FindTargets()
        {
            if (!grass) { grass = UnityEngine.Object.FindAnyObjectByType<GrassField>(); grassMap = grass ? Private<Texture2D>(grass, "map") : null; }
            if (!mistMap) { var fog = UnityEngine.Object.FindAnyObjectByType<GroundFog>(); mistMap = fog ? Private<Texture2D>(fog, "mistMap") : null; }
            if (!worldMap) worldMap = UnityEngine.Object.FindAnyObjectByType<WorldMap>();
            if (!roads) roads = UnityEngine.Object.FindAnyObjectByType<RoadNetwork>();
            if (!props)
                foreach (var f in UnityEngine.Object.FindObjectsByType<ScatterField>(FindObjectsSortMode.None))
                    if (f.name == "Props") { props = f; break; }
        }

        static T Private<T>(object o, string field) where T : class =>
            o.GetType().GetField(field, BindingFlags.Instance | BindingFlags.NonPublic | BindingFlags.Public)?.GetValue(o) as T;

        static void Swap(Result x)
        {
            var sw = Stopwatch.StartNew();
            var r = x.R;
            if (Environment.GetEnvironmentVariable("KETTLE_REGEN_DEBUG") == "1")
            {
                Compare("grass", grassMap, x.Grass, x.GrassRes); Compare("mist", mistMap, x.Mist, x.MistRes);
                Compare("map", worldMap ? worldMap.Image : null, x.Map, x.MapRes);
                Compare("ground", x.Sculptor.Data.terrainLayers[0].diffuseTexture as Texture2D, x.Colour, x.ColourRes);
                if (x.Map != null)
                {
                    var flipped = new byte[x.Map.Length]; int stride = x.MapRes * 3;
                    for (int row = 0; row < x.MapRes; row++) Buffer.BlockCopy(x.Map, row * stride, flipped, (x.MapRes - 1 - row) * stride, stride);
                    File.WriteAllBytes("logs/regen-map.png", WorldMapImage.EncodePng(flipped, x.MapRes, x.MapRes));
                    Log.Info("regen debug: wrote logs/regen-map.png");
                }
            }
            Upload(grassMap, x.Grass, x.GrassRes);
            if (grass && x.Grass != null) grass.Rebuild();
            Upload(mistMap, x.Mist, x.MistRes);
            if (worldMap && x.Map != null) Upload(worldMap.Image, x.Map, x.MapRes);
            bool scattered = RebuildProps(r);
            RebuildRivers(r);
            if (roads)
            {
                var list = new List<RoadNetwork.Road>();
                foreach (var road in r.ops.roads)
                {
                    if (road.points == null || road.points.Length < 2) continue;
                    var pts = new Vector2[road.points.Length];
                    for (int i = 0; i < pts.Length; i++) pts[i] = new Vector2(road.points[i][0], road.points[i][1]);
                    list.Add(new RoadNetwork.Road { name = road.name, width = road.width, points = pts });
                }
                roads.Setup(list);
            }
            // how far the regenerated ground is from what was there (with no strokes: from Bards' own bake)
            float maxDiff = 0; int moved = 0; var old = x.Sculptor.BaseHeights;
            for (int i = 0; i < old.Length; i++) { float d = Math.Abs(old[i] - r.heights[i]); if (d > maxDiff) maxDiff = d; if (d > 0.05f) moved++; }
            Log.Info($"world regen #{runs}: {moved} of {old.Length} samples moved more than 5 cm (largest {maxDiff:0.###} m)");
            if (moved > 0 && Environment.GetEnvironmentVariable("KETTLE_REGEN_DEBUG") == "1")
            {
                // where: moved samples in 100 m cells
                var cells = new SortedDictionary<(int, int), (int n, float max)>();
                for (int i = 0; i < old.Length; i++)
                {
                    float d = Math.Abs(old[i] - r.heights[i]);
                    if (d <= 0.05f) continue;
                    var key = ((int)MathF.Floor(r.X(i % r.n) / 100), (int)MathF.Floor(r.Z(i / r.n) / 100));
                    cells.TryGetValue(key, out var c); cells[key] = (c.n + 1, Math.Max(c.max, d));
                }
                foreach (var kv in cells) Log.Info($"regen debug: cell x {kv.Key.Item1 * 100}..{kv.Key.Item1 * 100 + 100}, z {kv.Key.Item2 * 100}..{kv.Key.Item2 * 100 + 100}: {kv.Value.n} samples, up to {kv.Value.max:0.###} m");
            }
            try { BeforeSwap?.Invoke(r, x.Sculptor); } catch (Exception e) { Log.Exception(e, "world regen: before swap"); }
            x.Sculptor.SwapBase(r.heights, x.Settled, ToPixels(x.Colour, x.ColourRes), new[] { ToPixels(x.Mask, x.MaskRes) }, scattered);
            try { AfterSwap?.Invoke(r, x.Sculptor); } catch (Exception e) { Log.Exception(e, "world regen: after swap"); }
            foreach (var w in r.warnings) Log.Info("world regen: Bards says: " + w);
            Log.Info($"world regen #{runs}: settled ({x.Settled.Count} landform stroke(s); generate {x.GenerateMs} ms, bake {x.BakeMs} ms, swap {sw.ElapsedMilliseconds} ms; " +
                     $"{r.scatter.Count} props, {r.ops.roads.Count} roads, {r.ops.rivers.Count} rivers), heights {x.Sculptor.Checksum():x16}");
        }

        static void Compare(string what, Texture2D t, byte[] rgb, int res)
        {
            if (!t || rgb == null || t.Pixels32 == null) { Log.Info($"regen debug {what}: n/a"); return; }
            var px = t.Pixels32; double a = 0, b = 0; int n = 0;
            for (int y = 0; y < res; y += 7) for (int xx = 0; xx < res; xx += 7)
            {
                var c = px[y * res + xx]; int i = (y * res + xx) * 3, f = ((res - 1 - y) * res + xx) * 3;
                a += Math.Abs(c.r - rgb[i]) + Math.Abs(c.g - rgb[i + 1]) + Math.Abs(c.b - rgb[i + 2]);
                b += Math.Abs(c.r - rgb[f]) + Math.Abs(c.g - rgb[f + 1]) + Math.Abs(c.b - rgb[f + 2]);
                n++;
            }
            Log.Info($"regen debug {what} ({t.width}x{t.height} {t.format}): mean diff straight {a / n / 3:0.0}, flipped {b / n / 3:0.0}");
        }

        static Color32[] ToPixels(byte[] rgb, int res)
        {
            if (rgb == null) return null;
            var px = new Color32[res * res];
            for (int i = 0; i < px.Length; i++) px[i] = new Color32(rgb[i * 3], rgb[i * 3 + 1], rgb[i * 3 + 2], 255);
            return px;
        }

        static void Upload(Texture2D tex, byte[] rgb, int res)
        {
            if (!tex || rgb == null || tex.width != res || tex.height != res) return;
            tex.SetPixels32(ToPixels(rgb, res));
            tex.Apply(tex.mipmapCount > 1);
        }

        /// <summary>The "Props" ScatterField from the new scatter list (Generate Open World's BuildScatter, for the kinds the
        /// field already has: a kind the old world didn't have is skipped with a note — building its mesh is editor code).</summary>
        static bool RebuildProps(WorldResult r)
        {
            if (!props) return false;
            var index = new Dictionary<string, int>();
            for (int k = 0; k < props.kinds.Count; k++) if (props.kinds[k] != null && props.kinds[k].name != null) index[props.kinds[k].name] = k;
            var missing = new HashSet<string>();
            var list = props.instances;
            list.Clear();
            var table = WorldPropsTable.Current;
            foreach (var s in r.scatter)
            {
                string kind = s.kind == "tree" ? "oak" : s.kind;
                if (!index.TryGetValue(kind, out int k)) { missing.Add(kind); continue; }
                var entry = table.For(kind);
                var rng = new System.Random(s.seed);
                float tilt = entry.tilt;
                var rotation = Quaternion.Euler((float)(rng.NextDouble() - 0.5) * tilt, s.yaw, (float)(rng.NextDouble() - 0.5) * tilt);
                if (entry.follow > 0f) rotation = Quaternion.FromToRotation(Vector3.up, Vector3.Lerp(Vector3.up, GroundNormal(r, s.x, s.z), entry.follow)) * rotation;
                list.Add(new ScatterField.Instance { kind = k, position = new Vector3(s.x, s.y - entry.sink * s.scale, s.z), rotation = rotation, scale = s.scale });
            }
            props.Rebuild();
            if (missing.Count > 0) Log.Info("world regen: prop kinds new to this world, not placed: " + string.Join(", ", missing));
            return true;
        }

        static Vector3 GroundNormal(WorldResult r, float x, float z)
        {
            const float d = 1.5f;
            float dx = (r.HeightAt(x + d, z) - r.HeightAt(x - d, z)) / (2f * d);
            float dz = (r.HeightAt(x, z + d) - r.HeightAt(x, z - d)) / (2f * d);
            return new Vector3(-dx, 1f, -dz).normalized;
        }

        /// <summary>Each river's surface ribbon again (Generate Open World's BuildRivers), on the river object of that name.</summary>
        static void RebuildRivers(WorldResult r)
        {
            var bodies = UnityEngine.Object.FindObjectsByType<WaterBody>(FindObjectsSortMode.None);
            foreach (var river in r.ops.rivers)
            {
                WaterBody body = null;
                foreach (var b in bodies) if (b && b.kind == "river" && b.name == river.name) { body = b; break; }
                var mf = body ? body.GetComponent<MeshFilter>() : null;
                int count = river.points.Count;
                if (mf == null || count < 2) continue;
                var vertices = new Vector3[count * 2];
                var flows = new Vector2[count * 2];
                var triangles = new int[(count - 1) * 6];
                for (int k = 0; k < count; k++)
                {
                    float[] p = river.points[k], a = river.points[Math.Max(0, k - 1)], b = river.points[Math.Min(count - 1, k + 1)];
                    var along = new Vector2(b[0] - a[0], b[1] - a[1]).normalized;
                    var side = new Vector2(along.y, -along.x) * (river.width[k] * 0.5f + 1.5f);
                    float y = river.surface[k] + 0.03f;
                    vertices[k * 2] = new Vector3(p[0] - side.x, y, p[1] - side.y);
                    vertices[k * 2 + 1] = new Vector3(p[0] + side.x, y, p[1] + side.y);
                    flows[k * 2] = flows[k * 2 + 1] = along;
                    if (k == count - 1) continue;
                    int t = k * 6, v = k * 2;
                    triangles[t] = v; triangles[t + 1] = v + 2; triangles[t + 2] = v + 1;
                    triangles[t + 3] = v + 1; triangles[t + 4] = v + 2; triangles[t + 5] = v + 3;
                }
                var mesh = new Mesh { name = river.name };
                if (vertices.Length > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
                mesh.vertices = vertices; mesh.uv2 = flows; mesh.triangles = triangles;
                mesh.RecalculateNormals(); mesh.RecalculateBounds();
                var normals = mesh.normals;
                if (normals.Length > 0 && normals[0].y < 0f)
                {
                    for (int t = 0; t < triangles.Length; t += 3) (triangles[t + 1], triangles[t + 2]) = (triangles[t + 2], triangles[t + 1]);
                    mesh.triangles = triangles; mesh.RecalculateNormals();
                }
                mf.sharedMesh = mesh;
                body.riverPoints = new Vector3[count]; body.riverWidths = new float[count];
                for (int k = 0; k < count; k++) { body.riverPoints[k] = new Vector3(river.points[k][0], river.surface[k], river.points[k][1]); body.riverWidths[k] = river.width[k]; }
            }
        }

        // ------------------------------------------------------------------ the worker: Bards' generator, landform inserted

        /// <summary>WorldGenerator.Generate, stage for stage, with the landform strokes added after the early shapes.</summary>
        static WorldResult Generate(WorldPlan plan, List<(TerrainStroke Stroke, float Opacity)> landform,
            Action<WorldPlan, WorldOps> afterLayout, Action<WorldResult> afterEarlyShapes, CancellationToken token)
        {
            Action<string, float> progress = (s, f) => token.ThrowIfCancellationRequested();
            var ops = new WorldOps();
            var r = new WorldResult { plan = plan, ops = ops, n = Math.Max(33, plan.resolution), size = plan.size, half = plan.size * 0.5f };
            r.step = r.size / (r.n - 1);
            r.heights = new float[r.n * r.n];
            r.roadEdge = new float[r.n * r.n];
            r.roadId = new int[r.n * r.n];
            for (int k = 0; k < r.roadEdge.Length; k++) { r.roadEdge[k] = float.PositiveInfinity; r.roadId[k] = -1; }

            WorldCompiler.Layout(plan, ops, r.warnings);
            afterLayout?.Invoke(plan, ops);
            var baseNoise = new WorldNoise(plan.seed);
            var roll = new NoiseSpec { amplitude = plan.field.roll, scale = plan.field.rollScale, octaves = 4 };
            Parallel.For(0, r.n, i =>
            {
                float z = r.Z(i);
                for (int j = 0; j < r.n; j++) r.heights[i * r.n + j] = plan.field.height + baseNoise.Fbm(roll, r.X(j), z);
            });

            applyShapes(r, "early", 0.05f, 0.37f, progress);
            afterEarlyShapes?.Invoke(r);
            // ---- the landform stage (the engine's): sculpted ground before water and roads
            if (landform.Count > 0)
            {
                var raster = new HeightRaster();
                foreach (var (st, opacity) in landform)
                    for (int d = 0; d < st.Dabs.Count; d++) raster.Apply(r.heights, r.n, r.step, r.step, st, st.Dabs[d], opacity, out _);
            }
            progress("Lakes and ponds", 0.37f);
            WorldWater.CarveBasins(r);
            progress("Rivers", 0.38f);
            WorldWater.Trace(r);
            progress("Routing roads", 0.42f);
            WorldRoadRouter.Route(r, plan.roads);
            progress("Grading roads", 0.47f);
            applyRoads(r);
            applyShapes(r, "late", 0.5f, 0.54f, progress);
            WorldWater.CarveRivers(r);
            foreach (var place in ops.place) place(r);
            applyLandmarkGround(r);
            clampHeights(r);
            WorldBridges.Profile(r);
            WorldWater.Shores(r);
            WorldRoadSurface.Classify(r);
            progress("Areas", 0.6f);
            r.alphaN = Math.Max(16, plan.paintResolution);
            r.layerCount = Math.Max(1, ops.layers.Count);
            float alphaStep = r.size / (r.alphaN - 1);
            foreach (var area in ops.areas) r.areaMasks.Add(rasterFull(area, r.alphaN, alphaStep, r.half, plan.seed));
            progress("Paint", 0.7f);
            paint(r);
            cutCaves(r);
            progress("Scatter", 0.9f);
            scatter(r);
            return r;
        }
    }
}
