using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.Json;
using ImGuiNET;
using Kettle;
using Kettle.Compat;
using Kettle.Compat.Editing;
using Kettle.Compat.Loading;
using Kettle.Editor;
using UnityEngine;
using NV2 = System.Numerics.Vector2;
using NV4 = System.Numerics.Vector4;

namespace Bards.Host
{
    /// <summary>
    /// docs/TerrainEditor.md T5, stamps and lines: landforms dropped as stamps (mountain, ridge, mesa, crater, knoll,
    /// ravine, gorge) and lines drawn over the ground (road, trail, river, ridge line, cliff, wall), each one editable
    /// afterwards (drag its handles, change its knobs, delete it). They are kept in the edit layer
    /// (Assets/World/Overworld.features.json) and put into Bards' own generator when the world regenerates: stamps and
    /// ridge lines as its shapes (rasterised by its own code, noise and all), roads and trails as road requests (routed
    /// and graded by its router, with its cut-and-fill rules), rivers as river requests through the drawn points (traced
    /// and carved by its water code), walls as its ruined-wall landmarks along the line. Cliffs are the engine's own: a
    /// step along the line (Bards' path shapes are symmetric).
    /// </summary>
    static partial class PlanEditor
    {
        const string FeaturesAsset = "Assets/World/Overworld.features.json";

        sealed class Feature
        {
            public string Id { get; set; }
            public string Kind { get; set; }
            public List<float[]> Points { get; set; } = new List<float[]>();
            public Dictionary<string, float> Knobs { get; set; } = new Dictionary<string, float>();
            public float K(string key) => Knobs.TryGetValue(key, out var v) ? v : Defaults(Kind).TryGetValue(key, out var d) ? d : 0f;
        }

        sealed class FeatureFile
        {
            public int Version { get; set; } = 1;
            public List<Feature> Features { get; set; } = new List<Feature>();
        }

        static readonly string[] StampKinds = { "mountain", "ridge", "mesa", "crater", "knoll", "ravine", "gorge" };
        static readonly string[] LineKinds = { "road", "trail", "river", "ridgeLine", "cliff", "wall", "zone" };
        static readonly string[] LineLabels = { "Road", "Trail", "River", "Ridge line", "Cliff", "Wall", "Music zone" };
        /// <summary>Structures from Bards' LandmarkBuilder, dropped at a point (the palette, desktop and VR).</summary>
        static readonly string[] StructureKinds = { "tower", "hut", "ruin", "ruinHouse", "ruinTower", "arch", "stoneCircle", "rubble", "sign" };
        static readonly string[] StructureLabels = { "Tower", "Hut", "Ruin", "Ruined house", "Ruined tower", "Arch", "Stone circle", "Rubble", "Sign" };
        static bool IsStamp(string kind) => Array.IndexOf(StampKinds, kind) >= 0;
        static bool IsStructure(string kind) => Array.IndexOf(StructureKinds, kind) >= 0;
        static bool IsPoint(string kind) => IsStamp(kind) || IsStructure(kind);
        static readonly string[] Keys = { "C", "C#", "D", "D#", "E", "F", "F#", "G", "G#", "A", "A#", "B" };
        static readonly string[] Modes = { "major", "minor", "dorian", "phrygian", "lydian", "mixolydian", "locrian", "harmonicMinor", "pentatonic", "minorPentatonic" };

        /// <summary>Each kind's knobs and their starting values (metres unless said).</summary>
        static Dictionary<string, float> Defaults(string kind) => kind switch
        {
            "mountain" => new() { ["radius"] = 220, ["height"] = 160, ["roughness"] = 30 },
            "ridge" => new() { ["length"] = 260, ["width"] = 24, ["height"] = 45, ["falloff"] = 60, ["yaw"] = 0 },
            "mesa" => new() { ["radius"] = 55, ["height"] = 32, ["edge"] = 8, ["terrace"] = 7 },
            "crater" => new() { ["radius"] = 60, ["depth"] = 14, ["rim"] = 9 },
            "knoll" => new() { ["radius"] = 40, ["height"] = 9 },
            "ravine" => new() { ["length"] = 180, ["width"] = 6, ["depth"] = 10, ["yaw"] = 0 },
            "gorge" => new() { ["length"] = 300, ["width"] = 30, ["depth"] = 32, ["yaw"] = 0 },
            "road" => new() { ["width"] = 6, ["maxGrade"] = 0.14f },
            "trail" => new() { ["width"] = 2.5f, ["maxGrade"] = 0.3f },
            "river" => new() { ["width0"] = 3, ["width1"] = 6 },
            "ridgeLine" => new() { ["width"] = 16, ["height"] = 22, ["falloff"] = 40 },
            "cliff" => new() { ["height"] = 12, ["edge"] = 3, ["reach"] = 60, ["fade"] = 40 },
            "wall" => new() { ["damage"] = 0.3f, ["arches"] = 0 },
            // music zones: an ellipse fitted to the loop drawn; key and mode -1 = the zone it lies in (0..11 = C..B,
            // modes in MusicTheory's order), priority above the plan's regions
            "zone" => new() { ["priority"] = 30, ["key"] = -1, ["mode"] = -1 },
            "tower" => new() { ["yaw"] = 0, ["pad"] = 6 },
            "hut" => new() { ["yaw"] = 0, ["pad"] = 7 },
            "ruin" => new() { ["yaw"] = 0, ["pad"] = 8 },
            "ruinHouse" => new() { ["yaw"] = 0, ["pad"] = 8 },
            "ruinTower" => new() { ["yaw"] = 0, ["pad"] = 6 },
            "arch" => new() { ["yaw"] = 0, ["pad"] = 4 },
            "stoneCircle" => new() { ["yaw"] = 0, ["pad"] = 10 },
            "rubble" => new() { ["yaw"] = 0, ["pad"] = 0 },
            "sign" => new() { ["yaw"] = 0, ["pad"] = 0 },
            _ => new(),
        };

        static FeatureFile features = new FeatureFile();
        static bool featuresDirty, featuresLoaded;
        static Feature selectedFeature;
        static int stampChoice, lineChoice, structureChoice;
        static bool? openShapes;
        static string drawing;                    // the kind of line being drawn (clicks add points)
        static readonly List<float[]> drawPoints = new List<float[]>();
        static Feature dragFeature; static int dragPoint = -1; static string dragFeatureFrom;
        static readonly JsonSerializerOptions FeatureJson = new JsonSerializerOptions { WriteIndented = true, PropertyNamingPolicy = JsonNamingPolicy.CamelCase };

