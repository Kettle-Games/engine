using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Kettle is a general engine; a game's names belong to the game. The engine's code names no game, and a
/// game's own names reach Kettle's shaders through its <c>shader-map.json</c>.</summary>
static class NeutralChecks
{
    // a game named only here; comments may still cite it as a source
    static readonly string[] Games = ["Bards"];

    // not yet moved out, by their lanes (shrinks to nothing)
    static readonly string[] Pending = ["modules/Unity/Kettle.Unity.Import/UnityConverter.cs"];

    /// <summary>No game's name in the code (strings, identifiers) of modules/, platform/, kernel/ or runtime/.</summary>
    [Check("engine-names-no-game", Order = 2)]
    static void NoGameNames()
    {
        var found = new List<string>();
        int files = 0;
        foreach (var dir in new[] { "modules", "platform", "kernel", "runtime" })
            foreach (var path in Directory.EnumerateFiles(Paths.Of(dir), "*.*", SearchOption.AllDirectories))
            {
                string rel = Path.GetRelativePath(Paths.Engine, path).Replace('\\', '/');
                if (rel.Contains("/obj/") || rel.Contains("/bin/") || Pending.Contains(rel)) continue;
                if (!(path.EndsWith(".cs") || path.EndsWith(".hlsl") || path.EndsWith(".hlsli") || path.EndsWith(".json"))) continue;
                files++;
                int n = 0;
                foreach (var line in Code(File.ReadAllText(path)))
                {
                    n++;
                    if (line.Contains("\"checks\":")) continue;   // a module.json's list of the checks that cover it (a game's own checks among them)
                    foreach (var game in Games)
                        if (line.Contains(game, StringComparison.OrdinalIgnoreCase)) { found.Add($"{rel}:{n}: {line.Trim()}"); break; }
                }
            }
        Expect.That(found.Count == 0, $"{found.Count} lines name a game:\n  " + string.Join("\n  ", found.Take(20)));
        Note.Add($"{files} files name no game ({Pending.Length} still to move: {string.Join(", ", Pending.Select(Path.GetFileName))})");
    }

    /// <summary>Each line of C#/HLSL with its comments taken out (// to the end of a line outside a string, and /* */).</summary>
    static IEnumerable<string> Code(string text)
    {
        var line = new System.Text.StringBuilder();
        bool str = false, block = false;
        for (int i = 0; i < text.Length; i++)
        {
            char c = text[i];
            if (c == '\n') { yield return line.ToString(); line.Clear(); str = false; continue; }
            if (block) { if (c == '*' && i + 1 < text.Length && text[i + 1] == '/') { block = false; i++; } continue; }
            if (!str && c == '/' && i + 1 < text.Length && text[i + 1] == '/') { while (i + 1 < text.Length && text[i + 1] != '\n') i++; continue; }
            if (!str && c == '/' && i + 1 < text.Length && text[i + 1] == '*') { block = true; i++; continue; }
            if (c == '"' && (i == 0 || text[i - 1] != '\\')) str = !str;
            line.Append(c);
        }
        yield return line.ToString();
    }

    /// <summary>A game's names for Kettle's shaders and properties: a material on the game's shader name is Kettle's
    /// shader, its properties and the globals its scripts set are Kettle's, whichever name is used first.</summary>
    [Check("shader-map", Order = 40)]
    static void Map()
    {
        string dir = Paths.Scratch("shader-map");
        Directory.CreateDirectory(dir);
        File.WriteAllText(Path.Combine(dir, "shader-map.json"), """
            {"shaders": {"Checkgame/Meadow Grass": "Kettle/Grass"},
             "properties": {"_CheckgameWind": "_Wind", "_CheckgameTint": "_TipTint"}}
            """);
        Expect.Equal(3, ShaderMap.Load(dir), "names aliased");
        Expect.Equal(0, ShaderMap.Load(Paths.Scratch("shader-map-none")), "no map: nothing");

        var grass = Shader.Find("Checkgame/Meadow Grass");
        Expect.Equal("Kettle/Grass", grass.name, "the game's shader name is Kettle's shader");
        Expect.That(ReferenceEquals(grass, Shader.Find("Kettle/Grass")), "one shader either way");
        // the game's name first, then Kettle's: one id
        int wind = Shader.PropertyToID("_CheckgameWind");
        Expect.Equal(wind, Shader.PropertyToID("_Wind"), "a global's two names, one id");
        Shader.SetGlobalVector("_CheckgameWind", new System.Numerics.Vector4(1, 2, 3, 4));
        Expect.Equal(new System.Numerics.Vector4(1, 2, 3, 4), Shader.GetGlobalVector("_Wind"), "a script's global, read by Kettle's name");
        // Kettle's name first, then the game's
        int tint = Shader.PropertyToID("_TipTint");
        Expect.Equal(tint, Shader.PropertyToID("_CheckgameTint"), "a property's two names, one id");
        var m = new Material(grass);
        m.SetColor("_CheckgameTint", Color.red);
        Expect.Equal(Color.red, m.GetColor("_TipTint"), "a material's property, read by Kettle's name");

        // a name used before the map is read keeps its own id, and says so
        Shader.PropertyToID("_CheckgameLate");
        Expect.That(!Shader.Alias("_CheckgameLate", "_Wind", property: true), "too late to alias");
    }
}
