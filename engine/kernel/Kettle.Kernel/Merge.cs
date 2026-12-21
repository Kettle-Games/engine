namespace Kettle.Kernel;

/// <summary>One property both sides changed differently: what it was, and each side's value. A missing value (null)
/// means the property wasn't authored; for "(object)" and "(component)" it means deleted.</summary>
public sealed record Conflict(string File, ObjectId Object, string Path, ObjectId Component, string Type, string Property,
    Value Base, Value Ours, Value Theirs)
{
    public string Where => Component.IsNone ? $"{Path}{(Property == "(object)" ? "" : "." + Property)}" : $"{Path}.{Type}{(Property == "(component)" ? "" : "." + Property)}";

    public Value ToValue() => Value.Object(
        ("file", Value.Of(File)), ("object", Value.Of(Object.ToString())), ("path", Value.Of(Path)),
        ("component", Component.IsNone ? Value.Null : Value.Of(Component.ToString())), ("type", Type == null ? Value.Null : Value.Of(Type)),
        ("property", Value.Of(Property)), ("base", Base ?? Value.Null), ("ours", Ours ?? Value.Null), ("theirs", Theirs ?? Value.Null));

    public static Conflict FromValue(Value v)
    {
        static Value N(Value x) => x == null || x.IsNull ? null : x;
        var c = v.Get("component");
        return new Conflict(v.Get("file").AsString, ObjectId.Parse(v.Get("object").AsString), v.Get("path").AsString,
            c == null || c.IsNull ? ObjectId.None : ObjectId.Parse(c.AsString), v.Get("type") is { IsNull: false } t ? t.AsString : null,
            v.Get("property").AsString, N(v.Get("base")), N(v.Get("ours")), N(v.Get("theirs")));
    }

    public override string ToString() => $"{Where}: base {Show(Base)}, ours {Show(Ours)}, theirs {Show(Theirs)}";
    static string Show(Value v) => v == null ? "(none)" : v.ToJson();
}

/// <summary>
/// Three-way merges of Kettle's files. Scenes and prefabs merge by object and component ID, each property on its own:
/// a change on one side is taken; the same change on both sides is fine; different changes to the same property of
/// the same object are a <see cref="Conflict"/> (the result keeps ours, and the conflict says what theirs was). Other
/// JSON files merge by key (arrays of objects with "$id" by ID, other arrays whole). Order: ours, with theirs' new
/// things placed after what precedes them on their side.
/// </summary>
public static class Merge
{
    public sealed record Result(string Text, List<Conflict> Conflicts, bool Merged);

    /// <summary>Merges one file's three versions (null = the file didn't exist on that side). Merged is false when
    /// the file isn't something Kettle can merge (then the text is ours and it's one whole-file conflict).</summary>
    public static Result File(string path, string baseText, string ours, string theirs, Func<ObjectId, string> assetPath = null)
    {
        var conflicts = new List<Conflict>();
        if (ours == theirs) return new(ours, conflicts, true);
        if (baseText == ours) return new(theirs, conflicts, true);
        if (baseText == theirs) return new(ours, conflicts, true);
        if (ours == null || theirs == null)
        {
            conflicts.Add(new Conflict(path, ObjectId.None, path, ObjectId.None, null, "(file)", Text(baseText), Text(ours), Text(theirs)));
            return new(ours ?? theirs, conflicts, true);
        }
        try
        {
            var o = Value.ParseJson(ours);
            var t = Value.ParseJson(theirs);
            var b = baseText == null ? null : Value.ParseJson(baseText);
            string kind = o.Get("kettle")?.Kind == ValueKind.String ? o.Get("kettle").AsString : null;
            if (kind == "scene" && t.Get("kettle")?.Kind == ValueKind.String && t.Get("kettle").AsString == "scene")
            {
                var bs = baseText == null ? new SceneData() : SceneFormat.Read(baseText, path + " (base)");
                var merged = Scenes(path, bs, SceneFormat.Read(ours, path + " (ours)"), SceneFormat.Read(theirs, path + " (theirs)"), conflicts);
                return new(SceneFormat.Write(merged, assetPath), conflicts, true);
            }
            var m = Json(path, "", b, o, t, conflicts);
            return new(Pretty(m), conflicts, true);
        }
        catch (Exception e) when (e is FormatException or InvalidOperationException or System.Text.Json.JsonException)
        {
            conflicts.Add(new Conflict(path, ObjectId.None, path, ObjectId.None, null, "(file)", null, Value.Of("can't merge: " + e.Message), null));
            return new(ours, conflicts, false);
        }
    }

