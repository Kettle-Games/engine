// YamlCheck: parses every Unity YAML file of a project (default C:\Projects\bards), round-trips each
// one, checks the float formatter against every float Unity wrote, resolves every GUID reference
// through the AssetDatabase, and shows sample in-memory edits as diffs. Never writes to the project.
using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Globalization;
using System.IO;
using System.Linq;
using Kettle.Assets;
using Kettle.Serialization;

static class Program
{
    static readonly HashSet<string> Extensions = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
    {
        ".unity", ".prefab", ".asset", ".mat", ".meta", ".controller", ".physicMaterial", ".physicsMaterial",
        ".anim", ".overrideController", ".mask", ".playable", ".signal", ".lighting", ".preset", ".spriteatlas",
        ".terrainlayer", ".renderTexture", ".cubemap", ".flare", ".fontsettings", ".mixer", ".brush", ".giparams",
    };

    static int Main(string[] args)
    {
        string root = args.Length > 0 ? args[0] : Environment.GetEnvironmentVariable("KETTLE_BARDS") ?? @"C:\Projects\bards";
        Console.WriteLine($"YamlCheck: {root}");

        // ---- asset database
        var dbWatch = Stopwatch.StartNew();
        var db = new AssetDatabase(root);
        dbWatch.Stop();
        Console.WriteLine($"AssetDatabase: {db.Count} assets in {db.ScanTime.TotalMilliseconds:F0} ms (constructor {dbWatch.Elapsed.TotalMilliseconds:F0} ms), {db.Problems.Count} problems");
        foreach (var p in db.Problems.Take(10)) Console.WriteLine("  " + p);

        // ---- collect files
        var files = new List<string>();
        AddTree(files, Path.Combine(root, "Assets"), all: true);
        AddTree(files, Path.Combine(root, "Packages"), all: false); // metas only
        if (Directory.Exists(Path.Combine(root, "ProjectSettings")))
            files.AddRange(Directory.GetFiles(Path.Combine(root, "ProjectSettings"), "*.asset"));

        int parsed = 0, skipped = 0, failed = 0, roundTripFailed = 0, docs = 0;
        long nodes = 0, bytesTotal = 0;
        var byExt = new SortedDictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        var skippedFiles = new List<string>();
        var floatStats = new FloatStats();
        var stringStats = new StringStats();
        var refs = new RefStats();
        double parseMs = 0, slowestMs = 0;
        string slowest = null;

        var total = Stopwatch.StartNew();
        foreach (var path in files)
        {
            byte[] bytes = File.ReadAllBytes(path);
            bool meta = path.EndsWith(".meta", StringComparison.OrdinalIgnoreCase);
            if (!meta && !UnityYaml.HasYamlHeader(bytes)) { skipped++; skippedFiles.Add(Rel(root, path)); continue; }
            UnityYamlFile file;
            var sw = Stopwatch.StartNew();
            try { file = UnityYaml.Parse(bytes, path); }
            catch (Exception e)
            {
                failed++;
                Console.WriteLine($"PARSE FAIL {Rel(root, path)}: {e.Message}");
                continue;
            }
            double ms = sw.Elapsed.TotalMilliseconds;
            parseMs += ms;
            if (ms > slowestMs) { slowestMs = ms; slowest = Rel(root, path); }
            parsed++;
            bytesTotal += bytes.Length;
            docs += file.Documents.Count;
            string ext = Path.GetExtension(path);
            byExt[ext] = byExt.TryGetValue(ext, out int c) ? c + 1 : 1;

            // header count sanity: every "--- " line is a document
            int headers = CountHeaders(file.Text);
            if (headers > 0 && headers != file.Documents.Count)
            {
                failed++;
                Console.WriteLine($"DOC COUNT {Rel(root, path)}: {headers} headers, {file.Documents.Count} documents");
            }
            foreach (var d in file.Documents)
                if (d.ClassId >= 0 && d.TypeName == null)
                {
                    failed++;
                    Console.WriteLine($"NO TYPE {Rel(root, path)}: {d}");
                }

            // round trip with every scalar rewritten to its own raw text: exercises the splicer everywhere
            var editor = new UnityYamlEditor(file);
            foreach (var d in file.Documents)
                Walk(d.Body, n =>
                {
                    nodes++;
                    if (n.IsScalar)
                    {
                        _ = n.Value; // decode must not throw
                        floatStats.Check(n);
                        stringStats.Check(n, file.NewLine);
                        if (n.Length > 0) editor.SetRaw(n, n.Raw);
                    }
                    else if (n.IsMapping && n.IsFlow && ObjectRef.TryParse(n, out var r)) refs.Add(db, r, path);
                });
            if (!bytes.AsSpan().SequenceEqual(editor.ToBytes()))
            {
                roundTripFailed++;
                Console.WriteLine($"ROUND TRIP FAIL {Rel(root, path)}");
            }
        }
        total.Stop();

        Console.WriteLine();
        Console.WriteLine($"Files: {parsed} parsed ({bytesTotal / 1048576.0:F1} MB, {docs} documents, {nodes} nodes), {failed} failures, {roundTripFailed} round-trip failures, {skipped} skipped (no %YAML header)");
        Console.WriteLine("  by type: " + string.Join(", ", byExt.Select(kv => $"{kv.Key} {kv.Value}")));
        foreach (var s in skippedFiles) Console.WriteLine("  skipped: " + s);
        Console.WriteLine($"Timing: parse {parseMs:F0} ms total, slowest {slowest} {slowestMs:F0} ms; whole check {total.Elapsed.TotalMilliseconds:F0} ms");
        floatStats.Print();
        stringStats.Print();
        refs.Print();

        string big = Path.Combine(root, "Assets", "Overworld.unity");
        if (File.Exists(big))
        {
            byte[] b = File.ReadAllBytes(big);
            const int runs = 5;
            long alloc0 = GC.GetTotalAllocatedBytes(true);
            var pause0 = GC.GetTotalPauseDuration();
            var sw = Stopwatch.StartNew();
            for (int i = 0; i < runs; i++) UnityYaml.Parse(b, big);
            sw.Stop();
            Console.WriteLine($"Warm parse of Overworld.unity ({b.Length / 1048576.0:F1} MB): {sw.Elapsed.TotalMilliseconds / runs:F0} ms, " +
                $"{(GC.GetTotalAllocatedBytes(true) - alloc0) / runs / 1048576.0:F0} MB allocated, GC pauses {(GC.GetTotalPauseDuration() - pause0).TotalMilliseconds / runs:F0} ms");
        }

        var withCache = new AssetDatabase(root, includePackageCache: true);
        int stillUnknown = refs.UnknownGuids.Count(g => !withCache.Contains(g));
        Console.WriteLine($"AssetDatabase with Library/PackageCache: {withCache.Count} assets in {withCache.ScanTime.TotalMilliseconds:F0} ms; unknown guids left: {stillUnknown} of {refs.UnknownGuids.Count()}");
        foreach (var g in refs.UnknownGuids.Where(g => !withCache.Contains(g)).Take(10)) Console.WriteLine($"  still unknown {g} (first in {refs.FirstUse(g)})");

        Console.WriteLine();
        SpotChecks(root, db);
        Console.WriteLine();
        SampleEdits(root, db);
        return failed + roundTripFailed == 0 ? 0 : 1;
    }