        static void InstallFeatures()
        {
            WorldRegen.Features = FeatureJobs;
            // lines traced in VR become features like drawn ones
            Kettle.Compat.VrTools.LineKinds = LineKinds; Kettle.Compat.VrTools.LineLabels = LineLabels;
            Kettle.Compat.VrTools.LineTraced = (kind, pts) =>
            {
                LoadFeatures();
                var list = new List<float[]>();
                foreach (var p in pts) list.Add(P(MathF.Round(p.x, 1), MathF.Round(p.z, 1)));
                var f = AddFeature(kind, list);
                Log.Info($"world features: traced {f.Id} in VR ({list.Count} points)");
            };
            // the VR palette: structures and stamps dropped where the ray lands, facing away from the viewer
            var placeKinds = new List<string>(StructureKinds); placeKinds.AddRange(StampKinds);
            var placeLabels = new List<string>(StructureLabels); foreach (var k in StampKinds) placeLabels.Add(char.ToUpperInvariant(k[0]) + k.Substring(1));
            Kettle.Compat.VrTools.PlaceKinds = placeKinds.ToArray(); Kettle.Compat.VrTools.PlaceLabels = placeLabels.ToArray();
            Kettle.Compat.VrTools.Placed = (kind, at, yaw) =>
            {
                LoadFeatures();
                // its front towards the viewer (the ray's heading turned round)
                var knobs = Defaults(kind).ContainsKey("yaw") ? new Dictionary<string, float> { ["yaw"] = MathF.Round(((yaw + 180f) % 360f + 360f) % 360f) } : null;
                var f = AddFeature(kind, new List<float[]> { P(MathF.Round(at.x, 1), MathF.Round(at.z, 1)) }, knobs);
                Log.Info($"world features: placed {f.Id} in VR");
            };
            WorldRegen.AfterSwap += BuildWalls;
            EditCommands.Savers.Add(new FeatureSaver());
            PlayerLoop.EarlyUpdate += FeatureStartup;
        }

        static void FeatureStartup()
        {
            if (!Terrain.activeTerrain || TerrainEdits.Instance == null) return;
            PlayerLoop.EarlyUpdate -= FeatureStartup;
            LoadFeatures();
            if (features.Features.Count > 0) { Log.Info($"world features: {features.Features.Count} shape(s) and line(s) in the edit layer, regenerating"); WorldRegen.Request(); }
        }

        static void LoadFeatures()
        {
            if (featuresLoaded) return;
            featuresLoaded = true;
            var db = AssetLoader.Db;
            if (db?.EditRoot == null) return;
            string path = Path.Combine(db.EditRoot, FeaturesAsset);
            if (!File.Exists(path)) return;
            try { features = JsonSerializer.Deserialize<FeatureFile>(File.ReadAllText(path), FeatureJson) ?? new FeatureFile(); }
            catch (Exception e) { Log.Exception(e, "world features " + path); features = new FeatureFile(); }
        }

        sealed class FeatureSaver : EditCommands.ISaver
        {
            public bool Dirty => featuresDirty;
            public string Save()
            {
                var db = AssetLoader.Db;
                if (db?.EditRoot == null) { Log.Warn("world features: no edit layer (--edits none), not saved"); return null; }
                string path = Path.Combine(db.EditRoot, FeaturesAsset);
                Directory.CreateDirectory(Path.GetDirectoryName(path));
                File.WriteAllText(path, JsonSerializer.Serialize(features, FeatureJson) + "\n");
                featuresDirty = false;
                Log.Info($"world features: saved {path}");
                return path;
            }
        }

        /// <summary>Changes the features as one undo step and regenerates.</summary>
        static void ChangeFeatures(string label, Action change)
        {
            string before = JsonSerializer.Serialize(features, FeatureJson);
            string selId = selectedFeature?.Id;
            change();
            string after = JsonSerializer.Serialize(features, FeatureJson);
            if (after == before) return;
            featuresDirty = true;
            WorldRegen.Request();
            void Set(string json) { features = JsonSerializer.Deserialize<FeatureFile>(json, FeatureJson); selectedFeature = features.Features.Find(f => f.Id == selId); featuresDirty = true; WorldRegen.Request(); }
            EditCommands.Push("shapes: " + label, () => Set(before), () => Set(after));
        }

        static string NewId(string kind)
        {
            for (int k = 1; ; k++) { string id = kind + " " + k; if (!features.Features.Exists(f => f.Id == id)) return id; }
        }

        static Feature AddFeature(string kind, List<float[]> points, Dictionary<string, float> knobs = null)
        {
            var f = new Feature { Id = NewId(kind), Kind = kind, Points = points };
            foreach (var kv in Defaults(kind)) f.Knobs[kv.Key] = kv.Value;
            if (knobs != null) foreach (var kv in knobs) f.Knobs[kv.Key] = kv.Value;
            ChangeFeatures("add " + f.Id, () => features.Features.Add(f));
            selectedFeature = f; selected = null;
            return f;
        }

        // ------------------------------------------------------------------ into Bards' generator

        /// <summary>A snapshot of the features for a run (the worker must not see later edits).</summary>
        static (Action<WorldPlan, WorldOps>, Action<WorldResult>) FeatureJobs()
        {
            LoadFeatures();
            if (features.Features.Count == 0) return default;
            var list = JsonSerializer.Deserialize<FeatureFile>(JsonSerializer.Serialize(features, FeatureJson), FeatureJson).Features;
            return ((plan, ops) => AfterLayout(list, plan, ops), r => AfterEarly(list, r));
        }

        static float[] P(float x, float z) => new[] { x, z };
        static float[] Along(float[] c, float yaw, float d) => P(c[0] + Mathf.Sin(yaw * Mathf.Deg2Rad) * d, c[1] + Mathf.Cos(yaw * Mathf.Deg2Rad) * d);