    static Value Text(string s) => s == null ? null : Value.Of(s.Length > 80 ? s[..80] + "…" : s);

    // ---- scenes ----

    /// <summary>Merges three versions of a scene. Conflicts are added to <paramref name="conflicts"/>.</summary>
    public static SceneData Scenes(string file, SceneData b, SceneData o, SceneData t, List<Conflict> conflicts)
    {
        var result = new SceneData { Name = Pick3(b.Name, o.Name, t.Name, out bool nameClash) };
        if (nameClash) conflicts.Add(new Conflict(file, ObjectId.None, "(scene)", ObjectId.None, null, "name", Value.Of(b.Name), Value.Of(o.Name), Value.Of(t.Name)));

        // which objects survive, and their own properties
        var ids = new List<ObjectId>();
        foreach (var x in o.DepthFirst()) ids.Add(x.Id);
        foreach (var x in t.DepthFirst()) if (!o.Contains(x.Id)) ids.Add(x.Id);
        foreach (var x in b.DepthFirst()) if (!o.Contains(x.Id) && !t.Contains(x.Id)) ids.Add(x.Id);
        var made = new Dictionary<ObjectId, ObjectData>();
        string PathOf(ObjectId id) => o.Contains(id) ? o.PathOf(id) : t.Contains(id) ? t.PathOf(id) : b.PathOf(id);

        foreach (var id in ids)
        {
            var bo = b.Get(id); var oo = o.Get(id); var to = t.Get(id);
            if (oo == null && to == null) continue;                    // deleted on both, or on one side and never on the other
            if (bo != null && (oo == null || to == null))
            {
                var kept = oo ?? to;
                if (SameObject(bo, kept)) continue;                     // deleted on one side, untouched on the other: deleted
                conflicts.Add(new Conflict(file, id, PathOf(id), ObjectId.None, null, "(object)", Value.Of("present"),
                    oo == null ? null : Value.Of("changed"), to == null ? null : Value.Of("changed")));
                // keep the changed one (nothing is lost); fall through with the missing side treated as unchanged
                if (oo == null) oo = bo; else to = bo;
            }
            var m = new ObjectData { Id = id };
            if (bo == null && (oo == null || to == null))
            {
                var only = oo ?? to;                                     // added on one side
                m.Name = only.Name; m.Parent = only.Parent;
                foreach (var c in only.Components) m.Components.Add(c.Clone());
                m.Extra.AddRange(only.Extra);
                made[id] = m;
                continue;
            }
            bo ??= new ObjectData { Id = id, Name = null };              // added on both: merge against nothing
            string path = PathOf(id);
            m.Name = Pick3(bo.Name, oo.Name, to.Name, out bool clash);
            if (clash) conflicts.Add(new Conflict(file, id, path, ObjectId.None, null, "name", Value.Of(bo.Name), Value.Of(oo.Name), Value.Of(to.Name)));
            m.Parent = Pick3(bo.Parent, oo.Parent, to.Parent, out clash);
            if (clash) conflicts.Add(new Conflict(file, id, path, ObjectId.None, null, "parent", Ref(b, bo.Parent), Ref(o, oo.Parent), Ref(t, to.Parent)));
            m.Extra.AddRange(Members(file, id, path, ObjectId.None, null, bo.Extra, oo.Extra, to.Extra, conflicts));
            MergeComponents(file, path, bo, oo, to, m, conflicts);
            made[id] = m;
        }

        // parents that are gone or would make a loop: ours, else theirs, else the root
        foreach (var m in made.Values)
        {
            if (!m.Parent.IsNone && !made.ContainsKey(m.Parent))
            {
                var fallback = o.Get(m.Id)?.Parent is { IsNone: false } op && made.ContainsKey(op) ? op
                    : t.Get(m.Id)?.Parent is { IsNone: false } tp && made.ContainsKey(tp) ? tp : ObjectId.None;
                conflicts.Add(new Conflict(file, m.Id, PathOf(m.Id), ObjectId.None, null, "parent", Ref(b, b.Get(m.Id)?.Parent ?? default),
                    Ref(o, o.Get(m.Id)?.Parent ?? default), Ref(t, t.Get(m.Id)?.Parent ?? default)));
                m.Parent = fallback;
            }
        }
        foreach (var m in made.Values)
        {
            var seen = new HashSet<ObjectId> { m.Id };
            for (var p = m.Parent; !p.IsNone; p = made[p].Parent)
                if (!seen.Add(p)) { m.Parent = o.Get(m.Id)?.Parent is { } op && made.ContainsKey(op) && !Loops(made, m.Id, op) ? op : ObjectId.None; break; }
        }

        // order: each parent's children (and the roots) in ours' order, theirs' additions after their predecessor, and
        // what theirs moved (and ours didn't) moved; one moved both ways keeps ours' place and is an "(order)" conflict
        var children = new Dictionary<ObjectId, List<ObjectId>>();
        foreach (var m in made.Values) { if (!children.TryGetValue(m.Parent, out var l)) children[m.Parent] = l = new(); l.Add(m.Id); }
        void Place(ObjectId parent)
        {
            if (!children.TryGetValue(parent, out var mine)) return;
            List<ObjectId> bs = Siblings(b, parent), os = Siblings(o, parent), ts = Siblings(t, parent);
            var order = Order3(mine, bs, os, ts, id => conflicts.Add(new Conflict(file, id, PathOf(id), ObjectId.None, null, "(order)",
                Value.Of(bs.IndexOf(id)), Value.Of(os.IndexOf(id)), Value.Of(ts.IndexOf(id)))));
            foreach (var id in order)
            {
                result.Insert(made[id], -1);
                Place(id);
            }
        }
        Place(ObjectId.None);
        return result;
    }