    // ------------------------------------------------------------------ spot checks of the parsed tree

    static void SpotChecks(string root, AssetDatabase db)
    {
        Console.WriteLine("== Spot checks");
        var world = UnityYamlFile.Load(Path.Combine(root, "Assets", "Overworld.unity"));
        var go = world.Documents.First(d => d.ClassId == 1 && !d.Stripped);
        var comps = go.Root["m_Component"];
        Console.WriteLine($"   Overworld: {world.Documents.Count} docs, {world.Documents.Count(d => d.Stripped)} stripped; first GameObject '{go.Root.GetString("m_Name")}' " +
                          $"has {comps.Count} components, first -> {world[ObjectRef.Parse(comps[0]["component"]).FileId]}");
        var tmp = world.Documents.Select(d => d.Root?["m_text"]).Where(n => n != null && n.Style == ScalarStyle.SingleQuoted && n.Raw.Contains('\n')).FirstOrDefault();
        if (tmp != null) Console.WriteLine($"   multi-line single-quoted m_text -> {Quote(tmp.Value)}");
        var dq = world.Documents.Select(d => d.Root?["m_Name"]).FirstOrDefault(n => n != null && n.Style == ScalarStyle.DoubleQuoted);
        if (dq != null) Console.WriteLine($"   double-quoted m_Name {dq.Raw} -> {Quote(dq.Value)}");
        var mesh = world.Documents.FirstOrDefault(d => d.ClassId == 43);
        if (mesh != null)
        {
            var vd = mesh.Root["m_VertexData"];
            byte[] data = vd["_typelessdata"].HexToBytes();
            Console.WriteLine($"   Mesh '{mesh.Root.GetString("m_Name")}': {vd.GetInt("m_VertexCount")} vertices, {vd["m_Channels"].Count} channels, _typelessdata {data.Length} bytes, " +
                              $"first position x = {BitConverter.ToSingle(data, 0)}; m_IndexBuffer {mesh.Root["m_IndexBuffer"].HexToBytes().Length} bytes");
        }

        var menu = UnityYamlFile.Load(Path.Combine(root, "Assets", "Menu.unity"));
        var plain = menu.Documents.Select(d => d.Root?["m_text"]).FirstOrDefault(n => n != null && n.Style == ScalarStyle.Plain && n.Raw.Contains('\n'));
        if (plain != null) Console.WriteLine($"   multi-line plain m_text -> {Quote(plain.Value)}");

        var bards = UnityYamlFile.Load(Path.Combine(root, "Assets", "Bards.unity"));
        var inst = bards.Documents.First(d => d.ClassId == 1001);
        var mods = inst.Root["m_Modification"]["m_Modifications"];
        var src = ObjectRef.Parse(inst.Root["m_SourcePrefab"]);
        db.TryResolve(src, out string srcPath, out long srcId);
        Console.WriteLine($"   Bards.unity PrefabInstance &{inst.FileId}: {mods.Count} modifications, first {mods[0].GetString("propertyPath")} = {mods[0]["value"].Raw}; " +
                          $"source {srcPath} fileID {srcId}");

        string texGuid = db.AssetPaths.Where(p => p.EndsWith(".png", StringComparison.OrdinalIgnoreCase)).Select(p => { db.TryGetGuid(p, out var g); return g; }).First();
        var imp = db.GetImporter(texGuid, out string impType);
        Console.WriteLine($"   {db.GetPath(texGuid)}: {impType}, platformSettings {imp["platformSettings"]?.Count}, spritePivot.x {imp["spritePivot"]?.GetFloat("x")}, maxTextureSize {imp.GetInt("maxTextureSize")}");
        db.TryGetGuid("Assets/Overworld.unity", out string owGuid);
        Console.WriteLine($"   Assets/Overworld.unity guid {owGuid} -> {db.GetPath(owGuid)}, importer {db.GetImporterType(owGuid)}");
    }

