using System.Text.Json;

namespace Kettle.Render;

/// <summary>
/// A game's names for Kettle's shaders, properties and globals, from <c>shader-map.json</c> in its project:
/// <code>{"shaders": {"Game/Grass": "Kettle/Grass"}, "properties": {"_GameWind": "_Wind"}}</code>
/// A ported game keeps its own names in its materials and scripts; Kettle draws them with its shaders (see
/// docs/Shaders.md for what each takes). Loaded once when the project opens, before its scenes and scripts.
/// </summary>
public static class ShaderMap
{
    /// <summary>Reads <c>shader-map.json</c> in <paramref name="projectRoot"/>, if there is one; how many names it
    /// aliased (0 without a map). A name already in use under its own identity is logged and left alone.</summary>
    public static int Load(string projectRoot)
    {
        string path = Path.Combine(projectRoot, "shader-map.json");
        if (!File.Exists(path)) return 0;
        using var doc = JsonDocument.Parse(File.ReadAllText(path));
        int n = 0;
        foreach (var (key, property) in new[] { ("shaders", false), ("properties", true) })
        {
            if (!doc.RootElement.TryGetProperty(key, out var map)) continue;
            foreach (var e in map.EnumerateObject())
            {
                if (Shader.Alias(e.Name, e.Value.GetString(), property)) n++;
                else Log.Warn($"shader-map.json: \"{e.Name}\" was used before the map was read; it stays its own");
            }
        }
        return n;
    }
}
