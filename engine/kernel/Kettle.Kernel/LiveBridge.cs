namespace Kettle.Kernel;

/// <summary>
/// Makes the running game follow the saved data: every feed entry's deltas become live calls at once (then
/// <c>OnFieldChanged</c>). The other way never happens: nothing the game does reaches the saved data. Also the
/// playback commands: pause, resume, step, speed, reset (field, object, scene), restart game, bookmarks, and the
/// diff between live and saved.
/// </summary>
public sealed partial class LiveBridge
{
    public readonly Kernel Kernel;
    public readonly Runtime Runtime;
    /// <summary>What the last applied entry left to say (fields only read at startup).</summary>
    public readonly List<string> Notes = new();
    readonly Dictionary<string, Bookmark> bookmarks = new();

    sealed class Bookmark
    {
        public long Frame;
        public readonly Dictionary<string, (string savedText, SceneData live, ulong random)> Scenes = new();
    }

    public LiveBridge(Kernel kernel, Runtime runtime)
    {
        Kernel = kernel; Runtime = runtime;
        kernel.Live = this;
        kernel.Feed.Changed += Follow;
    }

    SceneData Saved(string scene) => Kernel.Workspace.Scene(scene).Data;

    /// <summary>Builds the live scene for an open saved scene (default: the active one).</summary>
    public LiveScene Start(string scene = null)
    {
        scene ??= Kernel.ActiveScene;
        return Runtime.Scene(scene) ?? Runtime.Load(Saved(scene), scene);
    }

    public LiveScene Active => Runtime.Scene(Kernel.ActiveScene);

    /// <summary>The game's component types (fields, defaults): what a shell's inspector lists for a component.</summary>
    public ComponentTypes Types => Runtime.Types;

    /// <summary>How many objects the game keeps across scenes (Unity's DontDestroyOnLoad), and each one's name: for a
    /// shell to list them without reaching into the runtime.</summary>
    public int KeptCount => Kept()?.roots.Count ?? 0;
    public string KeptName(int i) => Kept()?.roots[i].name;
    LiveScene Kept()
    {
        foreach (var sc in Runtime.Scenes) if (Runtime.IsPersistent(sc)) return sc;
        return null;
    }

    // ---- following the feed ----

    void Follow(Entry e)
    {
        if (e.Kind is EntryKind.Context or EntryKind.Checkpoint or EntryKind.Back or EntryKind.Playback) return;   // Back's undos came one by one
        Take(e.Deltas);
    }

    /// <summary>The game follows these changes (an entry's, or one that isn't on the history: a file changed outside
    /// Kettle with no earlier version kept, still loaded again).</summary>
    internal void Take(IReadOnlyList<Delta> deltas)
    {
        Notes.Clear();
        terrainRead = TerrainReads(deltas);   // a terrain file whose layers changed is read again once (TerrainBrush.cs)
        foreach (var d in deltas) Apply(d);
        terrainRead = null;
    }

    void Apply(Delta d)
    {
        if (IsTerrain(d)) { TerrainFollow(d); return; }   // a terrain's stroke: the loaded terrain follows (TerrainBrush.cs)
        // a file's whole content (changed outside Kettle, or that undone): the game loads it again
        if (d.Kind == DeltaKind.FileMoved && d.Field == "content" && d.Path == d.OldPath) { Runtime.ChangedOnDisk(d.Path); return; }
        // a data asset's field (`file set`): the game's loaded copies take it ("fields.fogEnd" in a converted asset)
        if (d.Kind == DeltaKind.FileMoved && d.Field != null && d.Path == d.OldPath)
        {
            Runtime.SetAssetField(d.Path, AssetField(d.Field), d.New);
            return;
        }
        var live = Runtime.Scene(d.Scene);
        if (live == null) return;
        var saved = Saved(d.Scene);
        var o = saved.Get(d.Object);
        var e = live.Find(d.Object);
        switch (d.Kind)
        {
            case DeltaKind.ObjectCreated:
                if (o == null || e != null) return;
                live.Instantiate(o, LiveIndex(live, saved, o));
                break;
            case DeltaKind.ObjectDeleted:
                if (e != null) live.Destroy(e);
                break;
            case DeltaKind.ObjectRenamed:
                if (e != null && o != null) e.name = o.Name;
                break;
            case DeltaKind.ObjectActive:
                if (e != null && o != null) e.SetActive(o.Active);
                break;
            case DeltaKind.ObjectMoved:
                if (e != null && o != null) live.Reparent(e, o.Parent.IsNone ? null : live.Find(o.Parent), LiveIndex(live, saved, o));
                break;
            case DeltaKind.ComponentAdded:
            {
                var c = o?.GetComponent(d.Component);
                if (e != null && c != null && e.GetComponent(d.Component) == null) live.AddSaved(e, c);
                break;
            }
            case DeltaKind.ComponentRemoved:
            {
                var b = e?.GetComponent(d.Component);
                if (b != null) live.Destroy(b);
                break;
            }
            case DeltaKind.FieldSet:
            {
                var b = e?.GetComponent(d.Component);
                if (b == null) return;
                try
                {
                    if (!live.Write(b, d.Field, d.New, notify: true))
                        Notes.Add($"{b}.{d.Field} is only read at startup: `reset {saved.PathOf(d.Object)}` to see it");
                }
                catch (FormatException ex) { Notes.Add($"live: {ex.Message}"); }
                break;
            }
        }
    }