    static string Quote(string s) => "\"" + s.Replace("\n", "\\n") + "\"";

    // ------------------------------------------------------------------ sample edits (in memory only)

    static void SampleEdits(string root, AssetDatabase db)
    {
        string movementPath = Path.Combine(root, "Assets", "Tuning", "Player", "Player Movement.asset");
        var file = UnityYamlFile.Load(movementPath);
        var mono = file.First.Root;
        var jump = mono["jumpHeight"];
        var ed = new UnityYamlEditor(file);
        float before = jump.ToFloat();
        ed.SetFloat(jump, 1.75f);
        Console.WriteLine($"== Sample edit (in memory): Player Movement.asset jumpHeight {before} -> {jump.ToFloat()}");
        string edited = ed.ToText();
        PrintDiff(file.Text, edited);
        var again = UnityYaml.Parse(edited);
        Console.WriteLine($"   re-parsed jumpHeight = {again.First.Root["jumpHeight"].ToFloat()}, moveSpeed = {again.First.Root.GetFloat("moveSpeed")}; bytes changed only on that line: {SameExceptLine(file.Text, edited)}");

        var script = ObjectRef.Parse(mono["m_Script"]);
        db.TryResolve(script, out string scriptPath, out long scriptId);
        Console.WriteLine($"   m_Script {script} -> {scriptPath} (fileID {scriptId}, importer {db.GetImporterType(script.Guid) ?? "none in meta"})");

        Console.WriteLine("== Other edits on the same file: add a key, set a string, small float");
        ed = new UnityYamlEditor(file);
        ed.AddKey(mono, "newTuningValue", UnityYaml.FormatFloat(0.25f));
        ed.SetString(mono["m_Name"], "Player Movement: Fast");
        ed.SetFloat(mono["groundCheckDistance"], 1e-7f);
        edited = ed.ToText();
        PrintDiff(file.Text, edited);
        again = UnityYaml.Parse(edited);
        Console.WriteLine($"   re-parsed: newTuningValue={again.First.Root.GetFloat("newTuningValue")}, m_Name='{again.First.Root.GetString("m_Name")}', groundCheckDistance={again.First.Root.GetFloat("groundCheckDistance"):R}");

        // a prefab: replace a vector, add and remove documents
        string prefabPath = Directory.GetFiles(Path.Combine(root, "Assets"), "*.prefab", SearchOption.AllDirectories).OrderBy(f => new FileInfo(f).Length).First();
        var prefab = UnityYamlFile.Load(prefabPath);
        var transform = prefab.Documents.First(d => d.TypeName == "Transform");
        var go = prefab.Documents.First(d => d.TypeName == "GameObject");
        Console.WriteLine($"== Prefab edits (in memory): {Rel(root, prefabPath)}");
        ed = new UnityYamlEditor(prefab);
        ed.ReplaceValue(transform.Root["m_LocalPosition"], "{x: 1, y: 2.5, z: -0.125}");
        long newId = 1234567890123456789;
        ed.AddDocument(65, newId, "BoxCollider",
            "m_ObjectHideFlags: 0\nm_CorrespondingSourceObject: {fileID: 0}\nm_PrefabInstance: {fileID: 0}\nm_PrefabAsset: {fileID: 0}\n" +
            $"m_GameObject: {{fileID: {go.FileId}}}\nm_Material: {{fileID: 0}}\nm_IsTrigger: 0\nm_Enabled: 1\nserializedVersion: 3\n" +
            "m_Size: {x: 1, y: 1, z: 1}\nm_Center: {x: 0, y: 0, z: 0}");
        ed.AddKey(go.Root, "m_TestList", "- {fileID: 1}\n- {fileID: 2}");
        edited = ed.ToText();
        PrintDiff(prefab.Text, edited, 30);
        again = UnityYaml.Parse(edited);
        var box = again[newId];
        Console.WriteLine($"   re-parsed: {again.Documents.Count} documents (was {prefab.Documents.Count}); new {box} m_GameObject={ObjectRef.Parse(box.Root["m_GameObject"])}; position x={again[transform.FileId].Root["m_LocalPosition"].GetFloat("x")}; m_TestList count={again[go.FileId].Root["m_TestList"].Count}");

        ed = new UnityYamlEditor(again);
        ed.RemoveDocument(newId);
        string removed = ed.ToText();
        Console.WriteLine($"   remove that document again: {UnityYaml.Parse(removed).Documents.Count} documents, other text untouched: {removed == edited.Remove(box.Start, box.End - box.Start)}");
    }

