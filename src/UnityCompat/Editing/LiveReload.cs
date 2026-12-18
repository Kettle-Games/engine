using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.Diagnostics;
using System.IO;
using System.Reflection;
using Kettle.Assets;
using Kettle.Compat.Loading;
using UnityEngine;
using Object = UnityEngine.Object;

namespace Kettle.Compat.Editing
{
    /// <summary>Watches the project's Assets folder and the edit layer; when a loaded asset's file changes on disk, its
    /// values are read again into the objects already in memory (so every reference sees the change), then OnValidate
    /// runs, as in Unity's editor. ScriptableObjects (.asset) reload; other files are reported.</summary>
    public static class LiveReload
    {
        static readonly ConcurrentQueue<string> changed = new ConcurrentQueue<string>();
        static readonly Dictionary<string, long> pending = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);
        static readonly List<string> ready = new List<string>();
        static readonly List<FileSystemWatcher> watchers = new List<FileSystemWatcher>();
        static readonly HashSet<string> reported = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        static readonly Stopwatch clock = Stopwatch.StartNew();
        const long SettleMs = 250;   // editors write a file in several steps
        public static int Reloads { get; private set; }
        static readonly Dictionary<string, long> ownWrites = new Dictionary<string, long>(StringComparer.OrdinalIgnoreCase);

        /// <summary>The editor is about to write this file itself: the change it causes isn't reloaded (the objects already hold it).</summary>
        public static void OwnWrite(string assetPath) { lock (ownWrites) ownWrites[assetPath] = clock.ElapsedMilliseconds; }

        public static void Start()
        {
            var db = AssetLoader.Db;
            if (db == null) return;
            Watch(Path.Combine(db.ProjectRoot, "Assets"), db.ProjectRoot);
            if (db.EditRoot != null) { Directory.CreateDirectory(Path.Combine(db.EditRoot, "Assets")); Watch(Path.Combine(db.EditRoot, "Assets"), db.EditRoot); }
            PlayerLoop.EarlyUpdate += Tick;
            Log.Info($"live reload: watching {Path.Combine(db.ProjectRoot, "Assets")}{(db.EditRoot != null ? " and the edit layer " + db.EditRoot : "")}");
        }

        static void Watch(string folder, string root)
        {
            if (!Directory.Exists(folder)) return;
            var w = new FileSystemWatcher(folder)
            {
                IncludeSubdirectories = true,
                NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size,
                InternalBufferSize = 64 * 1024,
            };
            FileSystemEventHandler on = (_, e) => Enqueue(root, e.FullPath);
            w.Changed += on; w.Created += on;
            w.Renamed += (_, e) => Enqueue(root, e.FullPath);
            w.EnableRaisingEvents = true;
            watchers.Add(w);
        }

        static void Enqueue(string root, string full)
        {
            if (full.EndsWith(".meta", StringComparison.OrdinalIgnoreCase) || full.EndsWith("~", StringComparison.Ordinal)) return;
            bool editLayer = AssetLoader.Db?.EditRoot is string er && string.Equals(Path.GetFullPath(root), Path.GetFullPath(er), StringComparison.OrdinalIgnoreCase);
            changed.Enqueue((editLayer ? "*" : "") + Path.GetRelativePath(root, full).Replace('\\', '/'));
        }

        /// <summary>Main thread, once a frame: reloads files that have settled.</summary>
        public static void Tick()
        {
            if (changed.IsEmpty && pending.Count == 0) return;
            long now = clock.ElapsedMilliseconds;
            while (changed.TryDequeue(out var p))
            {
                // a file put into the edit layer from outside now wins over the project's (as saved ones do)
                if (p[0] == '*') { p = p.Substring(1); AssetLoader.Db?.MarkEdited(p); }
                pending[p] = now;
            }
            ready.Clear();
            foreach (var kv in pending) if (now - kv.Value >= SettleMs) ready.Add(kv.Key);
            foreach (var p in ready)
            {
                pending.Remove(p);
                bool own;
                lock (ownWrites) own = ownWrites.TryGetValue(p, out long at) && now - at < 3000;
                if (!own) { lastTarget = null; EditCommands.ForgetFileValues(); int n = Reload(p); Recorded(p, n); }
            }
        }

        static Object lastTarget;

        /// <summary>Every file that changed on disk goes into the change feed (who: "git" right after a pull, a checkout or
        /// a merge in the project's repository, else "disk"), with what it reloaded.</summary>
        static void Recorded(string assetPath, int n)
        {
            string name = Path.GetFileName(assetPath);
            bool scene = assetPath.EndsWith(".unity", StringComparison.OrdinalIgnoreCase);
            string label = scene && UnityEngine.SceneManagement.SceneManager.GetActiveScene().path == assetPath ? name + " changed on disk (reload the scene to see it)"
                : n > 0 ? name + " changed on disk, reloaded" : name + " changed on disk";
            try { EditCommands.Record("file", ChangedBy(), label, assetPath, lastTarget); }
            catch (Exception e) { Log.Exception(e, "live reload: feed"); }
        }