        static void AfterLayout(List<Feature> list, WorldPlan plan, WorldOps ops)
        {
            foreach (var f in list)
            {
                if (f.Points.Count == 0) continue;
                string name = "Kettle " + f.Id;
                var c = f.Points[0];
                switch (f.Kind)
                {
                    case "mountain":
                    {
                        float R = Math.Max(20, f.K("radius"));
                        ops.shapes.Add(new ShapeSpec
                        {
                            name = name, at = c, radius = R * 0.08f, falloff = R, profile = "peak", op = "add", height = f.K("height"), edgeNoise = R * 0.08f,
                            noise = new NoiseSpec { amplitude = f.K("roughness"), scale = Math.Max(40f, 140f * R / 520f), octaves = 5, ridged = true },
                        });
                        break;
                    }
                    case "ridge":
                    {
                        float yaw = f.K("yaw"), half = f.K("length") * 0.5f;
                        ops.shapes.Add(new ShapeSpec
                        {
                            name = name, geometry = "path", points = new[] { Along(c, yaw, -half), Along(c, yaw, half) }, width = f.K("width"), falloff = f.K("falloff"),
                            profile = "smooth", op = "add", height = f.K("height"), edgeNoise = 6f, edgeNoiseScale = 60f,
                            noise = new NoiseSpec { amplitude = f.K("height") * 0.15f, scale = 60f, octaves = 4, ridged = true },
                        });
                        break;
                    }
                    case "mesa":
                    {
                        float edge = Math.Max(1f, f.K("edge"));
                        ops.shapes.Add(new ShapeSpec
                        {
                            name = name, at = c, radius = f.K("radius"), falloff = edge, op = "add", height = f.K("height"), edgeNoise = edge * 0.6f, edgeNoiseScale = 14f,
                            terraceStep = f.K("terrace"), terraceSharpness = 0.7f,
                        });
                        break;
                    }
                    case "crater":
                    {
                        float r = f.K("radius");
                        ops.shapes.Add(new ShapeSpec { name = name + " Rim", geometry = "ring", at = c, radius = r, width = r * 0.3f, falloff = r * 0.35f, op = "add", height = f.K("rim"), edgeNoise = r * 0.08f });
                        ops.shapes.Add(new ShapeSpec { name = name, at = c, radius = r * 0.55f, falloff = r * 0.4f, op = "add", height = -f.K("depth"), edgeNoise = r * 0.06f });
                        break;
                    }
                    case "knoll":
                    {
                        float r = f.K("radius");
                        ops.shapes.Add(new ShapeSpec { name = name, at = c, radius = r * 0.35f, falloff = r, op = "add", height = f.K("height"), edgeNoise = r * 0.15f });
                        break;
                    }
                    case "ravine":
                    case "gorge":
                    {
                        float yaw = f.K("yaw"), half = f.K("length") * 0.5f, w = f.K("width");
                        bool gorge = f.Kind == "gorge";
                        ops.shapes.Add(new ShapeSpec
                        {
                            name = name, geometry = "path", points = new[] { Along(c, yaw, -half), Along(c, yaw, half) }, width = w, falloff = gorge ? 26f : w * 1.2f,
                            op = "add", height = -f.K("depth"), edgeNoise = gorge ? 5f : 3f, edgeNoiseScale = gorge ? 50f : 40f,
                            terraceStep = gorge ? 9f : 0f, terraceSharpness = 0.75f,
                        });
                        break;
                    }
                    case "ridgeLine":
                        if (f.Points.Count < 2) break;
                        ops.shapes.Add(new ShapeSpec
                        {
                            name = name, geometry = "path", points = f.Points.ToArray(), width = f.K("width"), falloff = f.K("falloff"), profile = "smooth", op = "add",
                            height = f.K("height"), edgeNoise = 5f, edgeNoiseScale = 50f, noise = new NoiseSpec { amplitude = f.K("height") * 0.12f, scale = 50f, octaves = 3, ridged = true },
                        });
                        break;
                    case "road":
                    case "trail":
                        for (int k = 0; k + 1 < f.Points.Count; k++)
                            ops.roadRequests.Add(new RoadRequest { name = f.Points.Count > 2 ? $"{name} {k + 1}" : name, from = f.Points[k], to = f.Points[k + 1], width = f.K("width"), maxGrade = f.K("maxGrade"), fromPlace = f.Id, toPlace = f.Id });
                        break;
                    case "river":
                    {
                        // Bards' rivers run from one water to a lower one (or, as a stream, downhill from a water):
                        // the drawn line starts at the water nearest its first point and passes through its points; it
                        // ends in the water nearest its last point when that is lower and near (else it runs on downhill).
                        if (f.Points.Count < 2 || ops.waterNodes.Count == 0) break;
                        var pts = new List<float[]>(f.Points);
                        var a = NearestWater(ops, pts[0], null, out _);
                        var b = NearestWater(ops, pts[^1], a, out float db);
                        if (b != null && db < 150f && b.level > a.level)
                        {   // drawn uphill: Bards' water runs the other way
                            var t = a; a = b; b = t; pts.Reverse();
                        }
                        bool into = b != null && db < 150f && b.level < a.level;
                        var rq = new RiverRequest { name = name, from = a.name, to = into ? b.name : null, width0 = f.K("width0"), width1 = f.K("width1") };
                        foreach (var p in pts) rq.via.Add(p);
                        ops.riverRequests.Add(rq);
                        Log.Info($"world features: {name} runs from {a.name} ({a.level:0.0} m) {(into ? "into " + b.name + $" ({b.level:0.0} m)" : "downhill")} through {pts.Count} point(s)");
                        break;
                    }
                    case "tower": case "hut": case "ruin": case "ruinHouse": case "ruinTower": case "arch": case "stoneCircle": case "rubble": case "sign":
                    {
                        var spec = new LandmarkSpec { type = f.Kind, name = name, at = c, yaw = f.K("yaw"), pad = f.K("pad") };
                        ops.landmarks.Add(spec);
                        break;
                    }
                    case "wall":
                    {
                        int piece = 0;
                        for (int k = 0; k + 1 < f.Points.Count; k++)
                        {
                            var a = f.Points[k]; var b = f.Points[k + 1];
                            float dx = b[0] - a[0], dz = b[1] - a[1], len = Mathf.Sqrt(dx * dx + dz * dz);
                            if (len < 1f) continue;
                            int n = Math.Max(1, Mathf.CeilToInt(len / 14f));
                            float yaw = Mathf.Atan2(dx, dz) * Mathf.Rad2Deg + 90f;   // a ruined wall runs along its local x
                            for (int i = 0; i < n; i++)
                            {
                                float t = (i + 0.5f) / n;
                                var spec = new LandmarkSpec { type = "ruinWall", name = $"{name} {++piece}", at = P(a[0] + dx * t, a[1] + dz * t), yaw = yaw, pad = 0f };
                                spec.Set("length", len / n + 0.6f).Set("arches", (int)f.K("arches")).Set("damage", f.K("damage"));
                                ops.landmarks.Add(spec);
                            }
                        }
                        break;
                    }
                }
            }
        }

