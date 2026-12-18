using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Kettle.World
{
    /// <summary>
    /// What a project tells the world tools (kettle.project.json, "world"): where its terrain edits are kept and the file
    /// whose "palette" names ground colours for the paint tool. Paths are asset paths, relative to the project's content
    /// (and to its edit layer when it has one). A project without a "world" section gets <see cref="Default"/>. What the
    /// scatter brush places and what painting clears come from the project's code (plugins register scatter sets and paint
    /// links with the terrain tools), not from here.
    /// </summary>
    public sealed class WorldSettings
    {
        /// <summary>Terrain edits (stroke layers per terrain).</summary>
        public string Edits = "Assets/Terrain.edits.json";
        /// <summary>A JSON file with a "palette" object of name → "#rrggbb", or null for <see cref="DefaultPalette"/>.</summary>
        public string Palette;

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
            return w;
        }

        public bool IsDefault => Edits == Default.Edits && Palette == null;

        public void WriteTo(Utf8JsonWriter w, string name)
        {
            w.WriteStartObject(name);
            w.WriteString("edits", Edits);
            if (Palette != null) w.WriteString("palette", Palette);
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