    // ------------------------------------------------------------------ helpers

    static void AddTree(List<string> files, string dir, bool all)
    {
        if (!Directory.Exists(dir)) return;
        var opts = new EnumerationOptions { RecurseSubdirectories = true, AttributesToSkip = 0, IgnoreInaccessible = true };
        foreach (var f in Directory.EnumerateFiles(dir, "*", opts))
        {
            if (f.Contains(Path.DirectorySeparatorChar + ".") || f.Contains("~" + Path.DirectorySeparatorChar)) continue;
            string ext = Path.GetExtension(f);
            if (all ? Extensions.Contains(ext) : ext.Equals(".meta", StringComparison.OrdinalIgnoreCase)) files.Add(f);
        }
    }

    static string Rel(string root, string path) => Path.GetRelativePath(root, path).Replace('\\', '/');

    static int CountHeaders(string text)
    {
        int count = 0, i = 0;
        while (true)
        {
            if (string.CompareOrdinal(text, i, "--- ", 0, 4) == 0) count++;
            int nl = text.IndexOf('\n', i);
            if (nl < 0) return count;
            i = nl + 1;
        }
    }

    static void Walk(YamlNode node, Action<YamlNode> visit)
    {
        if (node == null) return;
        visit(node);
        for (int i = 0; i < node.Count; i++) Walk(node[i], visit);
    }

