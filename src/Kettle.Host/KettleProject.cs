using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;

namespace Kettle.Hosting
{
    /// <summary>A game made with Kettle: a folder with a <c>kettle.project.json</c>. It names the game, its version, its
    /// start scene and scene list, the assemblies (or script folders) with its code, plug-ins for the engine, settings
    /// and target platforms. A project can be Unity-compatible: then its assets are a Unity project's folder, read in
    /// place ("compat": { "unity": { "root": "…" } }).</summary>
    public sealed class KettleProject
    {
        public const string FileName = "kettle.project.json";

        /// <summary>A built assembly: its name and, in development, the .csproj that builds it (relative to the project).</summary>
        public sealed class AssemblyRef
        {
            public string Assembly, Project;
            public override string ToString() => Assembly + (Project != null ? " (" + Project + ")" : "");
        }

        /// <summary>The folder with kettle.project.json (absolute, '/' separators).</summary>
        public string Folder;
        public string Name = "Game", Version = "0.1.0", StartScene;
        /// <summary>The scenes in the build, in order (asset paths). Empty: a Unity-compatible project's build list.</summary>
        public List<string> Scenes = new List<string>();
        /// <summary>The Unity project read in place (absolute), or null.</summary>
        public string UnityRoot;
        /// <summary>"root" as written in the file, e.g. "${KETTLE_BARDS:-C:/Projects/bards}": saved back as it was while
        /// <see cref="UnityRoot"/> is still what it resolved to.</summary>
        string unityRootSpec, unityRootResolved;

        /// <summary>Expands ${NAME} and ${NAME:-default} from the environment (an unset or empty NAME takes the default).</summary>
        public static string ExpandEnv(string s) => System.Text.RegularExpressions.Regex.Replace(s, @"\$\{(\w+)(?::-([^}]*))?\}", m =>
        {
            string v = Environment.GetEnvironmentVariable(m.Groups[1].Value);
            return string.IsNullOrEmpty(v) ? m.Groups[2].Value : v;
        });
        /// <summary>The game's code: a built assembly…</summary>
        public AssemblyRef Game;
        /// <summary>…or folders of scripts compiled together (relative to the project).</summary>
        public List<string> Scripts = new List<string>();
        public List<AssemblyRef> Plugins = new List<AssemblyRef>();
        /// <summary>Where live edits are kept (absolute), or null for the engine's default.</summary>
        public string Edits;
        /// <summary>Free-form settings (input map, quality, theme, store ids…).</summary>
        public Dictionary<string, JsonElement> Settings = new Dictionary<string, JsonElement>();
        public List<string> Platforms = new List<string>();
        /// <summary>Native libraries the game loads (a Unity project's plug-ins such as steam_api64.dll), relative to the
        /// content root; a folder may use * (a package cache folder with a hash). Shipped beside the program.</summary>
        public List<string> Natives = new List<string>();
        /// <summary>What the world tools read and write (terrain edits, the paint palette, the scatter and road-mask
        /// behaviours): kettle.project.json "world".</summary>
        public Kettle.World.WorldSettings World = Kettle.World.WorldSettings.Default;
        /// <summary>True in a shipped build (the project file beside the executable, its assets under Content).</summary>
        public bool Shipped;

        /// <summary>Where the assets are read from: the Unity project when compatible, else the project folder.</summary>
        /// <summary>Where a Kettle project's assets are when not beside the project file (a shipped build's Content folder).</summary>
        public string ContentFolder;
        public string ContentRoot => UnityRoot ?? ContentFolder ?? Folder;
        /// <summary>The assembly a project's script folders compile into.</summary>
        public string ScriptAssembly
        {
            get
            {
                var sb = new System.Text.StringBuilder();
                foreach (var c in Name) if (char.IsLetterOrDigit(c) || c == '_') sb.Append(c);
                return (sb.Length == 0 || char.IsDigit(sb[0]) ? "Game" + sb : sb.ToString()) + ".Scripts";
            }
        }
        public bool UnityCompatible => UnityRoot != null;

        public string Setting(string key, string fallback = null)
            => Settings.TryGetValue(key, out var v) ? (v.ValueKind == JsonValueKind.String ? v.GetString() : v.ToString()) : fallback;

