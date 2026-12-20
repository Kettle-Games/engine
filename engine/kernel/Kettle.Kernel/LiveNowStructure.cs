using System.Globalization;
using System.Text;

namespace Kettle.Kernel;

/// <summary>Live-only structure edits (Live edit off while running): <c>now create|place|delete|rename|active|reparent|add|remove …</c>
/// parse as the plain verbs do, but their objects are found in the running scene and only it changes. Each is noted as
/// the plain command that would make it in the scene (with IDs), for Stop's "Keep them"; Stop or Restart builds a new
/// running scene from the scene, so they're gone.</summary>
public sealed partial class CommandText
{
    static readonly HashSet<string> Structure = new() { "create", "place", "delete", "rename", "active", "reparent", "add", "remove" };

    /// <summary>Set while a <c>now &lt;structure&gt;</c> line runs: objects are found in this running scene, and edits
    /// change only it.</summary>
    LiveScene nowLive;
    /// <summary>Set while a <c>now &lt;field&gt;</c> line runs: an <c>#id</c> the scene doesn't have is looked for here
    /// (an object made for now).</summary>
    LiveScene nowFallback;

    Answer RunNowStructure(Scanner s, Who who)
    {
        var bridge = LiveOf();
        var live = bridge.Active ?? throw new CommandError(k.ActiveScene + " isn't running");
        if (!bridge.Runtime.Playing) throw new CommandError("stopped: nothing's running to change for now (without now it changes the scene)");
        nowLive = live;
        try
        {
            var a = Run(s.Rest(), who);
            return a.Ok ? Answer.Yes(a.Text + " for now (Stop takes it away)") : a;
        }
        finally { nowLive = null; }
    }