        static WaterNode NearestWater(WorldOps ops, float[] p, WaterNode not, out float distance)
        {
            WaterNode best = null; float bd = float.MaxValue;
            foreach (var w in ops.waterNodes)
            {
                if (w == not || string.IsNullOrEmpty(w.name)) continue;
                // to its edge (a swamp or a lake is wide)
                float d = Math.Max(0f, Mathf.Sqrt((w.x - p[0]) * (w.x - p[0]) + (w.z - p[1]) * (w.z - p[1])) - Math.Max(w.rx, w.rz));
                if (d < bd) { bd = d; best = w; }
            }
            distance = bd;
            return best;
        }

        /// <summary>Cliffs: the ground on the line's right (as drawn) raised by `height`, the step `edge` m wide, reaching
        /// `reach` m out and fading over `fade` m past that and past the line's ends.</summary>
        static void AfterEarly(List<Feature> list, WorldResult r)
        {
            foreach (var f in list)
            {
                if (f.Kind != "cliff" || f.Points.Count < 2) continue;
                float h = f.K("height"), edge = Math.Max(0.5f, f.K("edge")), reach = f.K("reach"), fade = Math.Max(1f, f.K("fade"));
                float minX = float.MaxValue, minZ = float.MaxValue, maxX = float.MinValue, maxZ = float.MinValue;
                foreach (var p in f.Points) { minX = Math.Min(minX, p[0]); maxX = Math.Max(maxX, p[0]); minZ = Math.Min(minZ, p[1]); maxZ = Math.Max(maxZ, p[1]); }
                float pad = reach + fade + edge;
                int j0 = Math.Max(0, (int)((minX - pad + r.half) / r.step)), j1 = Math.Min(r.n - 1, (int)((maxX + pad + r.half) / r.step) + 1);
                int i0 = Math.Max(0, (int)((minZ - pad + r.half) / r.step)), i1 = Math.Min(r.n - 1, (int)((maxZ + pad + r.half) / r.step) + 1);
                var pts = f.Points;
                System.Threading.Tasks.Parallel.For(i0, i1 + 1, i =>
                {
                    float z = r.Z(i);
                    for (int j = j0; j <= j1; j++)
                    {
                        float x = r.X(j);
                        // nearest point on the polyline: distance, which side, and how far past an end
                        float best = float.MaxValue, side = 0, past = 0;
                        for (int k = 0; k + 1 < pts.Count; k++)
                        {
                            float ax = pts[k][0], az = pts[k][1], bx = pts[k + 1][0], bz = pts[k + 1][1];
                            float dx = bx - ax, dz = bz - az, len2 = dx * dx + dz * dz;
                            if (len2 < 1e-6f) continue;
                            float t = ((x - ax) * dx + (z - az) * dz) / len2;
                            float tc = Math.Clamp(t, 0f, 1f);
                            float px = ax + dx * tc, pz = az + dz * tc;
                            float d = (x - px) * (x - px) + (z - pz) * (z - pz);
                            if (d >= best) continue;
                            best = d;
                            float len = Mathf.Sqrt(len2);
                            side = ((x - ax) * dz - (z - az) * dx) / len;   // + on the right of the direction drawn
                            past = (k == 0 && t < 0 ? -t : k + 2 == pts.Count && t > 1 ? t - 1 : 0) * len;
                        }
                        if (best == float.MaxValue) continue;
                        float step = Mathf.SmoothStep(0f, 1f, Mathf.InverseLerp(-edge * 0.5f, edge * 0.5f, side));
                        float outward = side > reach ? 1f - Mathf.SmoothStep(0f, 1f, (side - reach) / fade) : 1f;
                        float ends = past > 0 ? 1f - Mathf.SmoothStep(0f, 1f, past / fade) : 1f;
                        float a = step * outward * ends;
                        if (a > 0) r.heights[i * r.n + j] += h * a;
                    }
                });
            }
        }

        // ------------------------------------------------------------------ walls in the scene

        static Transform featureRoot;
        static readonly Dictionary<string, Material> partMaterials = new Dictionary<string, Material>();

        /// <summary>The walls drawn as lines, built with Bards' LandmarkBuilder from the new world's specs (materials from
        /// the ruined walls Generate Open World built).</summary>
        static void BuildWalls(WorldResult r, TerrainSculptor s)
        {
            if (featureRoot) UnityEngine.Object.Destroy(featureRoot.gameObject);
            featureRoot = null;
            var t = s.Terrain; var o = t ? t.GetPosition() : Vector3.zero;
            float Ground(float x, float z) => s.HeightAt(x - o.x, z - o.z) + o.y;
            int built = 0;
            foreach (var spec in r.ops.landmarks)
            {
                if (spec.name == null || !spec.name.StartsWith("Kettle ", StringComparison.Ordinal)) continue;
                if (!featureRoot)
                {
                    var gw = GameObject.Find("Generated World");
                    featureRoot = new GameObject("Kettle Features").transform;
                    if (gw) featureRoot.SetParent(gw.transform, false);
                }
                if (Create(spec, featureRoot, Ground)) built++;
            }
            if (built > 0) Log.Info($"world features: built {built} wall piece(s) and structure(s)");
            int zones = 0;
            foreach (var f in features.Features)
                if (f.Kind == "zone" && f.Points.Count >= 3)
                {
                    if (!featureRoot)
                    {
                        var gw = GameObject.Find("Generated World");
                        featureRoot = new GameObject("Kettle Features").transform;
                        if (gw) featureRoot.SetParent(gw.transform, false);
                    }
                    if (MakeZone(f, featureRoot, Ground)) zones++;
                }
            if (zones > 0) Log.Info($"world features: {zones} music zone(s)");
        }

