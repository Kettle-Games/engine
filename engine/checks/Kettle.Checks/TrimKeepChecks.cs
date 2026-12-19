using System.Diagnostics.CodeAnalysis;
using System.Reflection;

namespace Kettle.Checks;

/// <summary>Ahead of time, trimming keeps a registered behaviour's own private fields but not its base classes', so a
/// saved [SerializeField] on a Kettle base class (TMP_Text's text, Selectable's interactable) reads as missing in a
/// built player unless a DynamicDependency names that class. This lists every Kettle class that could be a base and
/// has saved private fields, and wants each named by a DynamicDependency in its own assembly.</summary>
static class TrimKeepChecks
{
    [Check("trim-kept-fields", Order = 47)]
    static void KeptFields()
    {
        var assemblies = typeof(TrimKeepChecks).Assembly.GetReferencedAssemblies()
            .Where(a => a.Name!.StartsWith("Kettle.", StringComparison.Ordinal))
            .Select(Assembly.Load).Append(typeof(Behaviour).Assembly).Distinct().ToList();
        int bases = 0;
        var missing = new List<string>();
        foreach (var asm in assemblies)
        {
            var kept = new HashSet<Type>();
            foreach (var t in asm.GetTypes())
                foreach (var m in t.GetMembers(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Static | BindingFlags.Instance | BindingFlags.DeclaredOnly))
                    foreach (var d in m.GetCustomAttributes<DynamicDependencyAttribute>())
                        if (d.Type != null && (d.MemberTypes & DynamicallyAccessedMemberTypes.NonPublicFields) != 0) kept.Add(d.Type);
            foreach (var t in asm.GetTypes())
            {
                if (t.IsSealed || !typeof(Behaviour).IsAssignableFrom(t)) continue;
                bool saved = t.GetFields(BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.DeclaredOnly)
                    .Any(f => f.IsDefined(typeof(SerializeFieldAttribute), false));
                if (!saved) continue;
                bases++;
                if (!kept.Contains(t)) missing.Add($"{t.FullName} ({asm.GetName().Name})");
            }
        }
        Expect.That(bases >= 5, $"the GameUI's base classes with saved private fields are found: {bases}");
        Expect.That(missing.Count == 0, "base classes whose saved private fields a built player would lose: " + string.Join(", ", missing));
        Note.Add($"{bases} Kettle base classes with saved private fields, each kept ahead of time");
    }

    [Check("aot-keep", Order = 47)]
    static void AotKeepFile()
    {
        // a game's lists and arrays, made by reflection from its files, are named for ahead-of-time code
        string dir = Paths.Scratch("aot-keep");
        if (Directory.Exists(dir)) Directory.Delete(dir, true);
        Directory.CreateDirectory(Path.Combine(dir, "scripts"));
        File.WriteAllText(Path.Combine(dir, "scripts", "Songs.cs"), """
            using Kettle;
            using Kettle.Render;
            [Serializable] public class Song { public string title; public float[] notes; }
            public class Songbook : ScriptableObject
            {
                public List<Song> songs = new();
                [SerializeField] Mesh[] meshes;
                public Dictionary<string, List<int>> byName;
                [Serializable] class Page { public int n; }
                [SerializeField] List<Page> pages;
                List<(int, string)> scratch = new();   // the script's own working list: made by its code, not kept
            }
            public class Pool<T> : Behaviour { public List<T> items; }
            """);
        string file = Path.Combine(dir, "keep.g.cs");
        int kept = Kettle.Pipeline.AotKeep.Write(Path.Combine(dir, "scripts"), [], [], file, out int skipped);
        string text = File.ReadAllText(file);
        foreach (var t in new[] { "global::System.Collections.Generic.List<global::Song>", "float[]", "global::Kettle.Render.Mesh[]",
                     "global::System.Collections.Generic.Dictionary<string, global::System.Collections.Generic.List<int>>", "global::System.Collections.Generic.List<int>" })
            Expect.That(text.Contains("Keep<" + t + ">();"), $"{t} kept: {text}");
        Expect.That(!text.Contains("List<T>") && !text.Contains("Page") && !text.Contains("(int, string)"),
            "open generics, private nested types and fields that aren't saved aren't named: " + text);
        Expect.Equal(1, skipped, "the private nested type's list counted as not kept");
        // and it compiles beside the scripts, as the player build compiles it
        var r = Kettle.Pipeline.ScriptCompiler.Compile(Path.Combine(dir, "scripts"), "KeepCheck",
            new[] { typeof(Behaviour).Assembly.Location, typeof(Kettle.Render.Mesh).Assembly.Location });
        Expect.That(r.Ok, "the scripts compile: " + string.Join("; ", r.Errors));
        File.Copy(file, Path.Combine(dir, "scripts", "keep.g.cs"));
        r = Kettle.Pipeline.ScriptCompiler.Compile(Path.Combine(dir, "scripts"), "KeepCheck2",
            new[] { typeof(Behaviour).Assembly.Location, typeof(Kettle.Render.Mesh).Assembly.Location });
        Expect.That(r.Ok, "the keep file compiles with them: " + string.Join("; ", r.Errors));
        Note.Add($"{kept} types kept, {skipped} private nested");
    }
}