    /// <summary>An edit: to the scene, or, inside a <c>now</c> line, to the running scene only.</summary>
    void Do(SceneCommand c, Who who)
    {
        if (nowLive == null) { k.Do(c, who); return; }
        var live = nowLive;
        var list = k.Live.NowStructure;
        Entity Need(ObjectId id) => live.Find(id) ?? throw new CommandError($"#{id} isn't running");
        switch (c)
        {
            case CreateObject x:
            {
                foreach (var id in x.Object.AllIds()) if (live.Find(id) != null) throw new CommandError($"ID {id} is already in use");
                if (string.IsNullOrEmpty(x.Object.Name)) throw new CommandError("an object needs a name");
                if (!x.Parent.IsNone) Need(x.Parent);
                var objects = new List<ObjectData>();
                Flatten(x.Object, x.Parent, objects);
                int index = x.Index;
                if (index >= 0)
                {
                    var siblings = LiveSiblings(x.Parent);
                    if (index > siblings.Count) index = -1;
                }
                live.Instantiate(objects, index, spawned: true);
                list.Note(live, x.Object.Id, CreateLine(x), made: true);
                break;
            }
            case DeleteObject x:
            {
                var e = Need(x.Object);
                if (list.Made(live, e.id))
                {
                    // made for now and taken away again: neither is kept
                    var gone = new List<ObjectId>();
                    Subtree(e, gone);
                    list.Forget(gone);
                }
                else list.Note(live, e.id, "delete #" + e.id);
                live.Destroy(e);
                break;
            }
            case RenameObject x:
            {
                if (string.IsNullOrEmpty(x.Name)) throw new CommandError("an object needs a name");
                if (x.Name.Contains('/')) throw new CommandError("a name can't contain '/' (it separates path parts)");
                Need(x.Object).name = x.Name;
                list.Note(live, x.Object, $"rename #{x.Object} {Quote(x.Name)}");
                break;
            }
            case SetObjectActive x:
                Need(x.Object).SetActive(x.Active);
                list.Note(live, x.Object, $"active #{x.Object} {(x.Active ? "on" : "off")}");
                break;
            case ReparentObject x:
            {
                var e = Need(x.Object);
                var parent = x.Parent.IsNone ? null : Need(x.Parent);
                for (var p = parent; p != null; p = p.parent) if (p == e) throw new CommandError($"{e.name} can't go under its own child");
                live.Reparent(e, parent, x.Index);
                list.Note(live, x.Object, $"reparent #{x.Object} to {(parent == null ? "root" : "#" + parent.id)}{(x.Index >= 0 ? " at " + x.Index.ToString(CultureInfo.InvariantCulture) : "")}");
                break;
            }
            case AddComponent x:
            {
                if (string.IsNullOrEmpty(x.Component.Type)) throw new CommandError("a component needs a type");
                live.AddSaved(Need(x.Object), x.Component);
                list.Note(live, x.Object, $"add #{x.Object} {ComponentLine(x.Component)}");
                break;
            }
            case RemoveComponent x:
            {
                var e = Need(x.Object);
                var b = e.GetComponent(x.Component) ?? throw new CommandError("that component isn't running");
                string type = b.TypeName;
                int i = 0;
                foreach (var other in e.components) { if (other == b) break; if (!other.isDestroyed && other.TypeName == type) i++; }
                list.Note(live, x.Object, $"remove #{x.Object}.{type}{(i > 0 ? $"[{i}]" : "")}");
                live.Destroy(b);
                break;
            }
            default: throw new CommandError($"{c.Op} can't be done for now");
        }
        k.Playback(who, "now " + c.Op);
    }

    static void Flatten(Snapshot snap, ObjectId parent, List<ObjectData> into)
    {
        var o = new ObjectData { Id = snap.Id, Name = snap.Name, Parent = parent };
        foreach (var c in snap.Components) o.Components.Add(c.Clone());
        o.Extra.AddRange(snap.Extra);
        into.Add(o);
        foreach (var child in snap.Children) Flatten(child, snap.Id, into);
    }

    static void Subtree(Entity e, List<ObjectId> into)
    {
        into.Add(e.id);
        foreach (var child in e.children) Subtree(child, into);
    }

    List<Entity> LiveSiblings(ObjectId parent) => parent.IsNone ? nowLive.roots : nowLive.Find(parent)?.children ?? new List<Entity>();

    /// <summary>The plain command that makes <paramref name="x"/> in the scene: a placed prefab's <c>place</c>, else
    /// <c>create</c> with every component and field.</summary>
    static string CreateLine(CreateObject x)
    {
        var snap = x.Object;
        var sb = new StringBuilder();
        string inParent = x.Parent.IsNone ? "" : " in #" + x.Parent;
        var prefab = snap.Extra.FirstOrDefault(kv => kv.Key == PrefabKey).Value;
        if (prefab is { Kind: ValueKind.String })
        {
            sb.Append("place ").Append(Quote(prefab.AsString)).Append(" #").Append(snap.Id).Append(inParent);
            var at = snap.Components.FirstOrDefault(c => c.Type == "Transform")?.Get("localPosition");
            if (at != null && at.TryVector3(out var p))
                sb.Append(string.Create(CultureInfo.InvariantCulture, $" at ({p.X:R}, {p.Y:R}, {p.Z:R})"));
            sb.Append(" as ").Append(Quote(snap.Name));
            return sb.ToString();
        }
        sb.Append("create ").Append(Quote(snap.Name)).Append(" #").Append(snap.Id).Append(inParent);
        if (x.Index >= 0) sb.Append(" at ").Append(x.Index.ToString(CultureInfo.InvariantCulture));
        if (snap.Components.Count > 0)
        {
            sb.Append(" with");
            foreach (var c in snap.Components) sb.Append(' ').Append(ComponentLine(c));
        }
        return sb.ToString();
    }

    /// <summary><c>Type [as "name"] field=value …</c>, as <c>add</c> and <c>create … with</c> read it.</summary>
    static string ComponentLine(ComponentData c)
    {
        var sb = new StringBuilder(c.Type);
        if (c.Name != null) sb.Append(" as ").Append(Quote(c.Name));
        foreach (var f in c.Fields) sb.Append(' ').Append(f.Key).Append('=').Append(f.Value?.ToJson() ?? "null");
        return sb.ToString();
    }

    static string Quote(string text) => Value.Of(text).ToJson();

    /// <summary>An <c>#id</c> given to create or place (so a kept run makes the same object).</summary>
    static ObjectId? GivenId(string word) => word.StartsWith('#') && ObjectId.TryParse(word.AsSpan(1), out var id) ? id : null;

    /// <summary>A running object as the commands see one: its ID, name, parent and components (types and IDs only).</summary>
    ObjectData LiveObj(LiveScene live, string token)
    {
        Entity e;
        if (token == "this")
        {
            if (k.Selection.Selected.Count == 0) throw new CommandError("nothing is selected");
            e = live.Find(k.Selection.Selected[0]);
        }
        else if (token.StartsWith('#') && ObjectId.TryParse(token.AsSpan(1), out var id)) e = live.Find(id);
        else e = live.Find(token);
        if (e == null || e.destroyed) throw new CommandError($"no object {token} running in {k.ActiveScene}");
        var o = new ObjectData { Id = e.id, Name = e.name, Parent = e.parent?.id ?? ObjectId.None };
        o.Active = e.activeSelf;
        foreach (var b in e.components)
            if (!b.isDestroyed) o.Components.Add(new ComponentData { Id = b.componentId, Type = b.TypeName, Name = b.componentName });
        return o;
    }
}

/// <summary>The structure changed with <c>now</c> in the running scene, as the plain commands that would make each
/// change in the scene (in order, with IDs): what Stop's "Keep them" replays. Gone when the scene restarts (a new
/// running scene) or the object is kept.</summary>
public sealed class NowStructure
{
    readonly List<(LiveScene scene, ObjectId obj, string line, bool made)> list = new();
    LiveScene of;

