using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Kettle.World
{
    /// <summary>
    /// What a project tells the world tools (kettle.project.json, "world"): where its terrain edits are kept, the file
    /// whose "palette" names ground colours for the paint tool, the behaviour that holds its scattered props (trees,
    /// rocks, flowers) for the scatter brush, and the road mask paint clears. Paths are asset paths, relative to the
    /// project's content (and to its edit layer when it has one). A project without a "world" section gets <see cref="Default"/>.
    /// </summary>
    public sealed class WorldSettings
    {
        /// <summary>Terrain edits (stroke layers per terrain).</summary>
        public string Edits = "Assets/World/Terrain.edits.json";
        /// <summary>A JSON file with a "palette" object of name → "#rrggbb", or null for <see cref="DefaultPalette"/>.</summary>
        public string Palette;
        /// <summary>The type name of the behaviour whose instance list the scatter brush adds to and erases from (it needs
        /// the same shape as the one the engine knows: a list of placed instances and a rebuild method), or null for none.</summary>
        public string Scatter;
        /// <summary>"Type.field": a behaviour's texture that marks roads on the ground (a signed distance to a road's
        /// edge in red, 255 = far outside), which paint strokes clear; or null.</summary>
        public string RoadMask;

        public static WorldSettings Default => new WorldSettings();
        /// <summary>The running project's, set by the host before the world tools start.</summary>
        public static WorldSettings Current = Default;

        public static readonly (string Name, string Hex)[] DefaultPalette = { ("Grass", "#5e9c4a"), ("Dirt", "#8c6a48"), ("Rock", "#7d7a76") };

        /// <summary>Reads a "world" object from a project file; null or not an object gives the default.</summary>
        public static WorldSettings From(JsonElement? world)
        {
            var w = new WorldSettings();
            if (world is not JsonElement e || e.ValueKind != JsonValueKind.Object) return w;
            if (e.TryGetProperty("edits", out var v) && v.ValueKind == JsonValueKind.String) w.Edits = v.GetString();
            if (e.TryGetProperty("palette", out v) && v.ValueKind == JsonValueKind.String) w.Palette = v.GetString();
            if (e.TryGetProperty("scatter", out v) && v.ValueKind == JsonValueKind.String) w.Scatter = v.GetString();
            if (e.TryGetProperty("roadMask", out v) && v.ValueKind == JsonValueKind.String) w.RoadMask = v.GetString();
            return w;
        }

        public bool IsDefault => Edits == Default.Edits && Palette == null && Scatter == null && RoadMask == null;

        public void WriteTo(Utf8JsonWriter w, string name)
        {
            w.WriteStartObject(name);
            w.WriteString("edits", Edits);
            if (Palette != null) w.WriteString("palette", Palette);
            if (Scatter != null) w.WriteString("scatter", Scatter);
            if (RoadMask != null) w.WriteString("roadMask", RoadMask);
            w.WriteEndObject();
        }

        /// <summary>The paint tool's colours from a palette file (comments and trailing commas allowed), else the defaults.
        /// <paramref name="warn"/> hears why a file couldn't be read.</summary>
        public static List<(string Name, string Hex)> ReadPalette(string path, Action<string> warn = null)
        {
            var list = new List<(string, string)>();
            if (path != null && File.Exists(path))
            {
                try
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
                    if (doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("palette", out var pal) && pal.ValueKind == JsonValueKind.Object)
                        foreach (var p in pal.EnumerateObject()) if (p.Value.ValueKind == JsonValueKind.String) list.Add((p.Name, p.Value.GetString()));
                }
                catch (Exception e) { warn?.Invoke($"palette {path}: {e.Message}"); }
            }
            if (list.Count == 0) list.AddRange(DefaultPalette);
            return list;
        }
    }
}