        /// <summary>Finds kettle.project.json in a folder (or takes the file itself) and reads it.</summary>
        public static KettleProject Load(string folderOrFile)
        {
            string file = File.Exists(folderOrFile) ? folderOrFile : Path.Combine(folderOrFile, FileName);
            if (!File.Exists(file)) throw new FileNotFoundException($"no {FileName} in {folderOrFile}", file);
            var p = new KettleProject { Folder = Norm(Path.GetDirectoryName(Path.GetFullPath(file))) };
            using var doc = JsonDocument.Parse(File.ReadAllText(file), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var r = doc.RootElement;
            p.Name = Str(r, "name") ?? Path.GetFileName(p.Folder);
            p.Version = Str(r, "version") ?? p.Version;
            p.StartScene = Str(r, "startScene");
            if (r.TryGetProperty("scenes", out var sc)) foreach (var s in sc.EnumerateArray()) p.Scenes.Add(s.GetString());
            if (r.TryGetProperty("compat", out var compat) && compat.TryGetProperty("unity", out var unity))
            {
                var root = Str(unity, "root");
                if (root != null) { p.UnityRoot = p.unityRootResolved = p.Resolve(ExpandEnv(root)); p.unityRootSpec = root; }
            }
            if (r.TryGetProperty("game", out var g)) p.Game = Ref(g);
            if (r.TryGetProperty("scripts", out var scripts)) foreach (var s in scripts.EnumerateArray()) p.Scripts.Add(s.GetString());
            if (r.TryGetProperty("plugins", out var pl)) foreach (var x in pl.EnumerateArray()) p.Plugins.Add(Ref(x));
            if (Str(r, "edits") is string e) p.Edits = p.Resolve(e);
            if (Str(r, "content") is string cf) p.ContentFolder = p.Resolve(cf);
            if (r.TryGetProperty("settings", out var st) && st.ValueKind == JsonValueKind.Object)
                foreach (var kv in st.EnumerateObject()) p.Settings[kv.Name] = kv.Value.Clone();
            if (r.TryGetProperty("platforms", out var pf)) foreach (var s in pf.EnumerateArray()) p.Platforms.Add(s.GetString());
            if (r.TryGetProperty("natives", out var nv)) foreach (var s in nv.EnumerateArray()) p.Natives.Add(s.GetString());
            p.World = Kettle.World.WorldSettings.From(r.TryGetProperty("world", out var wo) ? wo : null);
            p.Shipped = r.TryGetProperty("shipped", out var sh) && sh.ValueKind == JsonValueKind.True;
            // script folders build one assembly, the game's
            if (p.Game == null && p.Scripts.Count > 0) p.Game = new AssemblyRef { Assembly = p.ScriptAssembly };
            return p;
        }

        /// <summary>A path from the project file: absolute as it is, else relative to the project folder.</summary>
        public string Resolve(string path) => Norm(Path.IsPathRooted(path) ? path : Path.GetFullPath(Path.Combine(Folder, path)));

        /// <summary>The native libraries that exist, as full paths (folders with * matched).</summary>
        public List<string> ResolveNatives()
        {
            var found = new List<string>();
            foreach (var n in Natives)
            {
                var parts = n.Replace('\\', '/').Split('/');
                var dirs = new List<string> { ContentRoot };
                for (int i = 0; i < parts.Length - 1; i++)
                {
                    var next = new List<string>();
                    foreach (var d in dirs)
                    {
                        if (!Directory.Exists(d)) continue;
                        if (parts[i].Contains('*')) next.AddRange(Directory.GetDirectories(d, parts[i]));
                        else next.Add(Path.Combine(d, parts[i]));
                    }
                    dirs = next;
                }
                foreach (var d in dirs)
                {
                    var f = Path.Combine(d, parts[^1]);
                    if (File.Exists(f)) { found.Add(Norm(f)); break; }
                }
            }
            return found;
        }

        /// <summary>Walks up from a folder to the nearest kettle.project.json, or null.</summary>
        public static string Find(string start)
        {
            for (var d = new DirectoryInfo(start); d != null; d = d.Parent)
                if (File.Exists(Path.Combine(d.FullName, FileName))) return d.FullName;
            return null;
        }

        /// <summary>Writes the project file (used by `kettle new` and by builds, which rewrite paths for the shipped layout).</summary>
        public void Save(string file, bool shipped = false)
        {
            using var stream = File.Create(file);
            using var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true });
            w.WriteStartObject();
            w.WriteString("name", Name);
            w.WriteString("version", Version);
            if (StartScene != null) w.WriteString("startScene", StartScene);
            w.WriteStartArray("scenes"); foreach (var s in Scenes) w.WriteStringValue(s); w.WriteEndArray();
            if (UnityRoot != null)
            {
                w.WriteStartObject("compat"); w.WriteStartObject("unity");
                w.WriteString("root", shipped ? "Content" : unityRootSpec != null && UnityRoot == unityRootResolved ? unityRootSpec : Rel(UnityRoot));
                w.WriteEndObject(); w.WriteEndObject();
            }
            if (Game != null) WriteRef(w, "game", Game, shipped);
            if (Scripts.Count > 0 && !shipped) { w.WriteStartArray("scripts"); foreach (var s in Scripts) w.WriteStringValue(s); w.WriteEndArray(); }
            if (Plugins.Count > 0) { w.WriteStartArray("plugins"); foreach (var x in Plugins) WriteRef(w, null, x, shipped); w.WriteEndArray(); }
            if (Edits != null && !shipped) w.WriteString("edits", Rel(Edits));
            if (ContentFolder != null) w.WriteString("content", shipped ? "Content" : Rel(ContentFolder));
            w.WriteStartObject("settings"); foreach (var kv in Settings) { w.WritePropertyName(kv.Key); kv.Value.WriteTo(w); } w.WriteEndObject();
            w.WriteStartArray("platforms"); foreach (var s in Platforms) w.WriteStringValue(s); w.WriteEndArray();
            if (Natives.Count > 0 && !shipped) { w.WriteStartArray("natives"); foreach (var s in Natives) w.WriteStringValue(s); w.WriteEndArray(); }
            if (!World.IsDefault) World.WriteTo(w, "world");
            if (shipped) w.WriteBoolean("shipped", true);
            w.WriteEndObject();
        }

        string Rel(string abs)
        {
            var rel = Path.GetRelativePath(Folder, abs).Replace('\\', '/');
            return rel.StartsWith("../../../") ? Norm(abs) : rel;
        }

        static void WriteRef(Utf8JsonWriter w, string name, AssemblyRef r, bool shipped)
        {
            if (name != null) w.WriteStartObject(name); else w.WriteStartObject();
            w.WriteString("assembly", r.Assembly);
            if (r.Project != null && !shipped) w.WriteString("project", r.Project);
            w.WriteEndObject();
        }

        static AssemblyRef Ref(JsonElement e) => e.ValueKind == JsonValueKind.String
            ? new AssemblyRef { Assembly = e.GetString() }
            : new AssemblyRef { Assembly = Str(e, "assembly"), Project = Str(e, "project") };

        static string Str(JsonElement e, string name) => e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        static string Norm(string p) => p.Replace('\\', '/').TrimEnd('/');
    }
}
