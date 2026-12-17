using System;
using System.Collections.Generic;
using Kettle;
using Kettle.Compat;

namespace UnityEngine.SceneManagement
{
    public enum LoadSceneMode { Single, Additive }
    public enum LocalPhysicsMode { None, Physics2D, Physics3D }
    public enum UnloadSceneOptions { None, UnloadAllEmbeddedSceneObjects }
    public struct LoadSceneParameters
    {
        public LoadSceneMode loadSceneMode; public LocalPhysicsMode localPhysicsMode;
        public LoadSceneParameters(LoadSceneMode mode) { loadSceneMode = mode; localPhysicsMode = LocalPhysicsMode.None; }
        public LoadSceneParameters(LoadSceneMode mode, LocalPhysicsMode physicsMode) { loadSceneMode = mode; localPhysicsMode = physicsMode; }
    }
    public struct CreateSceneParameters { public LocalPhysicsMode localPhysicsMode; public CreateSceneParameters(LocalPhysicsMode m) { localPhysicsMode = m; } }

    public struct Scene : IEquatable<Scene>
    {
        internal SceneRegistry.SceneData data;
        internal Scene(SceneRegistry.SceneData d) { data = d; }
        public int handle => data?.Handle ?? 0;
        public string name { get => data?.Name; set { if (data != null) data.Name = value; } }
        public string path => data?.Path ?? "";
        public int buildIndex => data?.BuildIndex ?? -1;
        public bool isLoaded => data != null && data.IsLoaded;
        public bool isDirty => data != null && data.IsDirty;
        public bool isSubScene { get; set; }
        public int rootCount => data?.Roots.Count ?? 0;
        public bool IsValid() => data != null && data.IsLoaded;
        public GameObject[] GetRootGameObjects() => data?.Roots.ToArray() ?? Array.Empty<GameObject>();
        public void GetRootGameObjects(List<GameObject> roots) { roots.Clear(); if (data != null) roots.AddRange(data.Roots); }
        public bool Equals(Scene o) => data == o.data;
        public override bool Equals(object o) => o is Scene s && Equals(s);
        public override int GetHashCode() => handle;
        public static bool operator ==(Scene a, Scene b) => a.data == b.data;
        public static bool operator !=(Scene a, Scene b) => a.data != b.data;
    }

    public static class SceneManager
    {
        /// <summary>Loads a scene file into the given (new) scene: set by the YAML scene loader. Returns the roots it created (inactive until activated).</summary>
        public static Func<string, SceneRegistry.SceneData, List<GameObject>> Loader;
        /// <summary>Build settings scene list (paths relative to the project, e.g. "Assets/Overworld.unity").</summary>
        public static List<string> BuildScenes = new List<string>();

        public static event Action<Scene, LoadSceneMode> sceneLoaded;
        public static event Action<Scene> sceneUnloaded;
        public static event Action<Scene, Scene> activeSceneChanged;

        sealed class Pending { public string path; public LoadSceneMode mode; public AsyncOperation op; }
        static readonly List<Pending> pending = new List<Pending>();

        public static int sceneCount => SceneRegistry.Loaded.FindAll(s => s != SceneRegistry.DontDestroy).Count;
        public static int sceneCountInBuildSettings => BuildScenes.Count;
        public static int loadedSceneCount => sceneCount;
        public static Scene GetActiveScene() => new Scene(SceneRegistry.Active);
        public static bool SetActiveScene(Scene scene)
        {
            if (scene.data == null || !scene.data.IsLoaded) return false;
            var old = SceneRegistry.Active;
            SceneRegistry.Active = scene.data;
            if (old != scene.data) activeSceneChanged?.Invoke(new Scene(old), scene);
            return true;
        }
        public static Scene GetSceneAt(int index) => new Scene(SceneRegistry.Loaded.FindAll(s => s != SceneRegistry.DontDestroy)[index]);
        public static Scene GetSceneByName(string name) => new Scene(SceneRegistry.Loaded.Find(s => s.Name == name));
        public static Scene GetSceneByPath(string path) => new Scene(SceneRegistry.Loaded.Find(s => s.Path == path));
        public static Scene GetSceneByBuildIndex(int i) => new Scene(SceneRegistry.Loaded.Find(s => s.BuildIndex == i));
        public static Scene CreateScene(string name) => new Scene(SceneRegistry.NewScene(name, ""));
        public static Scene CreateScene(string name, CreateSceneParameters p) => CreateScene(name);
        public static void MoveGameObjectToScene(GameObject go, Scene scene) { if (scene.data != null) SceneRegistry.Move(go, scene.data); }

