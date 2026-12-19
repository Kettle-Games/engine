using System.Text;
using System.Text.Json;

namespace Kettle;

/// <summary>
/// The scene file: Kettle's JSON document (root docs/Formats.md) at version 2, the merge-friendly native shape.
/// One block per object, depth-first in sibling order; stable string IDs; references carry the ID and the last path,
/// so either repairs the other. Every file carries its version, and older versions are upgraded step by step.
/// <code>
/// {"$id": "6f1c9a2be0d34a17", "name": "Ground", "parent": {"$ref": "…", "path": "World"}, "components": [
///   {"$type": "Transform", "$id": "…", "scale": [40, 1, 40]}
/// ]},
/// </code>
/// </summary>
public static class SceneFormat
{
    public const int Version = 2;
    const int Columns = 120;

    /// <summary>Format upgrades: each turns a document of version N into N+1. Version 1 is the Unity-shaped document;
    /// moving it to 2 is the converter's job (milestone 13), so it has no step here.</summary>
    public static readonly FormatUpgrades Upgrades = MakeUpgrades();

    static FormatUpgrades MakeUpgrades()
    {
        var u = new FormatUpgrades("scene", Version);
        u.Refuse(1, "the Unity-shaped document; the converter brings it over (milestone 13)");
        return u;
    }

    public sealed class ReadReport
    {
        public readonly List<string> Repairs = new();
        public int UpgradedFrom;
    }

    public static SceneData Load(string path, ReadReport report = null) => Read(File.ReadAllBytes(path), path, report);

    public static SceneData Read(string json, string sourceName = "scene", ReadReport report = null)
        => Read(Encoding.UTF8.GetBytes(json), sourceName, report);

    public static SceneData Read(ReadOnlySpan<byte> utf8, string sourceName = "scene", ReadReport report = null)
    {
        report ??= new ReadReport();
        Value doc;
        try { doc = Value.ParseUtf8(utf8); }
        catch (JsonException e) { throw new FormatException($"{sourceName}: not valid JSON ({e.Message})"); }
        if (doc.Get("kettle")?.Kind != ValueKind.String || doc.Get("kettle").AsString != "scene")
            throw new FormatException($"{sourceName}: not a Kettle scene (expected \"kettle\": \"scene\")");
        doc = Upgrades.Upgrade(doc, sourceName, out report.UpgradedFrom);

        var scene = new SceneData { Name = doc.Get("name")?.Kind == ValueKind.String ? doc.Get("name").AsString : Path.GetFileNameWithoutExtension(sourceName) };
        var objects = doc.Get("objects");
        if (objects == null || objects.Kind != ValueKind.Array) throw new FormatException($"{sourceName}: no \"objects\" list");
        var seen = new HashSet<ObjectId>();
        // paths of the objects read so far, made only when an ID needs repairing by its path
        Dictionary<string, ObjectData> byPath = null;
        Dictionary<string, ObjectData> Paths()
        {
            if (byPath != null) return byPath;
            byPath = new Dictionary<string, ObjectData>();
            foreach (var x in scene.Objects) byPath.TryAdd(scene.PathOf(x.Id), x);
            return byPath;
        }
        Func<Dictionary<string, ObjectData>> paths = Paths;
        int index = 0;
        foreach (var ov in objects.Items)
        {
            int at = index++;
            string Where() => $"{sourceName}: objects[{at}]";
            if (ov.Kind != ValueKind.Object) throw new FormatException(Where() + " is not an object");
            var o = new ObjectData { Id = ReadId(ov.Get("$id"), sourceName, at, -1) };
            if (!seen.Add(o.Id)) throw new FormatException($"{Where()}: ID {o.Id} used twice");
            Value parent = null;
            for (int i = 0; i < ov.Count; i++)
            {
                var m = new KeyValuePair<string, Value>(ov.KeyAt(i), ov[i]);
                switch (m.Key)
                {
                    case "$id": break;
                    case "name": o.Name = m.Value.AsString; break;
                    case "parent": parent = m.Value; break;
                    case "components" when m.Value.Kind == ValueKind.Array:
                        for (int ci = 0; ci < m.Value.Count; ci++) o.Components.Add(ReadComponent(m.Value[ci], sourceName, at, ci, seen));
                        break;
                    default: o.Extra.Add(m); break;
                }
            }
            // Objects are depth-first, so the parent is already placed. An unknown parent ID is repaired by its path.
            if (parent != null) o.Parent = ResolveRef(scene, parent, $"{Where()} ({o.Name}).parent", report, paths);
            scene.Insert(o, -1);
            byPath?.TryAdd(scene.PathOf(o.Id), o);
        }
        // References in fields: an unknown ID is repaired by its path (the path itself is refreshed on save).
        foreach (var o in scene.Objects)
            foreach (var c in o.Components)
                for (int i = 0; i < c.Fields.Count; i++)
                {
                    var fixedValue = RepairRefs(scene, c.Fields[i].Value, sourceName, o, c, c.Fields[i].Key, report, paths);
                    if (!ReferenceEquals(fixedValue, c.Fields[i].Value)) c.Fields[i] = new(c.Fields[i].Key, fixedValue);
                }
        return scene;
    }