    /// <summary>A data asset's field from a <c>file set</c> address ("fields.fogEnd" in a converted asset).</summary>
    internal static string AssetField(string address) => address.StartsWith("fields.", StringComparison.Ordinal) ? address[7..] : address;

    /// <summary>Where a saved object goes among its live siblings: after the live sibling saved just before it.</summary>
    static int LiveIndex(LiveScene live, SceneData saved, ObjectData o)
    {
        var siblings = saved.SiblingsOf(o.Parent);
        int i = siblings.IndexOf(o.Id);
        if (i <= 0) return 0;
        var before = live.Find(siblings[i - 1]);
        if (before == null) return -1;
        var list = before.parent == null ? live.roots : before.parent.children;
        return list.IndexOf(before) + 1;
    }

    // ---- playback ----

    /// <summary>Paused: running, the game holds still. Stopped, it is Pause pressed before Play: the next run starts
    /// paused on its first frame (<see cref="StartsPaused"/>).</summary>
    public bool Paused => Runtime.Paused;
    /// <summary>Stopped with Pause pressed: Play will run one frame and hold there.</summary>
    public bool StartsPaused => !Running && Runtime.Paused;
    /// <summary>The game's frame count (it moves on while running, or a step at a time while paused): for a shell to
    /// tell the game moved without reaching into the runtime.</summary>
    public long Frame => Runtime.Frame;

    /// <summary>Pause. Stopped, it holds the next run on its first frame instead (the stopped scene keeps going).</summary>
    public void Pause(Who who) { Runtime.Paused = true; Kernel.Playback(who, Running ? "pause" : "pause before play"); }
    /// <summary>Resume. Stopped, it lets go of a Pause pressed before Play.</summary>
    public void Resume(Who who) { Runtime.Paused = false; Kernel.Playback(who, Running ? "resume" : "resume before play"); }

    /// <summary>Step (F3): exactly <paramref name="frames"/> frames, pausing first if the game is running, so it holds
    /// after them. Stopped, a stopped frame each (only engine components and [ExecuteAlways] scripts run).</summary>
    public void Step(int frames, Who who)
    {
        if (frames < 1) throw new CommandError("step takes a number of frames (1 or more)");
        if (Running) Runtime.Paused = true;
        Runtime.Step(frames);
        Kernel.Frame = Runtime.Frame;
        Kernel.Playback(who, $"step {frames}");
    }

    public void Speed(float speed, Who who)
    {
        if (!(speed > 0 && speed <= 100)) throw new CommandError("speed takes a number above 0 (1 = normal, 0.25 = slow motion)");
        Runtime.Speed = speed;
        Kernel.Playback(who, "speed " + speed.ToString(System.Globalization.CultureInfo.InvariantCulture));
    }

    LiveScene NeedLive(string scene) => Runtime.Scene(scene) ?? throw new CommandError($"{scene} isn't running");

    /// <summary>A live field back to its saved value (OnFieldChanged runs).</summary>
    public void ResetField(string scene, ObjectId obj, ObjectId component, string field, Who who)
    {
        var live = NeedLive(scene);
        var b = live.Component(obj, component) ?? throw new CommandError("that component isn't live");
        var c = Saved(scene).Get(obj).GetComponent(component);
        live.Write(b, field, c.Get(field), notify: true);
        Kernel.Playback(who, $"reset {Saved(scene).PathOf(obj)}.{c.Type}.{field}");
    }

    /// <summary>`reset Oak`: the live object rebuilt from saved data; Awake and Start run again.</summary>
    public void ResetObject(string scene, ObjectId obj, Who who)
    {
        NeedLive(scene).Rebuild(Saved(scene), obj);
        Kernel.Playback(who, "reset " + Saved(scene).PathOf(obj));
    }

    public LiveScene RestartScene(string scene, Who who)
    {
        var s = Runtime.Restart(NeedLive(scene), Saved(scene));
        Kernel.Playback(who, "restart scene");
        return s;
    }