        public static string ResolvePath(string nameOrPath)
        {
            if (nameOrPath.EndsWith(".unity")) return nameOrPath;
            foreach (var p in BuildScenes)
                if (System.IO.Path.GetFileNameWithoutExtension(p) == nameOrPath || p == nameOrPath + ".unity") return p;
            return "Assets/" + nameOrPath + ".unity";
        }

        public static void LoadScene(string sceneName) => LoadScene(sceneName, LoadSceneMode.Single);
        public static void LoadScene(int index) => LoadScene(BuildScenes[index], LoadSceneMode.Single);
        public static void LoadScene(int index, LoadSceneMode mode) => LoadScene(BuildScenes[index], mode);
        public static Scene LoadScene(string sceneName, LoadSceneParameters p) { LoadScene(sceneName, p.loadSceneMode); return default; }
        public static void LoadScene(string sceneName, LoadSceneMode mode) => pending.Add(new Pending { path = ResolvePath(sceneName), mode = mode });
        public static AsyncOperation LoadSceneAsync(string sceneName) => LoadSceneAsync(sceneName, LoadSceneMode.Single);
        public static AsyncOperation LoadSceneAsync(int index) => LoadSceneAsync(BuildScenes[index], LoadSceneMode.Single);
        public static AsyncOperation LoadSceneAsync(int index, LoadSceneMode mode) => LoadSceneAsync(BuildScenes[index], mode);
        public static AsyncOperation LoadSceneAsync(string sceneName, LoadSceneParameters p) => LoadSceneAsync(sceneName, p.loadSceneMode);
        public static AsyncOperation LoadSceneAsync(string sceneName, LoadSceneMode mode)
        {
            var op = new AsyncOperation();
            pending.Add(new Pending { path = ResolvePath(sceneName), mode = mode, op = op });
            return op;
        }
        public static AsyncOperation UnloadSceneAsync(Scene scene) { var op = new AsyncOperation(); Unload(scene.data); op.Complete(); return op; }
        public static AsyncOperation UnloadSceneAsync(string name) => UnloadSceneAsync(GetSceneByName(name));
        public static AsyncOperation UnloadSceneAsync(int index) => UnloadSceneAsync(GetSceneByBuildIndex(index));
        public static AsyncOperation UnloadSceneAsync(Scene scene, UnloadSceneOptions o) => UnloadSceneAsync(scene);

        /// <summary>Called by the player loop at the start of a frame.</summary>
        public static void ProcessPendingLoads()
        {
            while (pending.Count > 0)
            {
                var p = pending[0];
                pending.RemoveAt(0);
                LoadNow(p.path, p.mode);
                p.op?.Complete();
            }
        }

        public static Scene LoadNow(string path, LoadSceneMode mode)
        {
            if (mode == LoadSceneMode.Single)
                foreach (var s in SceneRegistry.Loaded.ToArray())
                    if (s != SceneRegistry.DontDestroy) Unload(s);
            var data = SceneRegistry.NewScene(System.IO.Path.GetFileNameWithoutExtension(path), path);
            data.BuildIndex = BuildScenes.IndexOf(path);
            if (mode == LoadSceneMode.Single || SceneRegistry.Active == null || !SceneRegistry.Active.IsLoaded) SceneRegistry.Active = data;
            var t0 = System.Diagnostics.Stopwatch.StartNew();
            List<GameObject> roots = null;
            var prevLoading = SceneRegistry.LoadingScene;
            SceneRegistry.LoadingScene = data;
            try
            {
                if (Loader == null) Log.Error("No scene loader installed");
                else roots = Loader(path, data);
            }
            catch (Exception e) { Log.Exception(e, "Loading scene " + path); }
            finally { SceneRegistry.LoadingScene = prevLoading; }
            Log.Info($"Scene {path}: {data.Roots.Count} roots, loaded in {t0.ElapsedMilliseconds} ms");
            Time.levelLoadTime = Time.timeD;
            Lifecycle.ActivateHierarchies(data.Roots.ToArray());
            sceneLoaded?.Invoke(new Scene(data), mode);
            return new Scene(data);
        }

        static void Unload(SceneRegistry.SceneData s)
        {
            if (s == null || !s.IsLoaded) return;
            foreach (var r in s.Roots.ToArray()) if (r) r.DestroyNow();
            s.IsLoaded = false;
            SceneRegistry.Loaded.Remove(s);
            if (SceneRegistry.Active == s) SceneRegistry.Active = SceneRegistry.Loaded.Find(x => x != SceneRegistry.DontDestroy);
            sceneUnloaded?.Invoke(new Scene(s));
        }
    }
}
