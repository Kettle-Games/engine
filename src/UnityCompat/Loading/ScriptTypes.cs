using System;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using UnityEngine;

namespace Kettle.Compat.Loading
{
    /// <summary>Script GUID → C# type: Unity's rule is that a MonoBehaviour/ScriptableObject class is named like its file.</summary>
    public static class ScriptTypes
    {
        static readonly Dictionary<string, Type> byGuid = new Dictionary<string, Type>();
        static Dictionary<string, List<Type>> byName;

        public static void Reset() { byGuid.Clear(); byName = null; engineIds = null; }

        // Scripts the engine itself provides (Netcode, uGUI, the Input System, URP's components...): a Unity project finds
        // them by their package's .cs (the GUIDs Unity gave them); a Kettle project has no package cache, so each also
        // has a stable id made from its full type name, which is what a Kettle project saves.
        static Dictionary<string, Type> engineIds;
        static Dictionary<Type, string> engineIdOf;

        /// <summary>The stable script id of an engine-provided script type ("kettle:" + full name, hashed to 32 hex digits).</summary>
        public static string EngineScriptId(Type t)
        {
            var hash = System.Security.Cryptography.MD5.HashData(System.Text.Encoding.UTF8.GetBytes("kettle:" + t.FullName));
            return Convert.ToHexString(hash).ToLowerInvariant();
        }

        static void IndexEngineIds()
        {
            if (engineIds != null) return;
            engineIds = new Dictionary<string, Type>(StringComparer.OrdinalIgnoreCase);
            engineIdOf = new Dictionary<Type, string>();
            Type[] types;
            var asm = typeof(UnityEngine.Object).Assembly;
            try { types = asm.GetTypes(); } catch (ReflectionTypeLoadException e) { types = Array.FindAll(e.Types, x => x != null); }
            foreach (var t in types)
            {
                if (t.IsAbstract || t.IsGenericTypeDefinition) continue;
                if (!typeof(MonoBehaviour).IsAssignableFrom(t) && !typeof(ScriptableObject).IsAssignableFrom(t)) continue;
                string id = EngineScriptId(t);
                engineIds[id] = t; engineIdOf[t] = id;
            }
        }

        /// <summary>A script GUID whose type is known without its .cs file (e.g. package components).</summary>
        public static void Add(string guid, Type type) => byGuid[guid] = type;

        static void Index()
        {
            byName = new Dictionary<string, List<Type>>();
            var asms = new List<Assembly>(TypeCache.GameAssemblies) { typeof(UnityEngine.Object).Assembly };
            foreach (var a in asms)
            {
                Type[] types;
                try { types = a.GetTypes(); } catch (ReflectionTypeLoadException e) { types = Array.FindAll(e.Types, x => x != null); }
                foreach (var t in types)
                {
                    if (!typeof(UnityEngine.Object).IsAssignableFrom(t) || t.IsGenericTypeDefinition) continue;
                    string n = t.Name;
                    if (!byName.TryGetValue(n, out var l)) byName[n] = l = new List<Type>();
                    l.Add(t);
                }
            }
        }

        static Dictionary<Type, string> guidOf;

        /// <summary>The script GUID of a MonoBehaviour / ScriptableObject type (its .cs file, named like the class), or null.</summary>
        public static string GuidOf(Type t)
        {
            if (guidOf == null)
            {
                guidOf = new Dictionary<Type, string>();
                foreach (var kv in byGuid) if (kv.Value != null && !guidOf.ContainsKey(kv.Value)) guidOf[kv.Value] = kv.Key;
            }
            if (guidOf.TryGetValue(t, out var g)) return g;
            var db = AssetLoader.Db;
            if (db == null) return null;
            foreach (var path in db.AssetPaths)
            {
                if (!path.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || Path.GetFileNameWithoutExtension(path) != t.Name) continue;
                if (db.TryGetGuid(path, out var cand) && Resolve(cand) == t) { g = cand; break; }
            }
            if (g == null && t.Assembly == typeof(UnityEngine.Object).Assembly)
            {
                IndexEngineIds();
                engineIdOf.TryGetValue(t, out g);
            }
            guidOf[t] = g;
            return g;
        }

        public static Type Resolve(string guid)
        {
            if (guid == null) return null;
            if (byGuid.TryGetValue(guid, out var t)) return t;
            IndexEngineIds();
            if (engineIds.TryGetValue(guid, out t)) { byGuid[guid] = t; return t; }
            if (byName == null) Index();
            var path = AssetLoader.Db?.GetPath(guid);
            t = null;
            if (path != null)
            {
                string name = Path.GetFileNameWithoutExtension(path);
                if (byName.TryGetValue(name, out var cands))
                {
                    t = cands[0];
                    string ns = NamespaceHint(path);
                    if (ns != null && cands.Count > 1) t = cands.Find(c => c.Namespace == ns) ?? t;
                    // Game types win over engine types of the same name for files under Assets/
                    if (cands.Count > 1 && path.StartsWith("Assets/")) t = cands.Find(c => c.Assembly != typeof(UnityEngine.Object).Assembly) ?? t;
                }
            }
            byGuid[guid] = t;
            return t;
        }

        static string NamespaceHint(string path)
        {
            if (path.Contains("com.unity.ugui")) return path.Contains("EventSystem") ? "UnityEngine.EventSystems" : "UnityEngine.UI";
            if (path.Contains("TextMesh") || path.Contains("textmeshpro") || path.Contains("TMP")) return "TMPro";
            if (path.Contains("com.unity.netcode")) return path.Contains("Components") ? "Unity.Netcode.Components" : "Unity.Netcode";
            if (path.Contains("com.unity.inputsystem")) return path.Contains("/UI/") ? "UnityEngine.InputSystem.UI" : "UnityEngine.InputSystem";
            if (path.Contains("render-pipelines.universal")) return "UnityEngine.Rendering.Universal";
            if (path.Contains("render-pipelines.core")) return "UnityEngine.Rendering";
            return null;
        }
    }

    /// <summary>Built-in component class IDs → compat types (by the YAML type name, which equals the C# class name).</summary>
    public static class BuiltinTypes
    {
        static readonly Dictionary<int, Type> cache = new Dictionary<int, Type>();
        static readonly Dictionary<string, string> renamed = new Dictionary<string, string>
        {
            { "PhysicMaterial", "PhysicsMaterial" },
        };
        public static Type Get(int classId, string typeName)
        {
            if (cache.TryGetValue(classId, out var t)) return t;
            var asm = typeof(UnityEngine.Object).Assembly;
            t = asm.GetType("UnityEngine." + typeName);
            if (t == null && renamed.TryGetValue(typeName, out var alt)) t = asm.GetType("UnityEngine." + alt);
            if (t == null) foreach (var x in asm.GetTypes()) if (x.Name == typeName && typeof(UnityEngine.Object).IsAssignableFrom(x)) { t = x; break; }
            cache[classId] = t;
            return t;
        }
    }
}
