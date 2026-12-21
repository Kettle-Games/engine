using System.Globalization;

namespace Kettle.Kernel;

/// <summary>Start and Now (docs/EditorLook.md round 4). Saved data is each object's Start; the running game is its Now.
/// <c>now</c> writes the running game only (a nudge or a cheat for testing: gone at Restart, not in History);
/// <c>keep</c> makes what's running the Start (a normal, undoable edit): one field, an object's fields that differ, or
/// an object made for now, which becomes a scene object (one the game spawned can't be: it goes at Stop).</summary>
public sealed partial class CommandText
{
    /// <summary><c>now &lt;obj&gt;.&lt;Type&gt;.&lt;field&gt; &lt;value&gt;</c></summary>
    Answer Now(Scanner s, Who who)
    {
        var bridge = LiveOf();
        if (s.Peek() == "file") { s.Word(); return NowFile(s, bridge, who); }
        nowFallback = bridge.Active;   // an object made for now, by #id
        ObjectData o; ComponentData c; string f;
        try { (o, c, f) = Address(s); }
        finally { nowFallback = null; }
        Need(c, "a component"); Need(f, "a field");
        var v = s.Value(k);
        s.End();
        var live = bridge.Active ?? throw new CommandError(k.ActiveScene + " isn't running");
        var b = live.Component(o.Id, c.Id) ?? throw new CommandError($"{o.Name}.{c.Type} isn't live");
        try
        {
            live.Read(b, f);   // a field it has
            live.Write(b, f, v, notify: true);
        }
        catch (Exception ex) when (ex is FormatException or KeyNotFoundException) { throw new CommandError(ex.Message); }
        // an object that saves its edits had them saved by its own `set` (a drag sends both): nothing for Stop to offer
        if (!bridge.SavesEdits(o.Id)) bridge.NowEdits.Note(live, o.Id, c.Id, f);
        k.Playback(who, $"now {o.Name}.{c.Type}.{f}");
        return Answer.Yes($"{o.Name}.{c.Type}.{f} is {v.ToJson()} for now (Restart puts back {c.Get(f)?.ToJson() ?? "the default"})");
    }

    /// <summary><c>now file "path" ADDRESS value</c>: a data asset's field in the running game only (Live edit off while
    /// running: docs/EditorLook.md). Its loaded copies take the value; the file doesn't; Stop and Play put the old value
    /// back. <c>file set</c> on the same field makes the file's value the truth again.</summary>
    Answer NowFile(Scanner s, LiveBridge bridge, Who who)
    {
        string path = s.Text();
        string address = s.Word();
        var v = s.Value(k);
        s.End();
        if (k.Workspace.Files.Get(path) == null) throw new CommandError($"no file {path}");
        if (!bridge.Runtime.Playing) throw new CommandError("stopped: nothing's running to change for now (file set changes the file)");
        string field = LiveBridge.AssetField(address);
        var before = bridge.Runtime.GetAssetField(path, field);
        if (before == null) throw new CommandError($"nothing running has loaded {path} (or it has no {field})");
        if (bridge.Runtime.SetAssetFieldForNow(path, field, v) == 0) throw new CommandError($"{path}: {field} can't be {v.ToJson()}");
        k.Playback(who, $"now file {path} {address}");
        return Answer.Yes($"{address} in {path} is {v.ToJson()} for now (Stop puts back {before.ToJson()})");
    }