    static bool Loops(Dictionary<ObjectId, ObjectData> made, ObjectId id, ObjectId parent)
    {
        for (var p = parent; !p.IsNone; p = made.TryGetValue(p, out var x) ? x.Parent : ObjectId.None) if (p == id) return true;
        return false;
    }

    static List<ObjectId> Siblings(SceneData s, ObjectId parent) => parent.IsNone ? s.Roots : s.Get(parent)?.Children ?? new List<ObjectId>();

    static Value Ref(SceneData s, ObjectId id) => id.IsNone ? Value.Of("(root)") : Value.Ref(id, s.Get(id) != null ? s.PathOf(id) : null);

    static void MergeComponents(string file, string path, ObjectData bo, ObjectData oo, ObjectData to, ObjectData m, List<Conflict> conflicts)
    {
        var ids = new List<ObjectId>();
        foreach (var c in oo.Components) ids.Add(c.Id);
        foreach (var c in to.Components) if (oo.GetComponent(c.Id) == null) ids.Add(c.Id);
        var made = new Dictionary<ObjectId, ComponentData>();
        foreach (var id in ids)
        {
            var bc = bo.GetComponent(id); var oc = oo.GetComponent(id); var tc = to.GetComponent(id);
            if (bc != null && (oc == null || tc == null))
            {
                var kept = oc ?? tc;
                if (SameComponent(bc, kept)) continue;                  // removed on one side, untouched on the other
                conflicts.Add(new Conflict(file, m.Id, path, id, bc.Type, "(component)", Value.Of("present"),
                    oc == null ? null : Value.Of("changed"), tc == null ? null : Value.Of("changed")));
                if (oc == null) oc = bc; else tc = bc;
            }
            if (bc == null && (oc == null || tc == null)) { made[id] = (oc ?? tc).Clone(); continue; }
            bc ??= new ComponentData { Id = id, Type = oc.Type };
            var mc = new ComponentData { Id = id, Type = oc.Type, Name = Pick3(bc.Name, oc.Name, tc.Name, out bool clash) };
            if (clash) conflicts.Add(new Conflict(file, m.Id, path, id, oc.Type, "$name", Value.Of(bc.Name), Value.Of(oc.Name), Value.Of(tc.Name)));
            mc.Fields.AddRange(Members(file, m.Id, path, id, oc.Type, bc.Fields, oc.Fields, tc.Fields, conflicts));
            made[id] = mc;
        }
        foreach (var id in Order(made.Keys.ToList(), oo.Components.Select(c => c.Id).ToList(), to.Components.Select(c => c.Id).ToList()))
            m.Components.Add(made[id]);
    }

