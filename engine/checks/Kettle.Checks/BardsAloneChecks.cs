using System.Reflection;
using Kettle.Pipeline;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Bards' Overworld opened by itself (as the editor's Play does, without the menu): no NetworkManager is
/// loaded, so NetworkManager.Singleton is null as in Unity, and Bards' OfflinePlayerSpawner puts a player in.</summary>
static class BardsAloneChecks
{
    [Check("bards-overworld-alone", Order = 50, Slow = true)]
    static void OverworldAlone()
    {
        string root = Path.Combine(Path.GetTempPath(), "kettle-checks", "bards-converted");   // bards-convert's output, kept
        if (!File.Exists(Path.Combine(root, "kettle.project.json")) || !Directory.Exists(Path.Combine(root, "scripts")))
            throw new SkipCheck("no converted Bards (run bards-convert first)");
        var project = Kettle.Project.Load(root);
        Kettle.Render.ShaderMap.Load(root);   // Bards' shader names, before its scenes and scripts use them
        var refs = new[]
        {
            typeof(Behaviour).Assembly, typeof(Shape).Assembly, typeof(Kettle.Physics.Collider).Assembly, typeof(Kettle.Audio.AudioSource).Assembly,
            typeof(InputRecording).Assembly, typeof(Kettle.Platform.PlatformInfo).Assembly, typeof(Kettle.Net.NetworkObject).Assembly, typeof(Kettle.Animation.Animator).Assembly,
            typeof(Kettle.Terrain.Terrain).Assembly, typeof(Kettle.GameUI.Ui).Assembly, typeof(Kettle.GameUI.GameUiModule).Assembly, typeof(Kettle.XR.XrOrigin).Assembly,
        }.Select(a => a.Location);
        using var host = new ScriptHost(project.PathOf(project.Scripts), "Bards.Scripts", refs,
            plugins: project.Plugins == null ? null : project.PathOf(project.Plugins));
        var scripts = host.Load();
        Expect.That(scripts != null, "the converted scripts compile: " + string.Join("; ", host.Errors.Take(5)));

        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        using var physics = Kettle.Physics.PhysicsModule.Register(r, simulate: Kettle.Physics.PhysicsModule.Available, projectRoot: root);
        Kettle.Net.NetModule.Register(r);
        Kettle.Animation.AnimationModule.Register(r);
        Kettle.Terrain.TerrainModule.Register(r, root);
        Kettle.InputSystem.InputActionAsset.LoadAll(root);
        var ui = Kettle.GameUI.GameUiModule.Register(r, GameUiChecks.Text);
        ui.Width = 1280; ui.Height = 720;
        using var audio = Kettle.Audio.AudioModule.Register(r, root, offline: true);
        using var done = r;   // let go first (scenes unloaded, not Current), then audio and physics
        string streaming = Application.streamingAssetsPath;
        Application.streamingAssetsPath = Path.Combine(root, "StreamingAssets");
        try
        {
            r.Types.Register(scripts);
            r.ReadFile = path => File.Exists(Path.Combine(root, path)) ? File.ReadAllBytes(Path.Combine(root, path)) : null;
            r.FindPrefab = path => File.Exists(Path.Combine(root, path)) ? SceneFormat.Load(Path.Combine(root, path)) : null;
            Resources.Loader = r.Resource;
            r.FindScene = name =>
            {
                string path = project.Scenes.FirstOrDefault(p => p == name || Runtime.SceneName(p) == name);
                return path == null ? null : (path, SceneFormat.Load(Path.Combine(root, path)));
            };
            r.Boot(null);
            r.InitializeOnLoad(scripts);
            string overworld = project.Scenes.FirstOrDefault(p => Runtime.SceneName(p) == "Overworld") ?? throw new CheckFailed("the project has an Overworld");
            r.Load(SceneFormat.Load(Path.Combine(root, overworld)), overworld);
            for (int i = 0; i < 60; i++) r.Step();

            Expect.That(Kettle.Net.NetworkManager.Singleton == null, "no NetworkManager is loaded, so NetworkManager.Singleton is null");
            var players = r.Scenes.SelectMany(sc => sc.Entities).Where(e => e.GetComponents<Behaviour>().Any(b => b.GetType().Name == "PlayerController")).ToList();
            Expect.That(players.Count == 1, $"OfflinePlayerSpawner put one player in the Overworld ({players.Count})");
            Note.Add($"the Overworld alone: Singleton null, one player ({players[0].name}) at {players[0].transform.position}");

            // and the menu's NetworkManager, once loaded, is the Singleton until it's gone
            string menuPath = project.StartScene;
            var menu = r.Load(SceneFormat.Load(Path.Combine(root, menuPath)), menuPath);
            r.Step();
            var manager = r.Scenes.SelectMany(sc => sc.Entities).Select(e => e.GetComponent<Kettle.Net.NetworkManagerBehaviour>()).FirstOrDefault(b => b != null);
            Expect.That(manager != null, "the converted menu keeps Unity's NetworkManager (as NetworkManagerBehaviour)");
            Expect.That(Kettle.Net.NetworkManager.Singleton != null, "with the menu's NetworkManager loaded, Singleton is there");
            Object.Destroy(manager.entity);
            r.Step();
            Expect.That(Kettle.Net.NetworkManager.Singleton == null, "destroyed, Singleton is null again");
        }
        finally
        {
            Application.streamingAssetsPath = streaming;
            for (int i = r.Scenes.Count - 1; i >= 0; i--) r.Unload(r.Scenes[i]);
        }
    }
}
