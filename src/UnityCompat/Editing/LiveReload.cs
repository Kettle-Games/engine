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
            changed.Enqueue(Path.GetRelativePath(root, full).Replace('\\', '/'));
        }

        /// <summary>Main thread, once a frame: reloads files that have settled.</summary>
        public static void Tick()
        {
            if (changed.IsEmpty && pending.Count == 0) return;
            long now = clock.ElapsedMilliseconds;
            while (changed.TryDequeue(out var p)) pending[p] = now;
            ready.Clear();
            foreach (var kv in pending) if (now - kv.Value >= SettleMs) ready.Add(kv.Key);
            foreach (var p in ready)
            {
                pending.Remove(p);
                bool own;
                lock (ownWrites) own = ownWrites.TryGetValue(p, out long at) && now - at < 3000;
                if (!own) Reload(p);
            }
        }

        /// <summary>Reads `assetPath` again (from the edit layer when it has a copy) into the loaded objects of that file.</summary>
        public static int Reload(string assetPath)
        {
            var db = AssetLoader.Db;
            if (db == null || !db.TryGetGuid(assetPath, out var guid)) return 0;
            // a change in the project to a file the edit layer overrides doesn't show (the copy wins)
            string ext = Path.GetExtension(assetPath).ToLowerInvariant();
            if (ext != ".asset")
            {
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
                    AssetLoader.AfterFill?.Invoke(so);
                    CallOnValidate(so);
                    n++;
                }
            }
            catch (Exception e) { Log.Exception(e, "live reload " + assetPath); }
            if (n > 0) { Reloads++; Log.Info($"live reload: {assetPath} ({n} object{(n == 1 ? "" : "s")}{(db.IsEdited(assetPath) ? ", from the edit layer" : "")})"); }
            return n;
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