        /// <summary>An ellipse around a loop: the centre of its points, the axes of their spread, the size reaching the
        /// farthest point along each axis.</summary>
        static void FitEllipse(List<float[]> pts, out Vector2 centre, out Vector2 size, out float yaw)
        {
            centre = Vector2.zero;
            foreach (var p in pts) centre += new Vector2(p[0], p[1]);
            centre /= pts.Count;
            float cxx = 0, czz = 0, cxz = 0;
            foreach (var p in pts) { float dx = p[0] - centre.x, dz = p[1] - centre.y; cxx += dx * dx; czz += dz * dz; cxz += dx * dz; }
            float th = 0.5f * Mathf.Atan2(2 * cxz, cxx - czz);   // the main axis' angle from +x
            var u = new Vector2(Mathf.Cos(th), Mathf.Sin(th));
            yaw = Mathf.Atan2(u.x, u.y) * Mathf.Rad2Deg;          // local z along u
            var side = new Vector2(u.y, -u.x);                     // local x
            float ax = 1, az = 1;
            foreach (var p in pts) { var d = new Vector2(p[0], p[1]) - centre; ax = Math.Max(ax, Math.Abs(Vector2.Dot(d, side))); az = Math.Max(az, Math.Abs(Vector2.Dot(d, u))); }
            size = new Vector2(ax * 2, az * 2);
        }

        /// <summary>A Bards MusicZone for a painted zone: its music from the zone it lies in unless its knobs choose.</summary>
        static bool MakeZone(Feature f, Transform parent, Func<float, float, float> ground)
        {
            FitEllipse(f.Points, out var c, out var size, out float yaw);
            var at = new Vector3(c.x, ground(c.x, c.y), c.y);
            // the zone it lies in: Bards' own (not an earlier build of a painted one, which is on its way out)
            MusicZone around = null;
            foreach (var z in MusicZone.All)
                if (z && z.isActiveAndEnabled && (z.zoneName == null || !z.zoneName.StartsWith("Kettle ", StringComparison.Ordinal)) && z.Contains(at)
                    && (around == null || z.priority > around.priority)) around = z;
            var go = new GameObject("Kettle " + f.Id);
            go.transform.SetParent(parent, false);
            go.transform.SetPositionAndRotation(at, Quaternion.Euler(0, yaw, 0));
            var mz = go.AddComponent<MusicZone>();
            mz.zoneName = "Kettle " + f.Id;
            mz.shape = MusicZone.Shape.Ellipse;
            mz.size = size;
            mz.priority = (int)f.K("priority");
            var src = around != null ? around.music : new ZoneMusic();
            int key = (int)f.K("key"), mode = (int)f.K("mode");
            mz.music = new ZoneMusic
            {
                key = key >= 0 && key < Keys.Length ? Keys[key] : src.key,
                mode = mode >= 0 && mode < Modes.Length ? Modes[mode] : src.mode,
                meter = src.meter,
            };
            if (around != null) { mz.kind = around.kind; mz.museTags = new List<string>(around.museTags); mz.museDifficulty = around.museDifficulty; }
            Log.Info($"world features: {mz.zoneName} is a {size.x:0}×{size.y:0} m music zone in {mz.music.key} {mz.music.mode} {mz.music.meter} (inside {(around != null ? around.DisplayName : "nothing")})");
            return true;
        }

        static bool Create(LandmarkSpec spec, Transform parent, Func<float, float, float> ground)
        {
            if (LandmarkBuilder.FoliageProfile == null)
                LandmarkBuilder.FoliageProfile = AssetLoader.LoadMain("Assets/Tuning/World/Landmark Foliage.asset", typeof(LandmarkFoliageProfile)) as LandmarkFoliageProfile;
            BuiltLandmark b;
            try { b = LandmarkBuilder.Build(spec, ground); }
            catch (Exception e) { Log.Warn($"world features: {spec.name}: {e.Message}"); return false; }
            if (b == null) return false;
            var root = new GameObject(spec.name).transform;
            root.SetParent(parent, false);
            root.SetPositionAndRotation(b.position, b.rotation);
            foreach (var part in SurfaceFinish.Apply(b.geometry, b.surface))
            {
                if (part.triangles.Count == 0) continue;
                var go = new GameObject(part.name);
                go.transform.SetParent(root, false);
                var mesh = new Mesh { name = "Part " + part.name };
                if (part.vertices.Count > 65000) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
                mesh.SetVertices(part.vertices);
                mesh.SetTriangles(part.triangles, 0);
                if (part.normals != null && part.normals.Count == part.vertices.Count) mesh.SetNormals(part.normals); else mesh.RecalculateNormals();
                if (part.colors != null && part.colors.Count == part.vertices.Count) mesh.SetColors(part.colors);
                if (part.uvs != null && part.uvs.Count == part.vertices.Count) mesh.SetUVs(0, part.uvs);
                mesh.RecalculateBounds();
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                go.AddComponent<MeshRenderer>().sharedMaterial = PartMaterial(part.name);
            }
            if (b.foliage != null && b.foliage.leaves.Count > 0)
            {
                var f = b.foliage;
                var mesh = new Mesh { name = "Foliage" };
                mesh.indexFormat = f.vertices.Count > 65000 ? UnityEngine.Rendering.IndexFormat.UInt32 : UnityEngine.Rendering.IndexFormat.UInt16;
                mesh.SetVertices(f.vertices); mesh.SetNormals(f.normals); mesh.SetUVs(0, f.uvs); mesh.SetColors(f.colors);
                mesh.SetUVs(1, f.cardCentres); mesh.SetUVs(2, f.cardCorners);
                mesh.SetTriangles(f.leaves, 0);
                mesh.RecalculateBounds();
                var go = new GameObject("Foliage");
                go.transform.SetParent(root, false);
                go.AddComponent<MeshFilter>().sharedMesh = mesh;
                go.AddComponent<MeshRenderer>().sharedMaterial = PartMaterial("Foliage");
            }
            foreach (var c in b.colliders)
            {
                if (!c.isBox) continue;
                var go = new GameObject(c.name ?? "Collider");
                go.transform.SetParent(root, false);
                go.transform.localPosition = c.centre; go.transform.localRotation = c.rotation;
                go.AddComponent<BoxCollider>().size = c.size;
            }
            return true;
        }

        /// <summary>The material Generate Open World gave a part of this name on some landmark (they share them by look).</summary>
        static Material PartMaterial(string part)
        {
            if (partMaterials.TryGetValue(part, out var m) && m) return m;
            var lm = GameObject.Find("Generated World/Landmarks");
            Material any = null;
            if (lm)
                foreach (var r in lm.GetComponentsInChildren<MeshRenderer>())
                {
                    if (!r.sharedMaterial) continue;
                    any ??= r.sharedMaterial;
                    if (r.name == part) { partMaterials[part] = r.sharedMaterial; return r.sharedMaterial; }
                }
            return any;
        }