    /// <summary>Goes up when the list changes (shells cache on it).</summary>
    public int Version { get; private set; }

    internal void Note(LiveScene scene, ObjectId obj, string line, bool made = false)
    {
        Drop(scene);
        list.Add((scene, obj, line, made));
        Version++;
    }

    /// <summary>Whether <paramref name="obj"/> was made for now in <paramref name="scene"/>.</summary>
    public bool Made(LiveScene scene, ObjectId obj)
    {
        foreach (var x in list) if (x.made && x.obj == obj && ReferenceEquals(x.scene, scene)) return true;
        return false;
    }

    /// <summary>Drops every line about these objects (kept, or made and deleted for now).</summary>
    internal void Forget(IEnumerable<ObjectId> objects)
    {
        var set = objects as HashSet<ObjectId> ?? new HashSet<ObjectId>(objects);
        if (list.RemoveAll(x => set.Contains(x.obj)) > 0) Version++;
    }

    void Drop(LiveScene scene)
    {
        if (ReferenceEquals(of, scene)) return;
        of = scene;
        if (list.RemoveAll(x => !ReferenceEquals(x.scene, scene)) > 0) Version++;
    }

    /// <summary>The lines that would keep the structure changed for now in <paramref name="scene"/>, in order.</summary>
    public List<string> Lines(LiveScene scene)
    {
        var lines = new List<string>();
        foreach (var x in list) if (ReferenceEquals(x.scene, scene)) lines.Add(x.line);
        return lines;
    }

    /// <summary>Whether a line deletes <paramref name="obj"/> in <paramref name="scene"/> (its field changes needn't be kept).</summary>
    public bool Deletes(LiveScene scene, ObjectId obj)
    {
        foreach (var x in list) if (ReferenceEquals(x.scene, scene) && x.obj == obj && x.line.StartsWith("delete ", StringComparison.Ordinal)) return true;
        return false;
    }
}

public sealed partial class LiveBridge
{
    /// <summary>What's been made, moved or taken away in the running game only (<c>now create</c> and the rest).</summary>
    public readonly NowStructure NowStructure = new();
}
