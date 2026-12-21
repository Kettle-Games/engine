using System.Text;
namespace Kettle.Kernel;

/// <summary>
/// What changed between two versions of a scene: as the commands that turn one into the other (so a file that changed
/// on disk — get latest, a merge, a restore — reaches the open scene and the running game as ordinary, undoable edits,
/// object by object), and as plain words for the Changes panel.
/// </summary>
public static class SceneDiff
{
    /// <summary>Commands that make the open scene <paramref name="scene"/> (currently <paramref name="from"/>) equal
    /// to <paramref name="to"/>. Objects and components keep their IDs; only what differs is touched.</summary>
    public static List<Command> Commands(string scene, SceneData from, SceneData to)
    {
        var list = new List<Command>();
        var order = to.DepthFirst().ToList();

        // 1. components that leave their object (removed, or moving to another one)
        foreach (var f in from.Objects)
        {
            var t = to.Get(f.Id);
            if (t == null) continue;
            foreach (var c in f.Components)
            {
                var tc = t.GetComponent(c.Id);
                if (tc == null || tc.Type != c.Type || tc.Name != c.Name) list.Add(new RemoveComponent(scene, f.Id, c.Id));
            }
        }
        // 2. new objects, parents first (their children come one by one, below)
        var removedComponents = new HashSet<ObjectId>(list.OfType<RemoveComponent>().Select(r => r.Component));
        foreach (var t in order)
        {
            if (from.Contains(t.Id)) continue;
            var snap = new Snapshot { Id = t.Id, Name = t.Name };
            foreach (var c in t.Components)
                if (!InUse(from, c.Id) || removedComponents.Contains(c.Id)) snap.Components.Add(c.Clone());
            snap.Extra.AddRange(t.Extra);
            list.Add(new CreateObject(scene, snap, t.Parent, -1));
        }
        // 3. objects that moved to another parent (ancestors first, so no loops)
        foreach (var t in order)
        {
            var f = from.Get(t.Id);
            if (f != null && f.Parent != t.Parent) list.Add(new ReparentObject(scene, t.Id, t.Parent, -1));
        }
        // 4. objects that are gone (their surviving children have moved out by now)
        foreach (var f in from.DepthFirst())
            if (!to.Contains(f.Id) && (f.Parent.IsNone || to.Contains(f.Parent))) list.Add(new DeleteObject(scene, f.Id));
        // 5. renames, components added, fields
        foreach (var t in order)
        {
            var f = from.Get(t.Id);
            if (f == null) continue;
            if (f.Name != t.Name) list.Add(new RenameObject(scene, t.Id, t.Name));
            if (f.Active != t.Active) list.Add(new SetObjectActive(scene, t.Id, t.Active));
            for (int i = 0; i < t.Components.Count; i++)
            {
                var tc = t.Components[i];
                var fc = f.GetComponent(tc.Id);
                if (fc == null || fc.Type != tc.Type || fc.Name != tc.Name) { list.Add(new AddComponent(scene, t.Id, tc, i)); continue; }
                foreach (var field in fc.Fields)
                    if (tc.Get(field.Key) == null) list.Add(new SetField(scene, t.Id, tc.Id, field.Key, null));
                for (int j = 0; j < tc.Fields.Count; j++)
                {
                    var (k, v) = (tc.Fields[j].Key, tc.Fields[j].Value);
                    if (!Value.Same(fc.Get(k), v)) list.Add(new SetField(scene, t.Id, tc.Id, k, v, j));
                }
            }
        }
        // components that came with a new object while still in use elsewhere were left out above: add them now
        foreach (var t in order)
        {
            if (from.Contains(t.Id)) continue;
            for (int i = 0; i < t.Components.Count; i++)
                if (InUse(from, t.Components[i].Id) && !removedComponents.Contains(t.Components[i].Id))
                    list.Add(new AddComponent(scene, t.Id, t.Components[i], i));
        }
        return list;
    }

    static bool InUse(SceneData s, ObjectId component)
    {
        foreach (var o in s.Objects) foreach (var c in o.Components) if (c.Id == component) return true;
        return false;
    }

    /// <summary>Applies the commands and then puts every sibling list and component list in <paramref name="to"/>'s
    /// order, as one undoable group. Returns null when nothing differs.</summary>
    public static Entry Apply(Kernel k, string scene, SceneData to, Who who, string label)
    {
        k.BeginGroup(label, who);
        try
        {
            DoInto(k, scene, to, who);
            return k.EndGroup();
        }
        catch
        {
            if (k.InGroup) k.CancelGroup();
            throw;
        }
    }