        // ------------------------------------------------------------------ the window section

        static void FeaturesSection()
        {
            LoadFeatures();
            ImGui.Separator();
            if (openShapes != null) { ImGui.SetNextItemOpen(openShapes.Value); openShapes = null; }
            if (!ImGui.CollapsingHeader("Shapes and lines", ImGuiTreeNodeFlags.DefaultOpen)) return;
            float s = EditorApp.Scale;
            ImGui.SetNextItemWidth(120 * s);
            ImGui.Combo("##stamp", ref stampChoice, StampKinds, StampKinds.Length);
            ImGui.SameLine();
            if (ImGui.Button("Place stamp") && CentreGround(out var at)) AddFeature(StampKinds[stampChoice], new List<float[]> { P(at.x, at.z) });
            ImGui.SetNextItemWidth(120 * s);
            ImGui.Combo("##structure", ref structureChoice, StructureLabels, StructureLabels.Length);
            ImGui.SameLine();
            if (ImGui.Button("Place structure") && CentreGround(out var at2)) AddFeature(StructureKinds[structureChoice], new List<float[]> { P(at2.x, at2.z) });
            ImGui.SetNextItemWidth(120 * s);
            ImGui.Combo("##line", ref lineChoice, LineLabels, LineLabels.Length);
            ImGui.SameLine();
            if (drawing == null) { if (ImGui.Button("Draw line")) { drawing = LineKinds[lineChoice]; drawPoints.Clear(); } }
            else
            {
                if (ImGui.Button("Finish")) FinishLine();
                ImGui.SameLine();
                if (ImGui.Button("Cancel")) drawing = null;
                ImGui.TextDisabled("Click the ground to add points; right-click or Enter finishes, Esc cancels.");
            }
            foreach (var f in features.Features)
            {
                bool sel = selectedFeature == f;
                if (ImGui.Selectable($"{f.Id}  ##feature/{f.Id}", sel)) { selectedFeature = f; selected = null; }
                ImGui.SameLine(); ImGui.TextDisabled(IsStamp(f.Kind) ? "stamp" : IsStructure(f.Kind) ? "structure" : $"{f.Points.Count} points");
            }
            if (selectedFeature == null || !features.Features.Contains(selectedFeature)) return;
            var sf = selectedFeature;
            ImGui.PushItemWidth(-120 * s);
            foreach (var key in Defaults(sf.Kind).Keys)
            {
                float v = sf.K(key);
                string id = $"{key}##f/{sf.Id}";
                float speed = key == "maxGrade" || key == "damage" ? 0.005f : key == "yaw" ? 1f : Math.Max(0.05f, Math.Abs(v) * 0.01f);
                ImGui.DragFloat(id, ref v, speed, 0, 0, speed < 0.01f ? "%.3f" : "%.1f");
                if (ImGui.IsItemActive()) editing[id] = v.ToString(CultureInfo.InvariantCulture);
                if (ImGui.IsItemDeactivatedAfterEdit() && editing.Remove(id, out var nv) && float.TryParse(nv, NumberStyles.Float, CultureInfo.InvariantCulture, out float nf))
                    ChangeFeatures($"{sf.Id} {key}", () => sf.Knobs[key] = nf);
                else if (!ImGui.IsItemActive()) editing.Remove(id);
            }
            ImGui.PopItemWidth();
            if (ImGui.Button("Delete " + sf.Id)) { var f = sf; ChangeFeatures("delete " + f.Id, () => features.Features.Remove(f)); selectedFeature = null; }
        }

        static void FinishLine()
        {
            if (drawing != null && drawPoints.Count >= 2) AddFeature(drawing, new List<float[]>(drawPoints));
            drawing = null; drawPoints.Clear();
        }

        static bool CentreGround(out Vector3 at)
        {
            var io = ImGui.GetIO();
            return GroundUnder(EditorApp.ScreenRay(io.DisplaySize * 0.5f), out at);
        }

        // ------------------------------------------------------------------ handles

        static readonly NV2[] linePts = new NV2[256];