        /// <summary>"git" when the project's repository just moved (HEAD, ORIG_HEAD or FETCH_HEAD written in the last 20 s).</summary>
        static string ChangedBy()
        {
            var root = AssetLoader.Db?.ProjectRoot;
            if (root == null) return "disk";
            var git = Path.Combine(root, ".git");
            if (!Directory.Exists(git)) return "disk";
            var now = DateTime.UtcNow;
            foreach (var f in new[] { "HEAD", "ORIG_HEAD", "FETCH_HEAD" })
            {
                var p = Path.Combine(git, f);
                if (File.Exists(p) && (now - File.GetLastWriteTimeUtc(p)).TotalSeconds < 20) return "git";
            }
            return "disk";
        }

        /// <summary>Reads `assetPath` again (from the edit layer when it has a copy) into the loaded objects of that file.</summary>
        public static int Reload(string assetPath)
        {
            var db = AssetLoader.Db;
            if (db == null || !db.TryGetGuid(assetPath, out var guid)) return 0;
            // a change in the project to a file the edit layer overrides doesn't show (the copy wins)
            string ext = Path.GetExtension(assetPath).ToLowerInvariant();
            switch (ext)
            {
                case ".asset": break;
                case ".mat": return ReloadMaterial(assetPath, guid);
                case ".png": case ".jpg": case ".jpeg": case ".tga": case ".bmp": return ReloadTexture(assetPath, guid);
                case ".shader": return Done(assetPath, Importers.ShaderImporter.Reload(assetPath), "shader");
                case ".hlsl": case ".cginc": case ".hlslinc": return Done(assetPath, Importers.ShaderImporter.Reload(null), "shader");
                case ".unity":
                    if (UnityEngine.SceneManagement.SceneManager.GetActiveScene().path == assetPath)
                        Log.Info($"live reload: {assetPath} changed on disk; File > Reload scene loads it again (the running scene keeps its state until then)");
                    return 0;
                default:
                    if (reported.Add(assetPath)) Log.NotYet($"live reload of {ext} files ({assetPath} changed)");
                    return 0;
            }
            AssetLoader.ForgetYaml(assetPath);
            int n = 0;
            try
            {
                var file = AssetLoader.Yaml(assetPath);
                foreach (var doc in file.Documents)
                {
                    if (!AssetLoader.TryGetCached(guid, doc.FileId, out var o) || o is not ScriptableObject so) continue;
                    Object Resolve(ObjectRef x, Type t) => x.IsLocal ? AssetLoader.Load(guid, x.FileId, t) : AssetLoader.Load(x, t);
                    YamlValues.ApplyMapping(so, doc.Root, Resolve);
                    lastTarget ??= so;
                    AssetLoader.AfterFill?.Invoke(so);
                    CallOnValidate(so);
                    n++;
                }
            }
            catch (Exception e) { Log.Exception(e, "live reload " + assetPath); }
            if (n > 0) { Reloads++; Log.Info($"live reload: {assetPath} ({n} object{(n == 1 ? "" : "s")}{(db.IsEdited(assetPath) ? ", from the edit layer" : "")})"); }
            return n;
        }

        static int Done(string assetPath, int n, string what)
        {
            if (n > 0) { Reloads++; Log.Info($"live reload: {assetPath} ({n} {what}{(n == 1 ? "" : "s")})"); }
            return n;
        }

        static int ReloadMaterial(string assetPath, string guid)
        {
            AssetLoader.ForgetYaml(assetPath);
            int n = 0;
            try
            {
                foreach (var doc in AssetLoader.Yaml(assetPath).Documents)
                    if (AssetLoader.TryGetCached(guid, doc.FileId, out var o) && o is Material m)
                    { Importers.MaterialImporter.Read(doc, guid, assetPath, m); n++; }
            }
            catch (Exception e) { Log.Exception(e, "live reload " + assetPath); }
            return Done(assetPath, n, "material");
        }

        static int ReloadTexture(string assetPath, string guid)
        {
            if (!AssetLoader.TryGetCached(guid, Importers.TextureImporter.TextureFileId, out var o) || o is not Texture2D tex) return 0;
            var db = AssetLoader.Db;
            var fresh = Importers.TextureImporter.Load(null, assetPath, db.GetFullPath(guid), db.GetImporter(guid));
            if (fresh == null) return 0;
            tex.TakePixels(fresh);
            return Done(assetPath, 1, "texture");
        }

        internal static void CallOnValidate(Object o)
        {
            MethodInfo mi = o is ScriptableObject ? ScriptMessages.ForScriptable(o.GetType()).OnValidate
                : o is MonoBehaviour ? ScriptMessages.For(o.GetType()).OnValidate : null;
            if (mi == null) return;
            try { mi.Invoke(o, null); }
            catch (TargetInvocationException e) { Log.Exception(e.InnerException, o.GetType().Name + ".OnValidate"); }
        }

        public static void Stop()
        {
            foreach (var w in watchers) w.Dispose();
            watchers.Clear();
            PlayerLoop.EarlyUpdate -= Tick;
        }
    }
}
