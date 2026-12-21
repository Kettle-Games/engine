using Kettle.Unity.Import;

namespace Kettle.Checks;

/// <summary>A game's port folder (ports/&lt;game&gt;/port.json): what it says, where its Unity project is found, and the
/// files it puts into a converted project (the shader map, shader pieces, project settings). And the engine's own port of Bards reads.</summary>
static class PortChecks
{
    [Check("port-plan", Order = 46)]
    static void Plan()
    {
        string dir = Paths.Scratch("port-plan"), port = Path.Combine(dir, "port"), game = Path.Combine(dir, "Game"), project = Path.Combine(dir, "converted");
        Directory.CreateDirectory(port); Directory.CreateDirectory(Path.Combine(game, "Assets")); Directory.CreateDirectory(project);
        File.WriteAllText(Path.Combine(port, "shader-map.json"), """{ "shaders": { "Game/Grass": "Kettle/Grass" } }""");
        Directory.CreateDirectory(Path.Combine(port, "shaders", "details"));
        File.WriteAllText(Path.Combine(port, "shaders", "details", "Roads.hlsli"), "// roads");
        Directory.CreateDirectory(Path.Combine(project, "shaders", "details"));
        File.WriteAllText(Path.Combine(project, "shaders", "details", "Roads.hlsli"), "// old");
        File.WriteAllText(Path.Combine(project, "shaders", "details", "Own.hlsli"), "// the project's own");
        File.WriteAllText(Path.Combine(port, "port.json"), $$"""
            { "name": "Game", "source": ["$KETTLE_PORT_CHECK_NONE", "nowhere", {{System.Text.Json.JsonSerializer.Serialize(game)}}],
              "drop": ["Assets/Old/"], "shaderMap": "shader-map.json", "shaders": "shaders",
              "project": { "scatter": { "type": "Props", "instances": "items" }, "icons": { "Props": "tree" } } }
            """);
        var plan = PortPlan.Load(port);
        Expect.Equal("Game", plan.Name, "its name");
        Expect.Equal(Path.GetFullPath(game), plan.FindSource(Paths.Engine), "the first source that is a Unity project (an unset variable and a missing folder skipped)");
        File.WriteAllText(Path.Combine(project, Kettle.Project.FileName), """{"kettle": "project", "version": 2, "name": "Game", "scenes": ["scenes/a.scene.json"], "icons": {"Old": "x"}}""");
        plan.Install(project);
        var p = Kettle.Project.Load(project);
        Expect.That(p.Name == "Game" && p.Scenes.Count == 1, "the converter's settings stay");
        Expect.That(p.Scatter is { Type: "Props", Instances: "items", Kinds: "kinds", Rebuild: "Rebuild", Colliders: null }, $"the port's prop field, the names it doesn't give by default: {p.Scatter}");
        Expect.That(p.Icons.Count == 1 && p.Icons["Props"] == "tree", "a setting the port gives replaces the converter's");
        Expect.Equal(File.ReadAllText(Path.Combine(port, "shader-map.json")), File.ReadAllText(Path.Combine(project, PortPlan.ShaderMapFile)), "the shader map is copied to the project's root");
        Expect.Equal("// roads", File.ReadAllText(Path.Combine(project, "shaders", "details", "Roads.hlsli")), "the port's shader pieces go into the project's shaders/, replacing one of the same path");
        Expect.That(File.Exists(Path.Combine(project, "shaders", "details", "Own.hlsli")), "and the project's others stay");
        Expect.That(PortPlan.Load(null).ShaderMap == null && PortPlan.Load(Path.Combine(dir, "none")).Name == null, "no port folder: an empty plan");

        File.WriteAllText(Path.Combine(port, "port.json"), """{ "shaderMap": "missing.json" }""");
        Expect.Throws<FileNotFoundException>(() => PortPlan.Load(port), "a shader map it names must be there");
        File.WriteAllText(Path.Combine(port, "port.json"), """{ "shaders": "missing" }""");
        Expect.Throws<DirectoryNotFoundException>(() => PortPlan.Load(port), "and so must a shaders folder");

        var bards = PortPlan.Load(Paths.Of("ports/bards"));
        Expect.That(bards.Name == "Bards" && bards.Drop.Count > 0 && bards.Replacements.Count > 0 && bards.ShaderMap != null, $"Bards' port reads: {bards.Name}, {bards.Drop.Count} dropped, {bards.Replacements.Count} replacements");
        Note.Add($"Bards' port: {bards.Replacements.Count} replacements, sources {string.Join(", ", bards.Sources)}");
    }
}
