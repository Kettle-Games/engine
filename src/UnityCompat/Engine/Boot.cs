using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using Kettle.Compat.Loading;
using Kettle.Serialization;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace Kettle.Compat
{
    /// <summary>Starts a Unity project on Kettle: asset database, project settings, the game assembly,
    /// RuntimeInitializeOnLoadMethods, the first scene.</summary>
    public static class Boot
    {
        public static void Init(EngineOptions options, string projectRoot, Assembly gameAssembly)
        {
            Engine.Options = options;
            Engine.ProjectRoot = projectRoot.Replace('\\', '/');
            if (gameAssembly != null) TypeCache.GameAssemblies.Add(gameAssembly);
            AssetLoader.Init(projectRoot);
            SceneManager.Loader = LoadSceneFile;
            ReadProjectSettings(projectRoot);
            ReadScriptExecutionOrder();
            Time.fixedDeltaTime = Time.fixedDeltaTime;
            MathCompatHooks.DeltaTime = () => Time.deltaTime;
        }

        static List<GameObject> LoadSceneFile(string path, SceneRegistry.SceneData scene)
        {
            var file = AssetLoader.Yaml(path);
            var loader = new FileLoader(path, file, asPrefab: false);
            scene.Source = loader;
            loader.Load();
            foreach (var r in loader.Roots) SceneRegistry.AddRoot(r, scene);
            SceneSettings?.Invoke(file);
            return loader.Roots;
        }

        /// <summary>Applies a scene's RenderSettings/LightmapSettings documents (set by the graphics wiring).</summary>
        public static Action<UnityYamlFile> SceneSettings;

        static void ReadProjectSettings(string root)
        {
            try
            {
                // each section is optional: a Kettle project (kettle new) has none and keeps the defaults
                var tags = Kettle.Formats.ProjectSettingsFile.Load(root, "TagManager")?.Documents[0].Root;
                var layers = tags?["layers"];
                if (layers != null) for (int i = 0; i < layers.Count && i < 32; i++) LayerMask.Names[i] = layers[i].Value ?? "";
                var build = Kettle.Formats.ProjectSettingsFile.Load(root, "EditorBuildSettings")?.Documents[0].Root["m_Scenes"];
                SceneManager.BuildScenes.Clear();
                if (build != null) for (int i = 0; i < build.Count; i++) if (build[i].GetInt("enabled", 1) != 0) SceneManager.BuildScenes.Add(build[i].GetString("path", ""));
                var player = Kettle.Formats.ProjectSettingsFile.Load(root, "ProjectSettings")?.Documents[0].Root;
                if (player != null)
                {
                    string S(string k) { var v = player.GetString(k, null); return string.IsNullOrWhiteSpace(v) ? null : v; }
                    if (S("productName") is string pn) { Product.Name = pn; Product.FromUnitySettings = true; }
                    Product.Company = S("companyName") ?? Product.Company;
                    Product.Version = S("bundleVersion") ?? Product.Version;
                    // Unity's template id ("com.Unity-Technologies...") is a placeholder, not the game's
                    var id = player["applicationIdentifier"]?["Standalone"]?.Value;
                    if (!string.IsNullOrWhiteSpace(id) && !id.Contains("Unity-Technologies")) Product.Identifier = id;
                }
                var time = Kettle.Formats.ProjectSettingsFile.Load(root, "TimeManager")?.Documents[0].Root;
                if (time != null)
                {
                    Time.fixedDeltaTime = time.GetFloat("Fixed Timestep", 0.02f);
                    Time.maximumDeltaTime = time.GetFloat("Maximum Allowed Timestep", 1f / 3);
                }
                Log.Info($"Project: {(Product.FromUnitySettings ? Product.Name + ", " : "")}{SceneManager.BuildScenes.Count} build scenes, fixed dt {Time.fixedDeltaTime}");
            }
            catch (Exception e) { Log.Exception(e, "reading ProjectSettings"); }
        }

        static void ReadScriptExecutionOrder()
        {
            // MonoImporter.executionOrder in script .meta files (Script Execution Order settings)
            foreach (var p in AssetLoader.Db.AssetPaths)
            {
                if (!p.EndsWith(".cs", StringComparison.Ordinal)) continue;
                if (!AssetLoader.Db.TryGetGuid(p, out var g)) continue;
                var imp = AssetLoader.Db.GetImporter(g);
                int order = imp?["executionOrder"]?.ToInt(0) ?? 0;
                if (order == 0) continue;
                var t = ScriptTypes.Resolve(g);
                if (t != null) ScriptMessages.MetaExecutionOrder[t.FullName] = order;
            }
        }

        /// <summary>Calls [RuntimeInitializeOnLoadMethod] methods of the given load type.</summary>
        public static void RunInitializers(RuntimeInitializeLoadType when)
        {
            foreach (var asm in TypeCache.GameAssemblies)
                foreach (var t in asm.GetTypes())
                    foreach (var m in t.GetMethods(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                    {
                        var a = m.GetCustomAttribute<RuntimeInitializeOnLoadMethodAttribute>();
                        if (a == null || a.loadType != when) continue;
                        try { m.Invoke(null, null); }
                        catch (TargetInvocationException e) { Log.Exception(e.InnerException, $"{t.Name}.{m.Name}"); }
                    }
        }

        /// <summary>The usual start: initializers, then the first scene (or the one given).</summary>
        public static void StartGame(string scene)
        {
            RunInitializers(RuntimeInitializeLoadType.SubsystemRegistration);
            RunInitializers(RuntimeInitializeLoadType.AfterAssembliesLoaded);
            RunInitializers(RuntimeInitializeLoadType.BeforeSplashScreen);
            RunInitializers(RuntimeInitializeLoadType.BeforeSceneLoad);
            string first = scene ?? (SceneManager.BuildScenes.Count > 0 ? SceneManager.BuildScenes[0] : null);
            if (first != null) SceneManager.LoadNow(SceneManager.ResolvePath(first), LoadSceneMode.Single);
            RunInitializers(RuntimeInitializeLoadType.AfterSceneLoad);
        }
    }
}