    static Value RepairRefs(SceneData scene, Value v, string source, ObjectData o, ComponentData c, string field, ReadReport report, Func<Dictionary<string, ObjectData>> byPath)
    {
        if (v.IsRef)
        {
            if (v.RefPath == null || scene.Contains(v.RefId)) return v;
            string where = $"{source}: {o.Name}.{c.Type}.{field}";
            if (byPath().TryGetValue(v.RefPath, out var found))
            {
                report.Repairs.Add($"{where}: unknown ID {v[0].AsString}, repaired by path \"{v.RefPath}\" → {found.Id}");
                return Value.Ref(found.Id, v.RefPath);
            }
            report.Repairs.Add($"{where}: reference to {v[0].AsString} (\"{v.RefPath}\") finds nothing; kept as it is");
            return v;
        }
        if (v.Kind == ValueKind.Array)
        {
            Value[] items = null;
            for (int i = 0; i < v.Count; i++)
            {
                var x = RepairRefs(scene, v[i], source, o, c, field, report, byPath);
                if (!ReferenceEquals(x, v[i])) { items ??= v.Items.ToArray(); items[i] = x; }
            }
            return items == null ? v : Value.Array(items);
        }
        return v;
    }

    /// <summary>Refreshes the path stored beside each reference's ID, so the file keeps both up to date.</summary>
    static Value RefreshPaths(SceneData scene, Value v, Func<ObjectId, string> assetPath)
    {
        if (v.IsAsset && assetPath != null)
        {
            string p = assetPath(v.AssetId);
            return p == null || p == v.AssetPath ? v : Value.Asset(v.AssetId, p);
        }
        if (v.IsRef)
        {
            var id = v.RefId;
            if (!scene.Contains(id)) return v;
            string path = scene.PathOf(id);
            return path == v.RefPath ? v : Value.Ref(id, path);
        }
        if (v.Kind == ValueKind.Array)
        {
            Value[] items = null;
            for (int i = 0; i < v.Count; i++)
            {
                var x = RefreshPaths(scene, v[i], assetPath);
                if (!ReferenceEquals(x, v[i])) { items ??= v.Items.ToArray(); items[i] = x; }
            }
            return items == null ? v : Value.Array(items);
        }
        return v;
    }

    static ObjectId ResolveRef(SceneData scene, Value r, string where, ReadReport report, Func<Dictionary<string, ObjectData>> byPath)
    {
        if (!r.IsRef) throw new FormatException($"{where}: expected {{\"$ref\": id, \"path\": …}}, got {r.ToJson()}");
        var id = r.RefId;
        if (scene.Contains(id)) return id;
        string path = r.RefPath;
        if (path != null && byPath().TryGetValue(path, out var found))
        {
            report.Repairs.Add($"{where}: unknown ID {r[0].AsString}, repaired by path \"{path}\" → {found.Id}");
            return found.Id;
        }
        throw new FormatException($"{where}: neither the ID {r[0].AsString} nor the path \"{path}\" finds an earlier object (objects are written depth-first)");
    }

    static string Where(string source, int obj, int comp) => comp < 0 ? $"{source}: objects[{obj}]" : $"{source}: objects[{obj}].components[{comp}]";

    static ComponentData ReadComponent(Value cv, string source, int obj, int comp, HashSet<ObjectId> seen)
    {
        if (cv.Kind != ValueKind.Object) throw new FormatException(Where(source, obj, comp) + " is not an object");
        var c = new ComponentData();
        for (int i = 0; i < cv.Count; i++)
        {
            string key = cv.KeyAt(i);
            switch (key)
            {
                case "$type": c.Type = cv[i].AsString; break;
                case "$id": c.Id = ReadId(cv[i], source, obj, comp); break;
                case "$name": c.Name = cv[i].AsString; break;
                default:
                    if (key.StartsWith('$')) throw new FormatException($"{Where(source, obj, comp)}: unknown format key {key}");
                    c.Fields.Add(new(key, cv[i]));
                    break;
            }
        }
        if (string.IsNullOrEmpty(c.Type)) throw new FormatException(Where(source, obj, comp) + ": no $type");
        if (c.Id.IsNone) throw new FormatException(Where(source, obj, comp) + ": no $id");
        if (!seen.Add(c.Id)) throw new FormatException($"{Where(source, obj, comp)}: ID {c.Id} used twice");
        return c;
    }

    static ObjectId ReadId(Value v, string source, int obj, int comp)
    {
        if (v == null || v.Kind != ValueKind.String || !ObjectId.TryParse(v.AsString, out var id))
            throw new FormatException($"{Where(source, obj, comp)}.$id: expected a 16-hex-digit ID string, got {v?.ToJson() ?? "nothing"}");
        return id;
    }

