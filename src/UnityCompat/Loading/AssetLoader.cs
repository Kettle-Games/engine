using System;
using System.Collections.Generic;
using System.IO;
using Kettle.Assets;
using Kettle.Serialization;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Kettle.Compat.Loading
{
    public sealed class PrefabTemplate
    {
        public string Guid, AssetPath;
        public FileLoader Loader;
        public GameObject Root;
    }

    /// <summary>Loads assets by reference (guid + fileID) from the Unity project, once, with a cache.
    /// Importers per extension are pluggable: areas (graphics, audio, input...) register theirs.</summary>
    public static class AssetLoader
    {
        public static AssetDatabase Db;
        public static string ProjectRoot;
        /// <summary>Importers by lower-case extension: (asset path, guid, fileID, expected type) → object (or null).</summary>
        public static readonly Dictionary<string, Func<AssetRequest, Object>> Importers = new Dictionary<string, Func<AssetRequest, Object>>();
        /// <summary>Built-in Unity resources (meshes, materials) by fileID: filled by the graphics wiring.</summary>
        public static Func<string, long, Type, Object> BuiltinResolver;
        /// <summary>Called for every object the loaders create, after its serialized fields are written and before
        /// Awake (areas fix up derived state, e.g. the UI re-places RectTransforms and rebuilds font lookups).</summary>
        public static Action<Object> AfterFill;

        static readonly Dictionary<(string, long), Object> cache = new Dictionary<(string, long), Object>();
        static readonly Dictionary<string, PrefabTemplate> prefabs = new Dictionary<string, PrefabTemplate>();
        static readonly Dictionary<string, UnityYamlFile> yamlFiles = new Dictionary<string, UnityYamlFile>();
        static readonly HashSet<(string, long)> loading = new HashSet<(string, long)>();

        public struct AssetRequest
        {
            public string Guid, AssetPath, FullPath;
            public long FileId;
            public Type Expected;
            public YamlNode Importer => Db.GetImporter(Guid);
        }

        public static void Init(string projectRoot)
        {
            ProjectRoot = projectRoot;
            Db = new AssetDatabase(projectRoot, includePackageCache: true);
            Kettle.Formats.KettleFiles.AssetPathOfGuid = Db.GetPath;   // converted files leave references' Unity type out
            Log.Info($"Asset database: {Db.Count} assets in {Db.ScanTime.TotalMilliseconds:F0} ms");
            Importers[".prefab"] = r => LoadPrefabTemplate(r.Guid)?.Root;
            Importers[".asset"] = LoadNativeAsset;
            Importers[".mat"] = LoadNativeAsset;
            Importers[".physicmaterial"] = LoadNativeAsset;
            Importers[".physicsmaterial"] = LoadNativeAsset;
            Importers[".terrainlayer"] = LoadNativeAsset;
            Importers[".json"] = LoadTextAsset;
            Importers[".txt"] = LoadTextAsset;
            Importers[".bytes"] = LoadTextAsset;
            Importers[".csv"] = LoadTextAsset;
            Importers[".mid"] = LoadTextAsset;
        }

        public static void ClearCache() { cache.Clear(); prefabs.Clear(); yamlFiles.Clear(); }

        /// <summary>Drops a parsed YAML file so the next read sees the file on disk (live reload, edit layer saves).</summary>
        public static void ForgetYaml(string assetPath) => yamlFiles.Remove(assetPath);

        /// <summary>The (guid, fileID) an asset object was loaded from (a scan of the cache: for editor commands, not per frame).</summary>
        public static bool TryFindRef(Object o, out string guid, out long fileId)
        {
            foreach (var kv in cache)
                if (ReferenceEquals(kv.Value, o)) { guid = kv.Key.Item1; fileId = kv.Key.Item2; return true; }
            // a built-in resource (a primitive mesh, Default-Material...) saves as Unity's built-in reference
            if (BuiltinReverse != null && BuiltinReverse(o) is (string g, long id)) { guid = g; fileId = id; return true; }
            guid = null; fileId = 0; return false;
        }

        /// <summary>The built-in reference (guid, fileID) of an engine stand-in object, or null (set by BuiltinResources).</summary>
        public static Func<Object, (string, long)?> BuiltinReverse;

        public static UnityYamlFile Yaml(string assetPath)
        {
            if (yamlFiles.TryGetValue(assetPath, out var f)) return f;
            string full = Db != null && Db.TryGetGuid(assetPath, out var g) ? Db.GetFullPath(g) : null;   // package cache paths
            f = UnityYamlFile.Load(full ?? Path.Combine(ProjectRoot, assetPath));
            yamlFiles[assetPath] = f;
            return f;
        }

        /// <summary>Absolute path of an asset path (package assets live in Library/PackageCache/name@hash).</summary>
        public static string FullPathOf(string assetPath) => Db != null && Db.TryGetGuid(assetPath, out var g) ? Db.GetFullPath(g) : Path.Combine(ProjectRoot, assetPath);

        public static Object Load(ObjectRef r, Type expected)
        {
            if (r.IsNull) return null;
            if (r.IsBuiltin)
            {
                var b = BuiltinResolver?.Invoke(r.Guid, r.FileId, expected);
                if (b == null) Log.NotYet($"built-in resource {r.FileId}");
                return b;
            }
            return Load(r.Guid, r.FileId, expected);
        }

        public static Object Load(string guid, long fileId, Type expected)
        {
            if (guid == null) return null;
            if (cache.TryGetValue((guid, fileId), out var o)) return o;
            var path = Db.GetPath(guid);
            if (path == null) { Log.NotYet($"asset guid {guid}"); return null; }
            if (!loading.Add((guid, fileId))) return null;   // cycle
            try
            {
                string ext = Path.GetExtension(path).ToLowerInvariant();
                var req = new AssetRequest { Guid = guid, AssetPath = path, FullPath = Db.GetFullPath(guid) ?? Path.Combine(ProjectRoot, path), FileId = fileId, Expected = expected ?? typeof(Object) };
                if (!Importers.TryGetValue(ext, out var imp)) { Log.NotYet($"importer for {ext} ({path})"); o = null; }
                else o = imp(req);
            }
            catch (Exception e) { Log.Exception(e, "loading " + path); o = null; }
            finally { loading.Remove((guid, fileId)); }
            if (o != null && fileId != 0) { if (string.IsNullOrEmpty(o.name)) o.name = Path.GetFileNameWithoutExtension(path); }
            cache[(guid, fileId)] = o;
            return o;
        }

        /// <summary>Lets an importer register sub-assets it produced (e.g. all sprites of a texture) under their fileIDs.</summary>
        public static void Register(string guid, long fileId, Object o) => cache[(guid, fileId)] = o;
        /// <summary>The loaded assets of a type (the editor's asset list).</summary>
        public static void LoadedAssets<T>(List<T> dst) where T : Object { foreach (var o in cache.Values) if (o is T t && t) dst.Add(t); }
        public static bool TryGetCached(string guid, long fileId, out Object o) => cache.TryGetValue((guid, fileId), out o);

        /// <summary>The main asset at a path (Resources.Load, AssetDatabase-style lookups).</summary>
        public static Object LoadMain(string assetPath, Type expected)
        {
            if (!Db.TryGetGuid(assetPath, out var guid)) return null;
            string ext = Path.GetExtension(assetPath).ToLowerInvariant();
            long fileId = MainFileId(guid, assetPath, ext, expected);
            return Load(guid, fileId, expected);
        }

        static long MainFileId(string guid, string assetPath, string ext, Type expected)
        {
            switch (ext)
            {
                case ".prefab": return LoadPrefabTemplate(guid) is PrefabTemplate t ? FindFileId(t.Loader, t.Root) : 0;
                case ".mat": case ".asset": case ".physicmaterial": case ".terrainlayer":
                    var main = Db.GetImporter(guid)?["mainObjectFileID"]?.ToLong(0) ?? 0;
                    if (main != 0) return main;
                    var y = Yaml(assetPath);
                    return y.Documents.Count > 0 ? y.Documents[0].FileId : 0;
                case ".png": case ".jpg": case ".tga": case ".psd":
                    return expected == typeof(Sprite) ? 21300000 : 2800000;
                case ".shader": return 4800000;
                case ".wav": case ".ogg": case ".mp3": case ".aiff": return 8300000;
                case ".ttf": case ".otf": return 12800000;
                default: return 4900000;   // TextAsset & friends
            }
        }
        static long FindFileId(FileLoader l, Object o) { foreach (var kv in l.Objects) if (kv.Value == o) return kv.Key; return 0; }

        public static PrefabTemplate LoadPrefabTemplate(string guid)
        {
            if (guid == null) return null;
            if (prefabs.TryGetValue(guid, out var t)) return t;
            var path = Db.GetPath(guid);
            if (path == null || !path.EndsWith(".prefab", StringComparison.OrdinalIgnoreCase)) return null;
            prefabs[guid] = null;   // cycle guard
            var loader = new FileLoader(path, Yaml(path), asPrefab: true);
            loader.Load();
            t = new PrefabTemplate { Guid = guid, AssetPath = path, Loader = loader, Root = loader.PrefabRoot };
            if (t.Root != null) t.Root.name = Path.GetFileNameWithoutExtension(path);
            prefabs[guid] = t;
            foreach (var kv in loader.Objects) cache[(guid, kv.Key)] = kv.Value;
            return t;
        }

        /// <summary>.asset / .mat / .physicMaterial: YAML documents. ScriptableObjects (114) are created and filled here;
        /// other classes go through <see cref="NativeAssetFactories"/> (Material, TerrainLayer, PhysicsMaterial...).</summary>
        public static readonly Dictionary<int, Func<UnityYamlDocument, AssetRequest, Object>> NativeAssetFactories = new Dictionary<int, Func<UnityYamlDocument, AssetRequest, Object>>();

        static Object LoadNativeAsset(AssetRequest r)
        {
            var bytes = File.ReadAllBytes(r.FullPath);
            if (!Kettle.Formats.KettleFiles.IsDocumentFile(bytes))
            {
                var bin = BinaryAssetReader?.Invoke(r);
                if (bin == null) Log.NotYet($"binary asset {r.AssetPath}");
                return bin;
            }
            var file = Yaml(r.AssetPath);
            UnityYamlDocument doc = r.FileId != 0 ? (file.TryGetDocument(r.FileId, out var d) ? d : null) : file.Documents.Count > 0 ? file.Documents[0] : null;
            if (doc == null) return null;
            if (doc.ClassId == 114)
            {
                var script = ObjectRef.Parse(doc.Root["m_Script"]);
                var type = ScriptTypes.Resolve(script.Guid);
                if (type == null || !typeof(ScriptableObject).IsAssignableFrom(type))
                {
                    Log.NotYet($"ScriptableObject script {Db.GetPath(script.Guid) ?? script.Guid} ({r.AssetPath})");
                    return null;
                }
                var so = (ScriptableObject)ComponentFactory.Create(type);
                so.name = doc.Root.GetString("m_Name", Path.GetFileNameWithoutExtension(r.AssetPath));
                cache[(r.Guid, doc.FileId)] = so;    // before filling: self references and cycles
                Object Resolve(ObjectRef x, Type t) => x.IsLocal ? Load(r.Guid, x.FileId, t) : Load(x, t);
                YamlValues.ApplyMapping(so, doc.Root, Resolve);
                AfterFill?.Invoke(so);
                ObjectRegistry.Register(so);
                ScriptableObjectLifecycle.Created(so);
                return so;
            }
            if (NativeAssetFactories.TryGetValue(doc.ClassId, out var f)) return f(doc, r);
            Log.NotYet($"native asset class {doc.TypeName} ({doc.ClassId}) in {r.AssetPath}");
            return null;
        }

        /// <summary>Binary-serialized assets (e.g. the generated TerrainData): set by whoever can read them.</summary>
        public static Func<AssetRequest, Object> BinaryAssetReader;

        static Object LoadTextAsset(AssetRequest r)
        {
            var ta = new TextAsset(File.ReadAllBytes(r.FullPath)) { name = Path.GetFileNameWithoutExtension(r.AssetPath) };
            return ta;
        }
    }
}