    /// <summary>Key–value members (component fields, object extras), each merged on its own.</summary>
    static List<KeyValuePair<string, Value>> Members(string file, ObjectId obj, string path, ObjectId comp, string type,
        List<KeyValuePair<string, Value>> b, List<KeyValuePair<string, Value>> o, List<KeyValuePair<string, Value>> t, List<Conflict> conflicts)
    {
        static Value Get(List<KeyValuePair<string, Value>> l, string k) { foreach (var p in l) if (p.Key == k) return p.Value; return null; }
        var keys = o.Select(p => p.Key).ToList();
        foreach (var p in t) if (!keys.Contains(p.Key)) keys.Add(p.Key);
        foreach (var p in b) if (!keys.Contains(p.Key)) keys.Add(p.Key);
        var values = new Dictionary<string, Value>();
        foreach (var k in keys)
        {
            Value bv = Get(b, k), ov = Get(o, k), tv = Get(t, k);
            var v = Pick3(bv, ov, tv, out bool clash, Value.Same);
            if (clash) conflicts.Add(new Conflict(file, obj, path, comp, type, k, bv, ov, tv));
            if (v != null) values[k] = v;
        }
        var order = Order(values.Keys.ToList(), o.Select(p => p.Key).ToList(), t.Select(p => p.Key).ToList());
        return order.Select(k => new KeyValuePair<string, Value>(k, values[k])).ToList();
    }

    /// <summary>The three-way rule: one side changed → that side; both the same → it; both differently → ours, and a clash.</summary>
    static T Pick3<T>(T b, T o, T t, out bool clash, Func<T, T, bool> same = null)
    {
        same ??= EqualityComparer<T>.Default.Equals;
        clash = false;
        if (same(o, t)) return o;
        if (same(b, o)) return t;
        if (same(b, t)) return o;
        clash = true;
        return o;
    }

    /// <summary>Puts <paramref name="items"/> in ours' order; items only theirs has go right after the nearest item
    /// before them in theirs' order (or first); anything else last.</summary>
    static List<T> Order<T>(List<T> items, List<T> ours, List<T> theirs)
    {
        var set = new HashSet<T>(items);
        var list = new List<T>();
        foreach (var x in ours) if (set.Contains(x) && !list.Contains(x)) list.Add(x);
        for (int i = 0; i < theirs.Count; i++)
        {
            var x = theirs[i];
            if (!set.Contains(x) || list.Contains(x)) continue;
            int at = 0;
            for (int j = i - 1; j >= 0; j--) { int k = list.IndexOf(theirs[j]); if (k >= 0) { at = k + 1; break; } }
            list.Insert(at, x);
        }
        foreach (var x in items) if (!list.Contains(x)) list.Add(x);
        return list;
    }

