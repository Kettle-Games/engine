using System;
using System.IO;
using Kettle.Compat;
using Kettle.Compat.Loading;
using UnityEngine;

namespace Kettle.Editor
{
    /// <summary>"New behaviour…": writes a MonoBehaviour from a template (and its .meta with a fresh GUID) into the edit
    /// layer's <c>Assets/Scripts/Kettle New</c>, never into the game's project. The game's build compiles the edit layer's
    /// scripts too, so under <c>tools/watch.ps1</c> the new type arrives with the next rebuild; then it is in Add behaviour.</summary>
    public static class NewScripts
    {
        public const string Folder = "Assets/Scripts/Kettle New";

        /// <summary>A C# class name from what was typed ("spin slowly" → "SpinSlowly"), or null.</summary>
        public static string ClassName(string typed)
        {
            if (string.IsNullOrWhiteSpace(typed)) return null;
            var sb = new System.Text.StringBuilder();
            bool up = true;
            foreach (char ch in typed.Trim())
            {
                if (char.IsLetterOrDigit(ch)) { sb.Append(up ? char.ToUpperInvariant(ch) : ch); up = false; }
                else up = true;
            }
            if (sb.Length == 0 || !char.IsLetter(sb[0])) return null;
            return sb.ToString();
        }

        public static string Template(string cls) =>
$@"using UnityEngine;

/// <summary>Made in Kettle's editor. Say what it does here.</summary>
public class {cls} : MonoBehaviour
{{
    [Tooltip(""How fast it turns, in degrees a second."")]
    [SerializeField] float turnSpeed = 45f;

    void Update()
    {{
        transform.Rotate(0f, turnSpeed * Time.deltaTime, 0f);
    }}
}}
";

        /// <summary>Writes the script; returns what happened, for the status line.</summary>
        public static string Create(string cls, GameObject addTo)
        {
            var db = AssetLoader.Db;
            if (db?.EditRoot == null) return "No edit layer to write into (started with --edits none?)";
            string rel = $"{Folder}/{cls}.cs";
            string path = Path.Combine(db.EditRoot, rel.Replace('/', Path.DirectorySeparatorChar));
            if (File.Exists(path)) return $"{cls}.cs already exists in the edit layer";
            foreach (var t in TypeCache.GameAssemblies)
                if (t.GetType(cls, false) != null) return $"The game already has a {cls}";
            Directory.CreateDirectory(Path.GetDirectoryName(path));
            File.WriteAllText(path, Template(cls));
            string guid = Guid.NewGuid().ToString("N");
            File.WriteAllText(path + ".meta", $"fileFormatVersion: 2\nguid: {guid}\nMonoImporter:\n  externalObjects: {{}}\n  serializedVersion: 2\n  defaultReferences: []\n  executionOrder: 0\n  icon: {{instanceID: 0}}\n  userData: \n  assetBundleName: \n  assetBundleVariant: \n");
            db.AddNew(path + ".meta");
            Log.Info($"editor: new behaviour {cls} written to {path} (guid {guid})");
            return HotReload.Count >= 0 && Environment.GetEnvironmentVariable("DOTNET_WATCH") == "1"
                ? $"Wrote {cls}.cs: rebuilding with it…"
                : $"Wrote {cls}.cs into the edit layer: run under tools/watch.ps1 (or restart) to load it";
        }
    }
}
