using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using Kettle.Compat.Loading;
using UnityEngine;

namespace Kettle.Compat.Editing
{
    /// <summary>
    /// Terrain edits (docs/TerrainEditor.md, T1): stroke layers per terrain in one JSON file in the edit layer
    /// (`edits/bards/Assets/World/Overworld.edits.json`; Bards' own copy, if it ever has one, is read when the edit layer
    /// has none). Terrains with strokes get them applied when they first appear; the brush makes new strokes; undo and
    /// save go through <see cref="EditCommands"/> like every other edit.
    /// </summary>
    public sealed class TerrainEdits : EditCommands.ISaver
    {
        public static string FilePath = "Assets/World/Overworld.edits.json";
        /// <summary>The stage new layers get: "landform" once a host can regenerate the world (roads route over sculpted
        /// ground), else "finish" (on top of the baked terrain).</summary>
        public static string DefaultStage = "finish";
        public static TerrainEdits Instance { get; private set; }

        TerrainEditFile file = new TerrainEditFile();
        readonly Dictionary<TerrainData, TerrainSculptor> sculptors = new Dictionary<TerrainData, TerrainSculptor>();
        readonly List<Terrain> scan = new List<Terrain>();
        bool dirty;
        public readonly TerrainBrush Brush;

        public bool Dirty => dirty;

        /// <summary>Raised when what the landform stage holds may have changed (a landform stroke made, undone or redone, a
        /// landform layer shown, hidden, faded, moved, added or deleted, or terrains attached with landform strokes): the
        /// host regenerates the world (T3). Argument: the terrain's sculptor.</summary>
        public static event Action<TerrainSculptor> LandformChanged;
        static void Landform(TerrainSculptor s, TerrainEditLayer l = null) { if (s != null && (l == null || l.Stage == "landform")) LandformChanged?.Invoke(s); }
        public static bool HasLandform(TerrainSculptor s) { foreach (var l in s.Set.Layers) if (l.Stage == "landform" && l.Strokes.Count > 0) return true; return false; }

        /// <summary>Ground colours by name for the paint tool: Overworld.json's "palette" (read only), else a few defaults.</summary>
        public static readonly List<(string Name, string Hex)> Palette = new List<(string, string)>();
        static void LoadPalette()
        {
            Palette.Clear();
            try
            {
                var db = AssetLoader.Db;
                string plan = db != null ? Path.Combine(db.EditRoot ?? db.ProjectRoot, "Assets/World/Overworld.json") : null;
                if (plan != null && !File.Exists(plan)) plan = Path.Combine(db.ProjectRoot, "Assets/World/Overworld.json");
                if (plan != null && File.Exists(plan))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(plan), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                    if (doc.RootElement.TryGetProperty("palette", out var pal))
                        foreach (var p in pal.EnumerateObject()) if (p.Value.ValueKind == JsonValueKind.String) Palette.Add((p.Name, p.Value.GetString()));
                }
            }
            catch (Exception e) { Log.Warn("terrain edits: palette: " + e.Message); }
            if (Palette.Count == 0) { Palette.Add(("Grass", "#5e9c4a")); Palette.Add(("Dirt", "#8c6a48")); Palette.Add(("Rock", "#7d7a76")); }
        }
        public string LoadedFrom { get; private set; }

        public static void Install(EngineOptions o)
        {
            if (Instance != null) return;
            Instance = new TerrainEdits();
            Instance.Load();
            LoadPalette();
            EditCommands.Savers.Add(Instance);
            PlayerLoop.EarlyUpdate += Instance.Attach;
        }

        TerrainEdits() { Brush = new TerrainBrush(this); }

        // ------------------------------------------------------------------ file