    /// <summary>A three-way order: ours', with each item theirs added, or moved where ours didn't, placed after its
    /// nearest predecessor on their side that ours left in place (or first). An item both moved to different places
    /// stays where ours put it and is reported to <paramref name="clash"/>.</summary>
    static List<T> Order3<T>(List<T> items, List<T> b, List<T> o, List<T> t, Action<T> clash)
    {
        var set = new HashSet<T>(items);
        var list = new List<T>();
        var placed = new HashSet<T>();
        foreach (var x in o) if (set.Contains(x) && placed.Add(x)) list.Add(x);
        var movedO = Moved(b, o);
        var movedT = Moved(b, t);
        for (int i = 0; i < t.Count; i++)
        {
            var x = t[i];
            if (!set.Contains(x)) continue;
            if (placed.Contains(x))
            {
                if (!movedT.Contains(x)) continue;                       // where ours has it
                if (movedO.Contains(x))
                {
                    if (!Equals(Before(o, x, placed), Before(t, x, placed))) clash(x);   // the same move on both sides is fine
                    continue;
                }
                list.Remove(x);
            }
            // new on their side, or moved by them alone: after its nearest predecessor there that ours left in place
            // (one ours moved is no landmark), or first
            int at = 0;
            for (int j = i - 1; j >= 0; j--)
            {
                if (movedO.Contains(t[j]) || !placed.Contains(t[j])) continue;
                at = list.IndexOf(t[j]) + 1;
                break;
            }
            list.Insert(at, x);
            placed.Add(x);
        }
        foreach (var x in items) if (placed.Add(x)) list.Add(x);
        return list;
    }

    /// <summary>The nearest item before <paramref name="x"/> in <paramref name="side"/> that's also in <paramref name="kept"/>.</summary>
    static T Before<T>(List<T> side, T x, HashSet<T> kept)
    {
        for (int j = side.IndexOf(x) - 1; j >= 0; j--) if (kept.Contains(side[j])) return side[j];
        return default;
    }

    /// <summary>What a side moved: of the items both it and the base have, those outside the longest run they keep in
    /// the base's order (a longest increasing subsequence of base positions: n log n, for scenes with thousands of roots).</summary>
    static HashSet<T> Moved<T>(List<T> b, List<T> side)
    {
        var at = new Dictionary<T, int>();
        for (int i = 0; i < b.Count; i++) at.TryAdd(b[i], i);
        var seq = new List<(T item, int pos)>();
        foreach (var x in side) if (at.TryGetValue(x, out int p)) seq.Add((x, p));
        // patience sorting with back links
        var tails = new List<int>();          // index into seq of the smallest tail of each length
        var prev = new int[seq.Count];
        for (int i = 0; i < seq.Count; i++)
        {
            int lo = 0, hi = tails.Count;
            while (lo < hi) { int mid = (lo + hi) / 2; if (seq[tails[mid]].pos < seq[i].pos) lo = mid + 1; else hi = mid; }
            prev[i] = lo > 0 ? tails[lo - 1] : -1;
            if (lo == tails.Count) tails.Add(i); else tails[lo] = i;
        }
        var keep = new HashSet<T>();
        for (int i = tails.Count > 0 ? tails[^1] : -1; i >= 0; i = prev[i]) keep.Add(seq[i].item);
        var moved = new HashSet<T>();
        foreach (var (x, _) in seq) if (!keep.Contains(x)) moved.Add(x);
        return moved;
    }

    public static bool SameObject(ObjectData a, ObjectData b)
    {
        if (a.Name != b.Name || a.Parent != b.Parent || a.Components.Count != b.Components.Count || !SameMembers(a.Extra, b.Extra)) return false;
        for (int i = 0; i < a.Components.Count; i++) if (!SameComponent(a.Components[i], b.Components[i])) return false;
        return true;
    }

    public static bool SameComponent(ComponentData a, ComponentData b)
        => a.Id == b.Id && a.Type == b.Type && a.Name == b.Name && SameMembers(a.Fields, b.Fields);

    static bool SameMembers(List<KeyValuePair<string, Value>> a, List<KeyValuePair<string, Value>> b)
    {
        if (a.Count != b.Count) return false;
        for (int i = 0; i < a.Count; i++) if (a[i].Key != b[i].Key || !Value.Same(a[i].Value, b[i].Value)) return false;
        return true;
    }