    // ---- writing ----

    public static void Save(SceneData scene, string path, Func<ObjectId, string> assetPath = null)
    {
        string text = Write(scene, assetPath);
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path))!);
        string tmp = path + ".tmp";
        File.WriteAllText(tmp, text);
        File.Move(tmp, path, overwrite: true);
    }

    public static string Write(SceneData scene, Func<ObjectId, string> assetPath = null)
    {
        var sb = new StringBuilder();
        sb.Append("{\n  \"kettle\": \"scene\",\n  \"version\": ").Append(Version).Append(",\n  \"name\": ");
        Value.WriteString(sb, scene.Name ?? "");
        sb.Append(",\n  \"objects\": [\n");
        bool first = true;
        foreach (var o in scene.DepthFirst())
        {
            if (!first) sb.Append(",\n");
            first = false;
            WriteObject(sb, scene, o, assetPath);
        }
        sb.Append(first ? "" : "\n").Append("  ]\n}\n");
        return sb.ToString();
    }

    static void WriteObject(StringBuilder sb, SceneData scene, ObjectData o, Func<ObjectId, string> assetPath)
    {
        sb.Append("    {\"$id\": \"").Append(o.Id).Append("\", \"name\": ");
        Value.WriteString(sb, o.Name);
        if (!o.Parent.IsNone)
        {
            sb.Append(", \"parent\": ");
            Value.Ref(o.Parent, scene.PathOf(o.Parent)).WriteJson(sb);
        }
        foreach (var m in o.Extra) { sb.Append(", "); Value.WriteString(sb, m.Key); sb.Append(": "); m.Value.WriteJson(sb); }
        if (o.Components.Count == 0) { sb.Append(", \"components\": []}"); return; }
        sb.Append(", \"components\": [\n");
        for (int i = 0; i < o.Components.Count; i++)
        {
            WriteComponent(sb, scene, o.Components[i], assetPath);
            sb.Append(i + 1 < o.Components.Count ? ",\n" : "\n");
        }
        sb.Append("    ]}");
    }

    static void WriteComponent(StringBuilder sb, SceneData scene, ComponentData c, Func<ObjectId, string> assetPath)
    {
        const string indent = "      ";
        var line = new StringBuilder();
        line.Append("{\"$type\": ");
        Value.WriteString(line, c.Type);
        line.Append(", \"$id\": \"").Append(c.Id).Append('"');
        if (c.Name != null) { line.Append(", \"$name\": "); Value.WriteString(line, c.Name); }
        int head = line.Length;
        var fields = c.Fields.Select(f => new KeyValuePair<string, Value>(f.Key, RefreshPaths(scene, f.Value, assetPath))).ToList();
        foreach (var f in fields) { line.Append(", "); Value.WriteString(line, f.Key); line.Append(": "); f.Value.WriteJson(line); }
        line.Append('}');
        if (indent.Length + line.Length <= Columns) { sb.Append(indent).Append(line); return; }
        // Too long for one line: one field per line, so a change is still a one-line diff.
        sb.Append(indent).Append(line, 0, head);
        foreach (var f in fields)
        {
            sb.Append(",\n").Append(indent).Append("  ");
            Value.WriteString(sb, f.Key);
            sb.Append(": ");
            f.Value.WriteJson(sb);
        }
        sb.Append('}');
    }
}

/// <summary>Step-by-step upgrades for one kind of Kettle file: version N → N+1 until current. A file newer than the
/// engine, or one with no upgrade path, is refused with the reason.</summary>
public sealed class FormatUpgrades
{
    readonly string kind;
    public readonly int Current;
    readonly Dictionary<int, Func<Value, Value>> steps = new();
    readonly Dictionary<int, string> refusals = new();

    public FormatUpgrades(string kind, int current) { this.kind = kind; Current = current; }

    public void Add(int from, Func<Value, Value> upgrade) => steps[from] = upgrade;
    public void Refuse(int from, string reason) => refusals[from] = reason;

    public Value Upgrade(Value doc, string source, out int from)
    {
        var v = doc.Get("version");
        from = v?.Kind == ValueKind.Number ? (int)v.AsNumber : 0;
        if (from > Current) throw new FormatException($"{source}: {kind} format version {from} is newer than this engine's ({Current})");
        int version = from;
        while (version < Current)
        {
            if (refusals.TryGetValue(version, out var why)) throw new FormatException($"{source}: {kind} format version {version}: {why}");
            if (!steps.TryGetValue(version, out var step)) throw new FormatException($"{source}: no upgrade for {kind} format version {version}");
            doc = step(doc);
            version++;
            var members = doc.Members.Select(m => m.Key == "version" ? new KeyValuePair<string, Value>("version", Value.Of(version)) : m).ToList();
            doc = Value.Object(members);
        }
        return doc;
    }
}