        /// <summary>Draws the features; draws new lines; drags their points. True when it took the mouse.</summary>
        static bool FeatureSceneTool(bool overUi)
        {
            LoadFeatures();
            var dl = ImGui.GetBackgroundDrawList();
            var io = ImGui.GetIO();
            float s = EditorApp.Scale;
            var mouse = io.MousePos;
            Feature hoverF = null; int hoverP = -1; float best = 10 * s;
            foreach (var f in features.Features)
            {
                bool sel = f == selectedFeature;
                uint col = IsStructure(f.Kind) ? 0xFF40C0F0u : f.Kind == "zone" ? 0xFF40E0E0u : IsStamp(f.Kind) ? 0xFFF090C0u : f.Kind is "road" or "trail" ? 0xFF6090C8u : f.Kind == "river" ? 0xFFF0A040u : f.Kind == "wall" ? 0xFFB0B0B0u : 0xFF70D070u;
                // its outline: a stamp's reach, a line's path
                if (IsPoint(f.Kind)) StampOutline(dl, f, sel ? col : (col & 0x00FFFFFFu) | 0x90000000u);
                else if (f.Kind == "zone" && f.Points.Count >= 3) ZoneOutline(dl, f, sel ? col : (col & 0x00FFFFFFu) | 0xA0000000u, sel);
                else Polyline(dl, f.Points, sel ? col : (col & 0x00FFFFFFu) | 0xA0000000u, sel ? 3f : 2f);
                for (int k = 0; k < f.Points.Count; k++)
                {
                    if (!EditorApp.WorldToScreen(Ground(new Vector2(f.Points[k][0], f.Points[k][1])), out var sp)) continue;
                    float r = (sel ? 6f : 4.5f) * s;
                    dl.AddCircleFilled(sp, r + 2 * s, 0xC0000000u);
                    dl.AddCircleFilled(sp, r, col);
                    if (k == 0) { dl.AddText(sp + new NV2(9 * s, -8 * s) + new NV2(1, 1), 0xC0000000u, f.Id); dl.AddText(sp + new NV2(9 * s, -8 * s), 0xFFFFFFFFu, f.Id); }
                    float d = (sp - mouse).Length();
                    if (!overUi && drawing == null && dragFeature == null && d < best) { best = d; hoverF = f; hoverP = k; }
                }
            }

            // drawing a new line: clicks add points
            if (drawing != null)
            {
                var pts = new List<float[]>(drawPoints);
                if (!overUi && GroundUnder(EditorApp.ScreenRay(mouse), out var under)) pts.Add(P(under.x, under.z));
                Polyline(dl, pts, 0xFFFFFFFFu, 2f);
                EditorApp.Status($"Drawing a {drawing}: {drawPoints.Count} point(s). Right-click or Enter finishes, Esc cancels.");
                if (ImGui.IsKeyPressed(ImGuiKey.Escape, false)) { drawing = null; drawPoints.Clear(); return true; }
                if (ImGui.IsKeyPressed(ImGuiKey.Enter, false) || (!overUi && ImGui.IsMouseClicked(ImGuiMouseButton.Right))) { FinishLine(); return true; }
                if (!overUi && ImGui.IsMouseClicked(ImGuiMouseButton.Left) && GroundUnder(EditorApp.ScreenRay(mouse), out var hit)) drawPoints.Add(P(hit.x, hit.z));
                return !overUi;
            }

            // dragging a point
            if (dragFeature != null)
            {
                if (ImGui.IsMouseDown(ImGuiMouseButton.Left))
                {
                    if (GroundUnder(EditorApp.ScreenRay(mouse), out var hit)) dragFeature.Points[dragPoint] = P(hit.x, hit.z);
                    EditorApp.Status($"{dragFeature.Id}: point {dragPoint + 1} at ({dragFeature.Points[dragPoint][0]:0}, {dragFeature.Points[dragPoint][1]:0}) (let go to regenerate)");
                }
                else
                {
                    var f = dragFeature; int k = dragPoint; var to = f.Points[k];
                    var from = JsonSerializer.Deserialize<float[][]>(dragFeatureFrom);
                    f.Points[k] = from[k];   // back, so the change is recorded as one step
                    dragFeature = null; dragPoint = -1;
                    ChangeFeatures($"move {f.Id}", () => f.Points[k] = to);
                }
                return true;
            }
            if (hoverF != null && ImGui.IsMouseClicked(ImGuiMouseButton.Left))
            {
                selectedFeature = hoverF; selected = null;
                dragFeature = hoverF; dragPoint = hoverP; dragFeatureFrom = JsonSerializer.Serialize(hoverF.Points);
                return true;
            }
            if (hoverF != null && selectedFeature != null && ImGui.IsKeyPressed(ImGuiKey.Delete, false))
            {
                var f = selectedFeature; ChangeFeatures("delete " + f.Id, () => features.Features.Remove(f)); selectedFeature = null;
            }
            return hoverF != null;
        }

        static void Polyline(ImDrawListPtr dl, List<float[]> pts, uint col, float width)
        {
            // each segment followed over the ground every few metres
            int n = 0;
            for (int k = 0; k + 1 < pts.Count; k++)
            {
                var a = new Vector2(pts[k][0], pts[k][1]); var b = new Vector2(pts[k + 1][0], pts[k + 1][1]);
                int steps = Math.Clamp((int)((b - a).magnitude / 6f), 1, 64);
                for (int i = (k == 0 ? 0 : 1); i <= steps && n < linePts.Length; i++)
                {
                    if (!EditorApp.WorldToScreen(Ground(Vector2.Lerp(a, b, i / (float)steps)) + Vector3.up * 0.4f, out linePts[n])) { FlushLine(dl, n, col, width); n = 0; continue; }
                    n++;
                }
            }
            FlushLine(dl, n, col, width);
        }

        static void FlushLine(ImDrawListPtr dl, int n, uint col, float width)
        {
            if (n < 2) return;
            unsafe { fixed (NV2* p = linePts) dl.AddPolyline(ref p[0], n, col, ImDrawFlags.None, width * EditorApp.Scale); }
        }

        static void StampOutline(ImDrawListPtr dl, Feature f, uint col)
        {
            var c = new Vector2(f.Points[0][0], f.Points[0][1]);
            if (f.Kind is "ridge" or "ravine" or "gorge")
            {
                float yaw = f.K("yaw"), half = f.K("length") * 0.5f, w = f.K("width") * 0.5f + (f.Kind == "ridge" ? f.K("falloff") * 0.5f : 0);
                var dir = new Vector2(Mathf.Sin(yaw * Mathf.Deg2Rad), Mathf.Cos(yaw * Mathf.Deg2Rad)); var side = new Vector2(dir.y, -dir.x);
                Polyline(dl, new List<float[]> { V(c - dir * half - side * w), V(c + dir * half - side * w), V(c + dir * half + side * w), V(c - dir * half + side * w), V(c - dir * half - side * w) }, col, 1.5f);
                return;
            }
            float r = IsStructure(f.Kind) ? Math.Max(3f, f.K("pad")) : f.Kind == "mountain" ? f.K("radius") : f.Kind == "mesa" ? f.K("radius") + f.K("edge") : f.K("radius");
            var ring = new List<float[]>();
            for (int k = 0; k <= 48; k++) { float a = k / 48f * Mathf.PI * 2; ring.Add(V(c + new Vector2(Mathf.Sin(a), Mathf.Cos(a)) * r)); }
            Polyline(dl, ring, col, 1.5f);
        }

        static float[] V(Vector2 v) => P(v.x, v.y);

        /// <summary>A painted zone: the loop as drawn (thin) and the ellipse the music zone takes (thick).</summary>
        static void ZoneOutline(ImDrawListPtr dl, Feature f, uint col, bool sel)
        {
            var loop = new List<float[]>(f.Points) { f.Points[0] };
            Polyline(dl, loop, (col & 0x00FFFFFFu) | 0x60000000u, 1.2f);
            FitEllipse(f.Points, out var c, out var size, out float yaw);
            var rot = Quaternion.Euler(0, yaw, 0);
            var ring = new List<float[]>();
            for (int k = 0; k <= 64; k++)
            {
                float a = k / 64f * Mathf.PI * 2;
                var l = rot * new Vector3(Mathf.Cos(a) * size.x * 0.5f, 0, Mathf.Sin(a) * size.y * 0.5f);
                ring.Add(P(c.x + l.x, c.y + l.z));
            }
            Polyline(dl, ring, col, sel ? 3f : 2f);
        }

        // ------------------------------------------------------------------ scripts