    // ---- other JSON ----

    static Value Json(string file, string at, Value b, Value o, Value t, List<Conflict> conflicts)
    {
        if (Value.Same(o, t)) return o;
        if (Value.Same(b, o)) return t;
        if (Value.Same(b, t)) return o;
        if (o?.Kind == ValueKind.Object && t?.Kind == ValueKind.Object && (b == null || b.Kind == ValueKind.Object))
        {
            var keys = o.Members.Select(m => m.Key).ToList();
            foreach (var m in t.Members) if (!keys.Contains(m.Key)) keys.Add(m.Key);
            if (b != null) foreach (var m in b.Members) if (!keys.Contains(m.Key)) keys.Add(m.Key);
            var vals = new Dictionary<string, Value>();
            foreach (var k in keys)
            {
                var v = Json(file, at.Length == 0 ? k : at + "." + k, b?.Get(k), o.Get(k), t.Get(k), conflicts);
                if (v != null) vals[k] = v;
            }
            var order = Order(vals.Keys.ToList(), o.Members.Select(m => m.Key).ToList(), t.Members.Select(m => m.Key).ToList());
            return Value.Object(order.Select(k => new KeyValuePair<string, Value>(k, vals[k])).ToList());
        }
        if (o?.Kind == ValueKind.Array && t?.Kind == ValueKind.Array && ById(o) && ById(t) && (b == null || b.Kind == ValueKind.Array && ById(b)))
        {
            static string Key(Value v) => v.Get("$id").AsString;
            Value Find(Value arr, string id) => arr?.Items.FirstOrDefault(x => Key(x) == id);
            var ids = o.Items.Select(Key).ToList();
            foreach (var x in t.Items) if (!ids.Contains(Key(x))) ids.Add(Key(x));
            var vals = new Dictionary<string, Value>();
            foreach (var id in ids)
            {
                var v = Json(file, $"{at}[{id}]", Find(b, id), Find(o, id), Find(t, id), conflicts);
                if (v != null) vals[id] = v;
            }
            var order = Order(vals.Keys.ToList(), o.Items.Select(Key).ToList(), t.Items.Select(Key).ToList());
            return Value.Array(order.Select(id => vals[id]));
        }
        conflicts.Add(new Conflict(file, ObjectId.None, at.Length == 0 ? "(file)" : at, ObjectId.None, null, at.Length == 0 ? "(file)" : at, b, o, t));
        return o;
    }

    static bool ById(Value arr) => arr.Count > 0 && arr.Items.All(x => x.Kind == ValueKind.Object && x.Get("$id")?.Kind == ValueKind.String);

    /// <summary>JSON with an object's members one per line down to objects of plain values, which stay on one line
    /// (the style of Kettle's own files).</summary>
    public static string Pretty(Value v)
    {
        var sb = new System.Text.StringBuilder();
        Write(sb, v, 0);
        return sb.Append('\n').ToString();
    }

    static void Write(System.Text.StringBuilder sb, Value v, int depth)
    {
        bool nested = v.Kind is ValueKind.Object or ValueKind.Array && v.Count > 0
            && (depth == 0 || (v.Kind == ValueKind.Object ? v.Members.Any(m => m.Value.Kind is ValueKind.Object or ValueKind.Array) : v.Items.Any(x => x.Kind == ValueKind.Object)));
        if (!nested) { v.WriteJson(sb); return; }
        string pad = new(' ', (depth + 1) * 2);
        bool obj = v.Kind == ValueKind.Object;
        sb.Append(obj ? "{\n" : "[\n");
        int i = 0;
        foreach (var item in obj ? v.Members : v.Items.Select(x => new KeyValuePair<string, Value>(null, x)))
        {
            sb.Append(pad);
            if (obj) { Value.WriteString(sb, item.Key); sb.Append(": "); }
            Write(sb, item.Value, depth + 1);
            sb.Append(++i < v.Count ? ",\n" : "\n");
        }
        sb.Append(new string(' ', depth * 2)).Append(obj ? '}' : ']');
    }

}