    static string[] Lines(string t) => t.Replace("\r\n", "\n").Split('\n');

    static bool SameExceptLine(string a, string b)
    {
        var la = Lines(a); var lb = Lines(b);
        return la.Length == lb.Length && la.Zip(lb).Count(p => p.First != p.Second) == 1;
    }

    // Prints the changed region(s) as a minimal line diff (common prefix/suffix trimmed, per hunk).
    static void PrintDiff(string before, string after, int maxLines = 20)
    {
        var a = Lines(before); var b = Lines(after);
        int ia = 0, ib = 0, printed = 0;
        while (ia < a.Length || ib < b.Length)
        {
            if (ia < a.Length && ib < b.Length && a[ia] == b[ib]) { ia++; ib++; continue; }
            // find the next resync point: smallest k such that a[ia+da] == b[ib+db] with da+db = k
            int da = 0, db = 0; bool found = false;
            for (int k = 1; k < 400 && !found; k++)
                for (int x = 0; x <= k; x++)
                {
                    int ya = ia + x, yb = ib + (k - x);
                    if (ya <= a.Length && yb <= b.Length && (ya == a.Length && yb == b.Length || ya < a.Length && yb < b.Length && a[ya] == b[yb] && (ya + 1 >= a.Length || yb + 1 >= b.Length || a[ya + 1] == b[yb + 1])))
                    { da = x; db = k - x; found = true; break; }
                }
            if (!found) { da = a.Length - ia; db = b.Length - ib; }
            Console.WriteLine($"   @@ line {ia + 1}");
            for (int j = 0; j < da; j++) if (printed++ < maxLines) Console.WriteLine("   - " + Clip(a[ia + j]));
            for (int j = 0; j < db; j++) if (printed++ < maxLines) Console.WriteLine("   + " + Clip(b[ib + j]));
            ia += da; ib += db;
        }
        if (printed > maxLines) Console.WriteLine($"   ... {printed - maxLines} more diff lines");
    }

    static string Clip(string s) => s.Length > 120 ? s.Substring(0, 117) + "..." : s;

    sealed class FloatStats
    {
        int checkedCount, matched;
        readonly List<string> mismatches = new List<string>();
        int doubleMatched, notUnity, differ;

        public void Check(YamlNode n)
        {
            if (n.Style != ScalarStyle.Plain || n.Length == 0 || n.Length > 40) return;
            var raw = n.RawSpan;
            if (raw.IndexOfAny('.', 'e') < 0 || raw.IndexOfAny(' ', ':') >= 0) return;
            if (!float.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out float f)) return;
            if (raw[0] != '-' && !char.IsDigit(raw[0])) return;
            if (raw.Length == 32 && !raw.ContainsAnyExcept("0123456789abcdef")) return; // a guid
            checkedCount++;
            string s = UnityYaml.FormatFloat(f);
            if (raw.SequenceEqual(s)) { matched++; return; }
            if (double.TryParse(raw, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && raw.SequenceEqual(UnityYaml.FormatDouble(d))) { doubleMatched++; return; }
            // "1.000", "15.0": not Unity's writing (hand-edited or generated text); Unity never pads zeros
            int ePos = raw.IndexOfAny('e', 'E');
            var mant = ePos < 0 ? raw : raw.Slice(0, ePos);
            if (mant.Contains('.') && mant[^1] == '0') { notUnity++; return; }
            if (mismatches.Count < 15) mismatches.Add($"{raw.ToString()} -> {s}");
            differ++;
        }