    /// <summary>Makes the open scene's objects equal to <paramref name="to"/>'s, one command at a time (inside the
    /// caller's group). With <paramref name="only"/>, just those objects (a rewind of some objects): the others, and
    /// sibling orders among them, stay as they are.</summary>
    public static void DoInto(Kernel k, string scene, SceneData to, Who who, IReadOnlySet<ObjectId> only = null)
    {
        var from = k.Workspace.Scene(scene).Data;
        foreach (var c in Commands(scene, from, to))
            if (only == null || (c.ToValue().Get("object")?.AsString is { } id && ObjectId.TryParse(id, out var oid) && only.Contains(oid)))
                k.Do(c, who);
        // order of siblings (and of roots)
        var now = k.Workspace.Scene(scene).Data;
        foreach (var parent in new[] { ObjectId.None }.Concat(to.DepthFirst().Select(o => o.Id)))
        {
            if (!parent.IsNone && now.Get(parent) == null) continue;
            var want = parent.IsNone ? to.Roots : to.Get(parent).Children;
            for (int i = 0; i < want.Count; i++)
            {
                if (only != null && !only.Contains(want[i])) continue;
                var have = now.SiblingsOf(parent);
                if (i < have.Count && have[i] == want[i]) continue;
                if (only != null && (now.Get(want[i]) == null || i > have.Count)) continue;
                k.Do(new ReparentObject(scene, want[i], parent, i), who);
            }
        }
        // order of components
        foreach (var t in to.Objects)
        {
            if (only != null && !only.Contains(t.Id)) continue;
            var o = now.Get(t.Id);
            if (o == null) continue;
            for (int i = 0; i < t.Components.Count && i < o.Components.Count; i++)
            {
                if (o.Components[i].Id == t.Components[i].Id) continue;
                var c = o.GetComponent(t.Components[i].Id);
                if (c == null) continue;
                k.Do(new RemoveComponent(scene, t.Id, c.Id), who);
                k.Do(new AddComponent(scene, t.Id, c, i), who);
            }
        }
    }

    // ---- plain words ----

    /// <summary>One line per object that changed: "added Pine2", "removed Rock", "Oak: moved, Shape.color changed".</summary>
    public static List<string> Describe(SceneData from, SceneData to)
    {
        var lines = new List<string>();
        foreach (var t in to.DepthFirst())
        {
            var f = from.Get(t.Id);
            if (f == null) { if (t.Parent.IsNone || from.Contains(t.Parent)) lines.Add("added " + to.PathOf(t.Id)); continue; }
            var what = new List<string>();
            if (f.Name != t.Name) what.Add($"renamed from {f.Name}");
            if (f.Parent != t.Parent) what.Add(t.Parent.IsNone ? "moved to the top" : $"put under {to.PathOf(t.Parent)}");
            foreach (var c in f.Components) if (t.GetComponent(c.Id) == null) what.Add($"{c.Type} removed");
            foreach (var c in t.Components)
            {
                var fc = f.GetComponent(c.Id);
                if (fc == null) { what.Add($"{c.Type} added"); continue; }
                var fields = c.Fields.Select(x => x.Key).Union(fc.Fields.Select(x => x.Key)).Where(k => !Value.Same(fc.Get(k), c.Get(k))).ToList();
                if (fields.Count == 0) continue;
                if (c.Type == "Transform")
                {
                    if (fields.Contains("localPosition")) what.Add("moved");
                    if (fields.Contains("localRotation")) what.Add("turned");
                    if (fields.Contains("localScale")) what.Add("resized");
                }
                else what.Add($"{c.Type}.{string.Join("/", fields)} changed");
            }
            if (what.Count > 0) lines.Add($"{to.PathOf(t.Id)}: {string.Join(", ", what.Distinct())}");
        }
        foreach (var f in from.DepthFirst())
            if (!to.Contains(f.Id) && (f.Parent.IsNone || to.Contains(f.Parent))) lines.Add("removed " + from.PathOf(f.Id));
        return lines;
    }

    /// <summary>Objects added, removed, or changed in any way (name, parent, order of children, components, fields).</summary>
    public static List<ObjectId> ChangedObjects(SceneData a, SceneData b)
    {
        string Sig(SceneData s, ObjectData o)
        {
            var sb = new StringBuilder(o.Name).Append('|').Append(o.Parent).Append('|');
            foreach (var c in o.Components)
            {
                sb.Append(c.Type).Append(':').Append(c.Name).Append('{');
                foreach (var (k, v) in c.Fields) sb.Append(k).Append('=').Append(v.ToJson()).Append(';');
                sb.Append('}');
            }
            return sb.ToString();
        }
        var ids = new HashSet<ObjectId>(a.Objects.Select(o => o.Id));
        ids.UnionWith(b.Objects.Select(o => o.Id));
        var changed = ids.Where(id => a.Get(id) is not { } x || b.Get(id) is not { } y || Sig(a, x) != Sig(b, y)).ToHashSet();
        // a part of something that changed as a whole (a placed prefab's pieces) is outlined with it, not on its own
        bool UnderChanged(ObjectId id, SceneData s)
        {
            for (var o = s.Get(id); o != null && !o.Parent.IsNone; o = s.Get(o.Parent)) if (changed.Contains(o.Parent)) return true;
            return false;
        }
        return changed.Where(id => !UnderChanged(id, b) && !UnderChanged(id, a)).ToList();
    }
}