    /// <summary><c>keep &lt;obj&gt;[.&lt;Type&gt;.&lt;field&gt;]</c> or <c>keep #id</c> (an object you made for now; one
    /// the game spawned can't be kept).</summary>
    Answer Keep(Scanner s, Who who)
    {
        var bridge = LiveOf();
        var live = bridge.Active ?? throw new CommandError(k.ActiveScene + " isn't running");
        var scene = k.Scene;
        // a spawned object: by id, not in the saved scene
        if (s.Peek() is { } token && token.StartsWith('#') && ObjectId.TryParse(token.AsSpan(1), out var id) && !scene.Contains(id))
        {
            s.Word(); s.End();
            var e = live.Find(id) ?? throw new CommandError($"{token} isn't live");
            // what the game spawned is the run's alone: it goes at Stop (only what you made for now can be kept)
            if (!bridge.NowStructure.Made(live, MadeRoot(e, scene)))
                throw new CommandError($"{e.name} was spawned by the game: it's for this run only and goes at Stop");
            var snap = SnapshotOf(live, e, scene);
            var parent = e.parent != null && scene.Contains(e.parent.id) ? e.parent.id : ObjectId.None;
            k.Do(new CreateObject(k.ActiveScene, snap, parent), who);
            bridge.NowStructure.Forget(snap.AllIds());   // made for now and kept: Stop's "Keep them" mustn't make it again
            return Answer.Yes($"kept {e.name} in the scene");
        }
        var (o, c, f) = Address(s);
        s.End();
        if (c != null && f == null) throw new CommandError("keep takes <obj> or <obj>.<Type>.<field>");
        var diffs = live.Diff(scene).Where(d => d.Object == o.Id && d.Component != null && !d.Field.StartsWith('(')
                                                     && (c == null || d.Component == c.Id && d.Field == f)).ToList();
        if (diffs.Count == 0) return Answer.Yes(c == null ? $"{o.Name} is as it starts" : $"{o.Name}.{c.Type}.{f} is as it starts");
        if (c != null)
        {
            k.Do(new SetField(k.ActiveScene, o.Id, c.Id, f, diffs[0].Live), who);
            bridge.NowEdits.Forget(o.Id, c.Id, f);
            return Answer.Yes($"kept {o.Name}.{c.Type}.{f} {diffs[0].Live.ToJson()} as its start");
        }
        bool own = !k.InGroup;   // one step, unless it's already inside one
        if (own) k.BeginGroup($"keep {o.Name} as start", who);
        try { foreach (var d in diffs) k.Do(new SetField(k.ActiveScene, o.Id, d.Component.Value, d.Field, d.Live), who); }
        catch { if (own) k.CancelGroup(); throw; }
        if (own) k.EndGroup();
        bridge.NowEdits.Forget(o.Id);
        return Answer.Yes($"kept {diffs.Count} value{(diffs.Count == 1 ? "" : "s")} of {o.Name} as its start");
    }

    /// <summary>The topmost object above (or at) <paramref name="e"/> that the scene doesn't have: what was made.</summary>
    static ObjectId MadeRoot(Entity e, SceneData scene)
    {
        while (e.parent != null && !scene.Contains(e.parent.id)) e = e.parent;
        return e.id;
    }

    /// <summary>A spawned live object as saved data (its children too); a component with no id gets a new one.</summary>
    static Snapshot SnapshotOf(LiveScene live, Entity e, SceneData saved)
    {
        var dump = live.Dump();
        Snapshot Take(ObjectId id)
        {
            var o = dump.Get(id);
            var snap = new Snapshot { Id = o.Id, Name = o.Name };
            foreach (var c in o.Components)
            {
                var copy = c.Clone();
                if (copy.Id.IsNone || saved.Contains(copy.Id)) copy.Id = ObjectId.New();
                snap.Components.Add(copy);
            }
            foreach (var child in o.Children) if (!saved.Contains(child)) snap.Children.Add(Take(child));
            return snap;
        }
        return Take(e.id);
    }
}

/// <summary>The values changed with <c>now</c> in the running scene: gone when the scene restarts (a new live scene)
/// or the value is kept.</summary>
public sealed class NowEdits
{
    readonly List<(LiveScene scene, ObjectId obj, ObjectId comp, string field)> list = new();
    LiveScene of;

    internal void Note(LiveScene scene, ObjectId obj, ObjectId comp, string field)
    {
        Drop(scene);
        if (!Has(scene, obj, comp, field)) list.Add((scene, obj, comp, field));
        Version++;
    }

    internal void Forget(ObjectId obj, ObjectId comp = default, string field = null)
    {
        if (list.RemoveAll(x => x.obj == obj && (comp.IsNone || x.comp == comp && x.field == field)) > 0) Version++;
    }

    void Drop(LiveScene scene)
    {
        if (ReferenceEquals(of, scene)) return;
        of = scene;
        if (list.RemoveAll(x => !ReferenceEquals(x.scene, scene)) > 0) Version++;
    }

    /// <summary>Goes up when the list changes (shells cache on it).</summary>
    public int Version { get; private set; }

    /// <summary>Whether a field was changed for now in <paramref name="scene"/> (the running one).</summary>
    public bool Has(LiveScene scene, ObjectId obj, ObjectId comp, string field)
    {
        foreach (var x in list) if (ReferenceEquals(x.scene, scene) && x.obj == obj && x.comp == comp && x.field == field) return true;
        return false;
    }

    /// <summary>Every field changed for now in <paramref name="scene"/>, in the order they were first changed.</summary>
    public IEnumerable<(ObjectId obj, ObjectId comp, string field)> Of(LiveScene scene)
    {
        foreach (var x in list) if (ReferenceEquals(x.scene, scene)) yield return (x.obj, x.comp, x.field);
    }

    /// <summary>How many of an object's fields were changed for now in <paramref name="scene"/>.</summary>
    public int Count(LiveScene scene, ObjectId obj)
    {
        int n = 0;
        foreach (var x in list) if (ReferenceEquals(x.scene, scene) && x.obj == obj) n++;
        return n;
    }
}

public sealed partial class LiveBridge
{
    /// <summary>What's changed in the running game only (<c>now</c>).</summary>
    public readonly NowEdits NowEdits = new();
}