        public void Print()
        {
            Console.WriteLine($"Float format: {checkedCount} floats in the files, {matched} written identically by FormatFloat, {doubleMatched} more by FormatDouble, {notUnity} not Unity-written (zero-padded like 1.000), {differ} differ");
            foreach (var m in mismatches) Console.WriteLine("  differs: " + m);
        }
    }

    // FormatString must round-trip every string value; report how often it also matches Unity's own text.
    sealed class StringStats
    {
        int total, sameAsUnity, lossy;
        readonly List<string> lossyExamples = new List<string>(), styleExamples = new List<string>();

        public void Check(YamlNode n, string nl)
        {
            if (n.Length == 0 || n.Parent == null || n.Parent.IsFlow) return;
            string v = n.Value;
            if (double.TryParse(v, NumberStyles.Float, CultureInfo.InvariantCulture, out _)) return;
            total++;
            string f = UnityYaml.FormatString(v, n.Indent + 2, nl);
            var style = f.StartsWith('\'') ? ScalarStyle.SingleQuoted : f.StartsWith('"') ? ScalarStyle.DoubleQuoted : ScalarStyle.Plain;
            if (UnityYaml.DecodeScalar(f, style) != v) { lossy++; if (lossyExamples.Count < 5) lossyExamples.Add($"{Clip(n.Raw)} -> {Clip(f)}"); return; }
            if (f == n.Raw) sameAsUnity++;
            else if (styleExamples.Count < 6) styleExamples.Add($"{Clip(n.Raw)} -> {Clip(f)}");
        }

        public void Print()
        {
            Console.WriteLine($"String format: {total} non-numeric block scalars; FormatString round-trips {total - lossy}, writes {sameAsUnity} exactly as Unity did, {lossy} lossy");
            foreach (var e in lossyExamples) Console.WriteLine("  LOSSY: " + e);
            foreach (var e in styleExamples) Console.WriteLine("  style differs: " + e);
        }
    }

    sealed class RefStats
    {
        int total, nulls, local, builtin, resolved;
        readonly Dictionary<string, string> unresolved = new Dictionary<string, string>();
        readonly SortedDictionary<string, int> builtins = new SortedDictionary<string, int>();

        public void Add(AssetDatabase db, ObjectRef r, string where)
        {
            total++;
            if (r.IsNull) { nulls++; return; }
            if (r.IsLocal) { local++; return; }
            if (r.IsBuiltin)
            {
                builtin++;
                string key = $"{(r.Guid == BuiltinGuids.ExtraResources ? "extra" : "default")} {r.FileId}";
                builtins[key] = builtins.TryGetValue(key, out int c) ? c + 1 : 1;
                return;
            }
            if (db.Contains(r.Guid)) { resolved++; return; }
            unresolved.TryAdd(r.Guid, Path.GetFileName(where));
        }

        public IEnumerable<string> UnknownGuids => unresolved.Keys;
        public string FirstUse(string guid) => unresolved[guid];

        public void Print()
        {
            Console.WriteLine($"References: {total} ({nulls} null, {local} local, {builtin} built-in, {resolved} resolved by guid, {unresolved.Count} distinct unknown guids)");
            Console.WriteLine("  built-in: " + string.Join(", ", builtins.Select(kv => $"{kv.Key} x{kv.Value}")));
            foreach (var kv in unresolved.Take(12)) Console.WriteLine($"  unknown guid {kv.Key} (first in {kv.Value})");
            if (unresolved.Count > 12) Console.WriteLine($"  ... {unresolved.Count - 12} more");
        }
    }
}