    /// <summary>"Play from here": the scene restarts from its saved data, the player object is put at
    /// <paramref name="at"/> (live only), and the game runs.</summary>
    public Entity PlayFrom(string scene, string player, System.Numerics.Vector3 at, Who who)
    {
        var s = Runtime.Restart(NeedLive(scene), Saved(scene));
        var e = s.Find(player) ?? throw new CommandError($"no {player} in {scene} to play from here (set \"player\" in the project)");
        e.transform.position = at;
        Runtime.Paused = false;
        Kernel.Playback(who, $"play from ({Num(at.X)}, {Num(at.Y)}, {Num(at.Z)})");
        return e;
    }

    static string Num(float f) => f.ToString("0.###", System.Globalization.CultureInfo.InvariantCulture);

    public void RestartGame(Who who)
    {
        Runtime.RestartGame(Saved);
        Kernel.Playback(who, "restart game");
    }

    /// <summary>Remembers this live moment: every live scene's state and random numbers, and the saved data as it is.</summary>
    public void SetBookmark(string name, Who who)
    {
        bookmarks[name] = Remember();
        Kernel.Playback(who, $"bookmark \"{name}\"");
    }

    /// <summary>This live moment: every live scene's state and random numbers, and the saved data as it is.</summary>
    Bookmark Remember()
    {
        var b = new Bookmark { Frame = Runtime.Frame };
        foreach (var s in Runtime.Scenes)
            b.Scenes[s.path] = (SceneFormat.Write(Saved(s.path)), s.Dump(), s.random.State);
        return b;
    }

    /// <summary>Back to a bookmark's live moment, with every saved edit made since then applied on top. Private
    /// fields come back as Awake and Start set them (only authorable fields are remembered).</summary>
    public int Jump(string name, Who who)
    {
        if (!bookmarks.TryGetValue(name, out var b))
            throw new CommandError(bookmarks.Count == 0 ? $"no bookmark \"{name}\": there are none yet (`bookmark <name>` keeps the running game's moment)"
                : $"no bookmark \"{name}\" (bookmarks: {string.Join(", ", bookmarks.Keys)})");
        int edits = JumpTo(b);
        Kernel.Playback(who, $"jump \"{name}\" ({edits} saved edit{(edits == 1 ? "" : "s")} since)");
        return edits;
    }

    /// <summary>Back to a remembered live moment (see <see cref="Jump"/>); returns the saved edits applied on top.</summary>
    int JumpTo(Bookmark b)
    {
        int edits = 0;
        foreach (var (path, (savedText, dump, random)) in b.Scenes)
        {
            var live = Runtime.Scene(path);
            if (live == null) continue;
            live = Runtime.Restart(live, dump);
            live.StartNow();
            foreach (var o in dump.Objects)
            {
                var e = live.Find(o.Id);
                foreach (var c in o.Components)
                {
                    var comp = e?.GetComponent(c.Id);
                    if (comp == null) continue;
                    foreach (var f in c.Fields) live.Write(comp, f.Key, f.Value, notify: false);
                }
            }
            live.random.State = random;
            edits += Replay(live, SceneFormat.Read(savedText, path), Saved(path));
        }
        return edits;
    }

    /// <summary>Applies to the live scene what changed in saved data between two states.</summary>
    static int Replay(LiveScene live, SceneData then, SceneData now)
    {
        int n = 0;
        foreach (var o in then.Objects.ToList())
            if (!now.Contains(o.Id) && live.Find(o.Id) is { } gone) { live.Destroy(gone); n++; }
        foreach (var o in now.DepthFirst())
        {
            var was = then.Get(o.Id);
            var e = live.Find(o.Id);
            if (was == null) { if (e == null) { live.Instantiate(o); n++; } continue; }
            if (e == null) continue;
            if (was.Name != o.Name) { e.name = o.Name; n++; }
            if (was.Parent != o.Parent) { live.Reparent(e, o.Parent.IsNone ? null : live.Find(o.Parent)); n++; }
            foreach (var c in was.Components)
                if (o.GetComponent(c.Id) == null && e.GetComponent(c.Id) is { } removed) { live.Destroy(removed); n++; }
            foreach (var c in o.Components)
            {
                var wc = was.GetComponent(c.Id);
                var lb = e.GetComponent(c.Id);
                if (wc == null) { if (lb == null) { live.AddSaved(e, c); n++; } continue; }
                if (lb == null) continue;
                foreach (var f in c.Fields)
                    if (!Value.Same(wc.Get(f.Key), f.Value)) { live.Write(lb, f.Key, f.Value, notify: true); n++; }
                foreach (var f in wc.Fields)
                    if (c.Get(f.Key) == null) { live.Write(lb, f.Key, null, notify: true); n++; }
            }
        }
        return n;
    }

    public List<FieldDiff> Diff(string scene) => NeedLive(scene).Diff(Saved(scene));
}