        /// <summary>{"do":"feature-add","kind":"mountain","at":[x,z],"knobs":{"height":120}} or "points":[[x,z],…] for lines;
        /// "feature-set" (id, key, value), "feature-move" (id, point, to:[x,z]), "feature-delete" (id), "feature-report",
        /// "feature-save", "feature-draw" (kind, points: clicks a line in as the mouse would).</summary>
        static bool FeatureCommand(string op, JsonElement c)
        {
            LoadFeatures();
            string S(string k) => c.TryGetProperty(k, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.GetRawText()) : null;
            float[] Pt(JsonElement e) => new[] { e[0].GetSingle(), e[1].GetSingle() };
            var f = S("id") is string id ? features.Features.Find(x => x.Id == id) : null;
            switch (op)
            {
                case "feature-add":
                {
                    string kind = S("kind");
                    if (kind == null || (!IsPoint(kind) && Array.IndexOf(LineKinds, kind) < 0)) { Log.Warn($"world features: no kind '{kind}'"); return true; }
                    var pts = new List<float[]>();
                    if (c.TryGetProperty("at", out var at)) pts.Add(Pt(at));
                    if (c.TryGetProperty("points", out var ps)) foreach (var p in ps.EnumerateArray()) pts.Add(Pt(p));
                    var knobs = new Dictionary<string, float>();
                    if (c.TryGetProperty("knobs", out var ks)) foreach (var k in ks.EnumerateObject()) knobs[k.Name] = k.Value.GetSingle();
                    var nf = AddFeature(kind, pts, knobs);
                    Log.Info($"world features: added {nf.Id} ({nf.Points.Count} point(s))");
                    return true;
                }
                case "feature-set":
                    if (f == null || S("key") == null || !c.TryGetProperty("value", out var val)) { Log.Warn("world features: feature-set needs id, key, value"); return true; }
                    float fv = val.GetSingle(); string key = S("key");
                    ChangeFeatures($"{f.Id} {key}", () => f.Knobs[key] = fv);
                    return true;
                case "feature-move":
                    if (f == null || !c.TryGetProperty("to", out var to)) { Log.Warn("world features: feature-move needs id, to"); return true; }
                    int pi = c.TryGetProperty("point", out var pe) ? pe.GetInt32() : 0;
                    var dest = Pt(to);
                    ChangeFeatures($"move {f.Id}", () => f.Points[pi] = dest);
                    return true;
                case "feature-delete":
                    if (f != null) { var df = f; ChangeFeatures("delete " + df.Id, () => features.Features.Remove(df)); }
                    return true;
                case "feature-vr-line":
                    // {"do":"feature-vr-line","kind":"road"} (or "off"): what the wrist panel's Line button sets
                    Kettle.Compat.VrTools.LineKind = S("kind") is string vk && vk != "off" ? vk : null;
                    return true;
                case "feature-vr-place":
                    // {"do":"feature-vr-place","kind":"tower"} (or "off"): what the wrist panel's Place button sets
                    Kettle.Compat.VrTools.PlaceKind = S("kind") is string pk && pk != "off" ? pk : null;
                    if (Kettle.Compat.VrTools.PlaceKind != null) Kettle.Compat.VrTools.LineKind = null;
                    return true;
                case "feature-save":
                    new FeatureSaver().Save();
                    return true;
                case "feature-shade":
                {
                    // a hillshade of the live ground ({at:[x,z], size, path}), features' points marked: to look at shapes from straight above
                    var sc = Terrain.activeTerrain ? TerrainEdits.Instance?.For(Terrain.activeTerrain.terrainData, Terrain.activeTerrain) : null;
                    if (sc == null || !c.TryGetProperty("at", out var ce)) { Log.Warn("world features: feature-shade needs the terrain and at"); return true; }
                    var at = Pt(ce); float size = c.TryGetProperty("size", out var se) ? se.GetSingle() : 600f;
                    string path = S("path") ?? "logs/shade.png";
                    const int N = 600; var px = new byte[N * N * 4]; float st = size / N;
                    var o = sc.Terrain.GetPosition();
                    float H(float x, float z) => sc.HeightAt(x - o.x, z - o.z);
                    for (int i = 0; i < N; i++)
                        for (int j = 0; j < N; j++)
                        {
                            float x = at[0] - size / 2 + j * st, z = at[1] + size / 2 - i * st;
                            float dx = (H(x + st, z) - H(x - st, z)) / (2 * st), dz = (H(x, z + st) - H(x, z - st)) / (2 * st);
                            var n = new Vector3(-dx, 1, -dz).normalized;
                            float sh = Mathf.Clamp01(Vector3.Dot(n, new Vector3(-0.5f, 0.75f, 0.45f).normalized));
                            float h = H(x, z), band = (h % 10f) < 0.6f ? 0.85f : 1f;   // 10 m contours
                            int k = (i * N + j) * 4;
                            px[k] = (byte)(255 * sh * band); px[k + 1] = (byte)(255 * sh * band); px[k + 2] = (byte)(255 * sh * band); px[k + 3] = 255;
                            // terrain holes (cave mouths) in blue
                            var td = sc.Terrain.terrainData; int hr = td.heightmapResolution - 1;
                            if (td.IsHole((int)((x - o.x) / td.size.x * hr), (int)((z - o.z) / td.size.z * hr))) { px[k] = 40; px[k + 1] = 80; px[k + 2] = 255; }
                        }
                    foreach (var f2 in features.Features)
                        foreach (var p in f2.Points)
                        {
                            int cj = (int)((p[0] - at[0] + size / 2) / st), ci = (int)((at[1] + size / 2 - p[1]) / st);
                            for (int a = -3; a <= 3; a++) for (int b = -3; b <= 3; b++)
                                if (ci + a >= 0 && ci + a < N && cj + b >= 0 && cj + b < N) { int k = ((ci + a) * N + cj + b) * 4; px[k] = 255; px[k + 1] = 60; px[k + 2] = 40; }
                        }
                    Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
                    using (var fs = File.Create(path)) new StbImageWriteSharp.ImageWriter().WritePng(px, N, N, StbImageWriteSharp.ColorComponents.RedGreenBlueAlpha, fs);
                    Log.Info($"world features: shade {path}");
                    return true;
                }
                case "feature-report":
                    foreach (var x in features.Features) Log.Info($"world features: {x.Id} ({x.Kind}) {x.Points.Count} point(s), knobs {string.Join(", ", x.Knobs)}");
                    return true;
            }
            return false;
        }
    }
}