        static readonly JsonSerializerOptions Json = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true,
            Converters = { new DabsConverter() },
        };

        void Load()
        {
            var db = AssetLoader.Db;
            if (db == null) return;
            string edited = db.EditRoot != null ? Path.Combine(db.EditRoot, FilePath) : null;
            string own = Path.Combine(db.ProjectRoot, FilePath);
            string path = edited != null && File.Exists(edited) ? edited : File.Exists(own) ? own : null;
            if (path == null) return;
            try
            {
                file = JsonSerializer.Deserialize<TerrainEditFile>(File.ReadAllText(path), Json) ?? new TerrainEditFile();
                LoadedFrom = path;
                int strokes = 0; foreach (var t in file.Terrains.Values) foreach (var l in t.Layers) strokes += l.Strokes.Count;
                Log.Info($"terrain edits: {strokes} stroke(s) on {file.Terrains.Count} terrain(s) from {path}");
            }
            catch (Exception e) { Log.Exception(e, "terrain edits " + path); file = new TerrainEditFile(); }
        }

        public string Save()
        {
            var db = AssetLoader.Db;
            if (db?.EditRoot == null) { Log.Warn("terrain edits: no edit layer (--edits none), not saved"); return null; }
            string path = Path.Combine(db.EditRoot, FilePath);
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, JsonSerializer.Serialize(file, Json) + "\n");
            dirty = false;
            var sums = new System.Text.StringBuilder();
            foreach (var s in sculptors.Values) if (s != null) sums.Append($" {s.Key} heights {s.Checksum():x16}");
            Log.Info($"terrain edits: saved {path}{sums}");
            return path;
        }

        // ------------------------------------------------------------------ terrains

        static string KeyOf(TerrainData d)
        {
            if (AssetLoader.TryFindRef(d, out var guid, out _) && AssetLoader.Db?.GetPath(guid) is string p) return p;
            return "runtime:" + d.name;
        }

        /// <summary>Applies saved strokes to terrains as they appear (a few list checks a frame).</summary>
        void Attach()
        {
            if (file.Terrains.Count == 0) return;
            Terrain.GetActiveTerrains(scan);
            for (int i = 0; i < scan.Count; i++)
            {
                var d = scan[i] ? scan[i].terrainData : null;
                if (d == null || sculptors.ContainsKey(d)) continue;
                if (file.Terrains.ContainsKey(KeyOf(d))) For(d, scan[i]);
                else sculptors[d] = null;   // nothing saved for it; made on first use
            }
        }

        /// <summary>The sculptor for a terrain (created, with its saved strokes applied, on first use).</summary>
        public TerrainSculptor For(TerrainData d, Terrain terrain = null)
        {
            if (d == null) return null;
            if (sculptors.TryGetValue(d, out var s) && s != null) { if (!s.Terrain && terrain) s.Terrain = terrain; return s; }
            if (!terrain) { Terrain.GetActiveTerrains(scan); foreach (var t in scan) if (t && t.terrainData == d) { terrain = t; break; } }
            string key = KeyOf(d);
            if (!file.Terrains.TryGetValue(key, out var set)) file.Terrains[key] = set = new TerrainEditSet();
            if (set.Layers.Count == 0) set.Layers.Add(new TerrainEditLayer { Name = "Sculpt", Stage = DefaultStage });
            var t0 = System.Diagnostics.Stopwatch.StartNew();
            s = new TerrainSculptor(d, key, set) { Terrain = terrain };
            sculptors[d] = s;
            if (s.StrokeCount > 0)
            {
                s.Rebuild();
                Log.Info($"terrain edits: applied {s.StrokeCount} stroke(s) in {set.Layers.Count} layer(s) to {key} ({t0.ElapsedMilliseconds} ms), heights {s.Checksum():x16}");
                if (HasLandform(s)) Landform(s);
            }
            return s;
        }

        internal void MarkDirty() => dirty = true;

        // ------------------------------------------------------------------ layer commands (undoable)

        public void SetLayerVisible(TerrainSculptor s, TerrainEditLayer l, bool visible)
        {
            if (l.Visible == visible) return;
            l.Visible = visible; s.Rebuild(); dirty = true; Landform(s, l);
            EditCommands.Push($"{(visible ? "Show" : "Hide")} terrain layer {l.Name}",
                () => { l.Visible = !visible; s.Rebuild(); dirty = true; Landform(s, l); },
                () => { l.Visible = visible; s.Rebuild(); dirty = true; Landform(s, l); });
        }

        public void SetLayerOpacity(TerrainSculptor s, TerrainEditLayer l, float from, float to)
        {
            l.Opacity = to; s.Rebuild(); dirty = true;
            if (from == to) return;
            Landform(s, l);
            EditCommands.Push($"Terrain layer {l.Name} opacity",
                () => { l.Opacity = from; s.Rebuild(); dirty = true; Landform(s, l); },
                () => { l.Opacity = to; s.Rebuild(); dirty = true; Landform(s, l); });
        }

        public TerrainEditLayer AddLayer(TerrainSculptor s, string name)
        {
            var l = new TerrainEditLayer { Name = name, Stage = DefaultStage };
            s.Set.Layers.Add(l); dirty = true;
            EditCommands.Push("Add terrain layer " + name,
                () => { s.Set.Layers.Remove(l); s.Rebuild(); dirty = true; },
                () => { s.Set.Layers.Add(l); s.Rebuild(); dirty = true; });
            return l;
        }

        public void DeleteLayer(TerrainSculptor s, TerrainEditLayer l)
        {
            int i = s.Set.Layers.IndexOf(l);
            if (i < 0) return;
            s.Set.Layers.RemoveAt(i); s.Rebuild(); dirty = true; Landform(s, l);
            EditCommands.Push("Delete terrain layer " + l.Name,
                () => { s.Set.Layers.Insert(Math.Min(i, s.Set.Layers.Count), l); s.Rebuild(); dirty = true; Landform(s, l); },
                () => { s.Set.Layers.Remove(l); s.Rebuild(); dirty = true; Landform(s, l); });
        }

        public void MoveLayer(TerrainSculptor s, TerrainEditLayer l, int delta)
        {
            int i = s.Set.Layers.IndexOf(l), j = i + delta;
            if (i < 0 || j < 0 || j >= s.Set.Layers.Count) return;
            void Swap(int a, int b) { s.Set.Layers.RemoveAt(a); s.Set.Layers.Insert(b, l); s.Rebuild(); dirty = true; Landform(s, l); }
            Swap(i, j);
            EditCommands.Push("Reorder terrain layer " + l.Name, () => Swap(j, i), () => Swap(i, j));
        }

        /// <summary>Records a finished stroke (already applied) as an undo step.</summary>
        internal void StrokeDone(TerrainSculptor s, TerrainEditLayer l, TerrainStroke st, TerrainSculptor.Patch before)
        {
            dirty = true;
            if (st.Tool == TerrainTool.Scatter || st.Tool == TerrainTool.Erase)
            {
                EditCommands.Push($"Terrain {st.Tool.ToString().ToLowerInvariant()} {st.Kind} ({st.Dabs.Count} dabs)",
                    () => { l.Strokes.Remove(st); s.Rescatter(); dirty = true; },
                    () => { l.Strokes.Add(st); s.Rescatter(); dirty = true; });
                return;
            }
            if (st.Tool == TerrainTool.Paint)
            {
                var rect = TerrainSculptor.PaintArea(st);
                EditCommands.Push($"Terrain paint {st.Paint ?? st.Color} ({st.Dabs.Count} dabs)",
                    () => { l.Strokes.Remove(st); s.Repaint(rect); dirty = true; },
                    () => { l.Strokes.Add(st); s.Repaint(rect); dirty = true; });
                return;
            }
            var patch = before;
            Landform(s, l);
            EditCommands.Push($"Terrain {st.Tool.ToString().ToLowerInvariant()} ({st.Dabs.Count} dabs)",
                () =>
                {
                    l.Strokes.Remove(st);
                    // the patch is exact while this stroke was the last change there (undo runs newest first);
                    // with a layer that isn't visible the stroke never changed anything
                    if (l.Visible) s.Restore(patch);
                    dirty = true;
                    Landform(s, l);
                },
                () =>
                {
                    l.Strokes.Add(st);
                    if (l.Visible) patch = s.Reapply(st, l.Opacity);
                    dirty = true;
                    Landform(s, l);
                });
        }

        // ------------------------------------------------------------------ JSON: a stroke's dabs on one line

        sealed class DabsConverter : JsonConverter<List<TerrainDab>>
        {
            public override List<TerrainDab> Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o)
            {
                var list = new List<TerrainDab>();
                if (r.TokenType != JsonTokenType.StartArray) throw new JsonException("dabs: expected an array");
                while (r.Read() && r.TokenType != JsonTokenType.EndArray)
                {
                    if (r.TokenType != JsonTokenType.StartArray) throw new JsonException("dab: expected [x, z, pressure]");
                    var d = new TerrainDab { P = 1 };
                    int k = 0;
                    while (r.Read() && r.TokenType != JsonTokenType.EndArray)
                    {
                        float v = r.GetSingle();
                        if (k == 0) d.X = v; else if (k == 1) d.Z = v; else if (k == 2) d.P = v;
                        k++;
                    }
                    list.Add(d);
                }
                return list;
            }

            public override void Write(Utf8JsonWriter w, List<TerrainDab> v, JsonSerializerOptions o)
            {
                var sb = new StringBuilder(v.Count * 20 + 2);
                sb.Append('[');
                for (int i = 0; i < v.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    sb.Append('[').Append(v[i].X.ToString("0.###", CultureInfo.InvariantCulture)).Append(',')
                      .Append(v[i].Z.ToString("0.###", CultureInfo.InvariantCulture)).Append(',')
                      .Append(v[i].P.ToString("0.###", CultureInfo.InvariantCulture)).Append(']');
                }
                sb.Append(']');
                w.WriteRawValue(sb.ToString(), skipInputValidation: true);
            }
        }
    }
}
