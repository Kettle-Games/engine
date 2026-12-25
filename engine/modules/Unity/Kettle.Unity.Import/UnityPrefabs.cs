using System.Globalization;

namespace Kettle.Unity.Import;

/// <summary>
/// A scene or prefab with every prefab instance in it expanded: the source prefab's objects (themselves expanded
/// first) are copied in under new file IDs (Unity's rule: the instance's ID XOR the source object's ID), the
/// instance's overrides are applied, removed components and objects dropped, and the copied root hung under the
/// instance's parent. The scene's "stripped" stand-ins then resolve to the copies.
/// </summary>
public sealed class Assembled
{
    public readonly UnityFile File;
    public readonly List<UnityObject> Objects = new();
    readonly Dictionary<long, UnityObject> byId = new();
    /// <summary>For each object: the (asset GUID, file ID) pairs it stands for, itself and what it was copied from.</summary>
    readonly Dictionary<UnityObject, List<(string guid, long id)>> origins = new();

    Assembled(UnityFile file) { File = file; }

    public UnityObject Get(long id) => byId.TryGetValue(id, out var o) ? o : null;
    public UnityObject Resolve(UnityRef r) => r.IsNone || !r.Local ? null : Get(r.FileId);

    public static Assembled Expand(UnityProject project, UnityFile file, ConvertReport report, Dictionary<string, Assembled> cache = null, int depth = 0)
    {
        cache ??= new();
        if (file.Guid != null && cache.TryGetValue(file.Guid, out var known)) return known;
        var a = new Assembled(file);
        if (file.Guid != null) cache[file.Guid] = a;   // a cycle sees the part made so far
        foreach (var o in file.Objects)
        {
            if (o.Stripped || o.ClassId == 1001) continue;
            a.Add(o, new List<(string, long)> { (file.Guid, o.FileId) });
        }
        foreach (var inst in file.Objects)
        {
            if (inst.ClassId != 1001 || inst.Stripped) continue;
            var src = UnityRef.Of(inst.Body["m_SourcePrefab"]);
            var srcFile = project.File(src.Guid);
            if (srcFile == null || depth > 16) { report.Skip("prefab instance", $"source prefab {project.PathOf(src.Guid) ?? src.Guid} isn't a text prefab"); continue; }
            var source = Expand(project, srcFile, report, cache, depth + 1);
            try { a.Instantiate(inst, source, report, project.PathOf(src.Guid)); }
            catch (Exception e) when (ProjectFiles.OneFiles(e)) { report.Skip("prefab instance", $"of {project.PathOf(src.Guid)} in {file.Path}: {e.Message}"); continue; }
            report.Count("prefab instance");
        }
        // the stand-ins: a stripped object is the copy that has its source object, made by its prefab instance
        foreach (var o in file.Objects)
        {
            if (!o.Stripped) continue;
            var corr = UnityRef.Of(o.Body["m_CorrespondingSourceObject"]);
            long inst = UnityRef.Of(o.Body["m_PrefabInstance"]).FileId;
            var copy = a.Get(inst ^ corr.FileId) ?? a.FindOrigin(corr, inst);
            if (copy != null) a.byId[o.FileId] = copy;
        }
        return a;
    }

    void Add(UnityObject o, List<(string, long)> from)
    {
        Objects.Add(o);
        byId[o.FileId] = o;
        origins[o] = from;
    }

    UnityObject FindOrigin(UnityRef target, long instance)
    {
        foreach (var kv in origins)
            if (instanceOf.TryGetValue(kv.Key, out long i) && i == instance)
                foreach (var (g, id) in kv.Value) if (id == target.FileId && (target.Guid == null || g == target.Guid)) return kv.Key;
        return null;
    }

    readonly Dictionary<UnityObject, long> instanceOf = new();

    /// <summary>Each prefab instance's root GameObject (copies of nested instances' roots too) → its source prefab's
    /// project path: the root names its prefab in Kettle's data, so the editor picks the instance as one unit.</summary>
    public readonly Dictionary<UnityObject, string> InstanceRoots = new();

