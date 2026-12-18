using System;
using System.Collections.Generic;
using Kettle.Compat.Loading;

namespace UnityEngine
{
    /// <summary>Resources.Load over every Assets/**/Resources folder (and packages'), by path without extension.</summary>
    public static class Resources
    {
        static Dictionary<string, List<string>> index;

        static void Build()
        {
            index = new Dictionary<string, List<string>>(StringComparer.OrdinalIgnoreCase);
            foreach (var p in AssetLoader.Db.AssetPaths)
            {
                int i = p.IndexOf("/Resources/", StringComparison.Ordinal);
                if (i < 0 || p.EndsWith(".meta")) continue;
                string rel = p.Substring(i + 11);
                int dot = rel.LastIndexOf('.');
                if (dot > rel.LastIndexOf('/')) rel = rel.Substring(0, dot);
                if (!index.TryGetValue(rel, out var l)) index[rel] = l = new List<string>();
                l.Add(p);
            }
        }

        public static Object Load(string path) => Load(path, typeof(Object));
        public static T Load<T>(string path) where T : Object => (T)Load(path, typeof(T));
        public static Object Load(string path, Type systemTypeInstance)
        {
            if (index == null) Build();
            if (!index.TryGetValue(path, out var paths)) return null;
            foreach (var p in paths)
            {
                if (System.IO.Directory.Exists(System.IO.Path.Combine(AssetLoader.ProjectRoot, p))) continue;
                var o = AssetLoader.LoadMain(p, systemTypeInstance);
                if (o != null && systemTypeInstance.IsInstanceOfType(o)) return o;
                if (o is GameObject g && typeof(Component).IsAssignableFrom(systemTypeInstance)) return g.GetComponent(systemTypeInstance);
            }
            return null;
        }
        public static T[] LoadAll<T>(string path) where T : Object
        {
            if (index == null) Build();
            var list = new List<T>();
            string prefix = path.Length == 0 ? "" : path.TrimEnd('/') + "/";
            foreach (var kv in index)
                if (kv.Key.StartsWith(prefix, StringComparison.OrdinalIgnoreCase) || kv.Key.Equals(path, StringComparison.OrdinalIgnoreCase))
                    foreach (var p in kv.Value) if (AssetLoader.LoadMain(p, typeof(T)) is T t) list.Add(t);
            return list.ToArray();
        }
        public static Object[] LoadAll(string path) => LoadAll<Object>(path);
        public static ResourceRequest LoadAsync(string path) => LoadAsync(path, typeof(Object));
        public static ResourceRequest LoadAsync<T>(string path) where T : Object => LoadAsync(path, typeof(T));
        public static ResourceRequest LoadAsync(string path, Type t) { var r = new ResourceRequest { asset = Load(path, t) }; r.Complete(); return r; }
        public static T GetBuiltinResource<T>(string path) where T : Object
        {
            // the primitive meshes ("Cube.fbx" etc.)
            if (typeof(T).IsAssignableFrom(typeof(Mesh)))
            {
                string n = System.IO.Path.GetFileNameWithoutExtension(path ?? "");
                bool fbx = (path ?? "").EndsWith(".fbx", StringComparison.OrdinalIgnoreCase);
                if (fbx && n.Equals("Sphere", StringComparison.OrdinalIgnoreCase)) return Kettle.Compat.PrimitiveMeshes.FbxSphere as T;
                if (fbx && n.Equals("Capsule", StringComparison.OrdinalIgnoreCase)) return Kettle.Compat.PrimitiveMeshes.FbxCapsule as T;
                if (Enum.TryParse<PrimitiveType>(n, true, out var p)) return Kettle.Compat.PrimitiveMeshes.Get(p) as T;
            }
            Kettle.Log.NotYet("Resources.GetBuiltinResource " + path);
            return null;
        }
        public static void UnloadAsset(Object assetToUnload) { }
        public static AsyncOperation UnloadUnusedAssets() { var op = new AsyncOperation(); op.Complete(); return op; }
        public static T[] FindObjectsOfTypeAll<T>() where T : Object => Kettle.Compat.ObjectRegistry.FindAll<T>(true, FindObjectsSortMode.None);
    }

    public class ResourceRequest : AsyncOperation { public Object asset { get; internal set; } }
}