    void Instantiate(UnityObject inst, Assembled source, ConvertReport report, string sourcePath)
    {
        long p = inst.FileId;
        var copies = new Dictionary<long, UnityObject>();   // source ID → copy
        foreach (var o in source.Objects)
        {
            var c = o.Clone(p ^ o.FileId);
            copies[o.FileId] = c;
        }
        // local references inside the copies point at the copies
        foreach (var c in copies.Values) Remap(c.Body, id => copies.ContainsKey(id) ? p ^ id : id);

        UnityObject Target(UnityRef t)
        {
            if (t.IsNone) return null;
            foreach (var o in source.Objects)
                foreach (var (g, id) in source.origins[o])
                    if (id == t.FileId && (t.Guid == null || g == t.Guid)) return copies[o.FileId];
            return null;
        }

        var mod = inst.Body["m_Modification"];
        var removed = new HashSet<UnityObject>();
        foreach (var key in new[] { "m_RemovedComponents", "m_RemovedGameObjects" })
            if (mod?[key] is YSeq rs) foreach (var r in rs.Items) if (Target(UnityRef.Of(r)) is UnityObject t) removed.Add(t);
        if (mod?["m_Modifications"] is YSeq mods)
            foreach (var m in mods.Items)
            {
                var t = Target(UnityRef.Of(m["target"]));
                string path = m["propertyPath"]?.Text;
                if (t == null || path == null) continue;
                var objRef = UnityRef.Of(m["objectReference"]);
                YNode value;
                if (!objRef.IsNone) { var vm = new YMap(); vm.Items.Add(new("fileID", new YScalar(objRef.FileId.ToString(CultureInfo.InvariantCulture)))); if (objRef.Guid != null) vm.Items.Add(new("guid", new YScalar(objRef.Guid))); value = vm; }
                else value = new YScalar(m["value"]?.Text ?? "");
                if (!SetPath(t.Body, path, value)) report.Skip("prefab override", $"{t.Type}.{path}");
            }

        // the copied root goes under the instance's parent
        var parent = UnityRef.Of(mod?["m_TransformParent"]);
        var rootsHere = new List<UnityObject>();
        foreach (var o in source.Objects)
        {
            var c = copies[o.FileId];
            if (removed.Contains(c)) continue;
            if (c.ClassId is 4 or 224 && UnityRef.Of(c.Body["m_Father"]).IsNone)
            {
                var f = new YMap(); f.Items.Add(new("fileID", new YScalar(parent.FileId.ToString(CultureInfo.InvariantCulture))));
                c.Body.Set("m_Father", f);
                if (sourcePath != null && copies.TryGetValue(UnityRef.Of(o.Body["m_GameObject"]).FileId, out var root)) rootsHere.Add(root);
            }
            if (source.InstanceRoots.TryGetValue(o, out string nested)) InstanceRoots[c] = nested;   // a nested instance's root keeps its own
            var from = new List<(string, long)> { (File.Guid, c.FileId) };
            from.AddRange(source.origins[o]);
            Add(c, from);
            instanceOf[c] = p;
        }
        foreach (var root in rootsHere) if (!removed.Contains(root)) InstanceRoots[root] = sourcePath;
    }

    /// <summary>Rewrites every in-file reference (<c>{fileID: n}</c> with no GUID).</summary>
    static void Remap(YNode n, Func<long, long> map)
    {
        switch (n)
        {
            case YMap m:
                if (m["fileID"] is YScalar fid && m["guid"] == null && m.Count <= 2)
                {
                    long id = fid.Long();
                    if (id != 0) m.Set("fileID", new YScalar(map(id).ToString(CultureInfo.InvariantCulture)));
                    return;
                }
                foreach (var kv in m.Items) Remap(kv.Value, map);
                break;
            case YSeq s:
                foreach (var i in s.Items) Remap(i, map);
                break;
        }
    }

    /// <summary>Sets a property path as Unity's overrides name it: <c>m_LocalPosition.x</c>,
    /// <c>m_Materials.Array.data[0]</c>, <c>list.Array.size</c>.</summary>
    public static bool SetPath(YMap body, string path, YNode value)
    {
        var parts = path.Split('.');
        YNode node = body;
        for (int i = 0; i < parts.Length; i++)
        {
            string part = parts[i];
            bool last = i == parts.Length - 1;
            if (part == "Array" && i + 1 < parts.Length)
            {
                if (node is not YSeq seq) return false;
                string next = parts[++i];
                if (next == "size")
                {
                    int size = (int)value.Long();
                    while (seq.Items.Count > size) seq.Items.RemoveAt(seq.Items.Count - 1);
                    while (seq.Items.Count < size) seq.Items.Add(seq.Items.Count > 0 ? YamlCopy.Of(seq.Items[^1]) : new YScalar(""));
                    return true;
                }
                if (!next.StartsWith("data[", StringComparison.Ordinal)) return false;
                int index = int.Parse(next.AsSpan(5, next.Length - 6), CultureInfo.InvariantCulture);
                while (seq.Items.Count <= index) seq.Items.Add(seq.Items.Count > 0 ? YamlCopy.Of(seq.Items[^1]) : new YScalar(""));
                if (i == parts.Length - 1) { seq.Items[index] = value; return true; }
                node = seq.Items[index];
                continue;
            }
            if (node is not YMap map) return false;
            if (last) { map.Set(part, value); return true; }
            var child = map[part];
            if (child == null || child is YScalar)
            {
                // a list comes next ("x.Array…") or a nested struct
                child = i + 1 < parts.Length && parts[i + 1] == "Array" ? new YSeq() : new YMap();
                map.Set(part, child);
            }
            node = child;
        }
        return false;
    }
}
