namespace Kettle.Kernel;

/// <summary>
/// "Save play mode edits", per object (it replaces the single editor-wide Live edit). While the game runs, each scene
/// object has its own setting for the run: on, edits to it are <c>set</c> and reach the scene (its base) as well as the
/// running copy; off, they are <c>now</c>, the running copy only, and Stop offers them back ("N changes weren't kept ·
/// Keep them", from <see cref="LiveBridge.UnkeptLines"/>). Every object starts each run from
/// <see cref="LiveBridge.SaveEditsByDefault"/> (a project's or person's preference; off unless set). Objects the game
/// spawned, and those made for the run only, are always run-only: they go at Stop and can't be kept. Stopped, every edit
/// is to the scene. In a shared session the settings are the session's, like Play and Stop.
/// Commands: <c>save edits &lt;obj&gt; on|off</c>, and <c>save edits &lt;obj&gt;</c> to ask.
/// </summary>
public sealed partial class LiveBridge
{
    /// <summary>Where each run's objects start: the preference (off unless the host sets it). Taken at Play: changing
    /// it while running leaves the run as it is.</summary>
    public bool SaveEditsByDefault { get; set; }

    /// <summary>This run's start for every object (null until the first Play: a kernel running from the start follows
    /// <see cref="SaveEditsByDefault"/>).</summary>
    bool? runDefault;
    /// <summary>This run's objects set apart from its start.</summary>
    readonly Dictionary<ObjectId, bool> saveEdits = new();

    /// <summary>Goes up when any object's setting (or the run's start) changes: shells cache on it.</summary>
    public int SaveEditsVersion { get; private set; }

    /// <summary>The start every object took this run.</summary>
    public bool RunSavesEditsByDefault => runDefault ?? SaveEditsByDefault;

    /// <summary>Whether an edit to <paramref name="obj"/> now reaches the scene: always when stopped; while running, the
    /// object's setting for the run; never for an object the scene doesn't have (spawned, or made for the run).</summary>
    public bool SavesEdits(ObjectId obj)
    {
        if (!Running) return true;
        if (obj.IsNone || !Kernel.Scene.Contains(obj)) return false;
        return saveEdits.TryGetValue(obj, out var on) ? on : RunSavesEditsByDefault;
    }

    /// <summary>The verb an edit to <paramref name="obj"/> takes now: <c>set</c> (scene and running copy) or <c>now</c>
    /// (the running copy only).</summary>
    public string EditVerb(ObjectId obj) => SavesEdits(obj) ? "set" : "now";

    /// <summary>Whether <paramref name="obj"/> can be switched to save its edits this run (a scene object while running).</summary>
    public bool CanSaveEdits(ObjectId obj) => Running && !obj.IsNone && Kernel.Scene.Contains(obj);

    /// <summary>Switches one object's setting for this run. Turning it on doesn't keep what was changed for now before:
    /// those stay in Stop's offer (or <c>keep</c> them).</summary>
    public void SetSavesEdits(ObjectId obj, bool on, Who who)
    {
        if (!Running) throw new CommandError("stopped: every edit is to the scene (the setting is for a run)");
        if (obj.IsNone || !Kernel.Scene.Contains(obj))
            throw new CommandError("the game made it: it's for this run only and goes at Stop, so its edits can't be saved");
        if (Kernel.Session is { } session && who != Who.Peer)
        {
            if (session.Role == Role.Viewer) throw new CommandError("viewers don't edit");
            session.SendSaveEdits(obj, on);   // the session's setting: it comes back to every copy
        }
        bool was = SavesEdits(obj);
        if (on == RunSavesEditsByDefault) saveEdits.Remove(obj); else saveEdits[obj] = on;
        if (was == on) return;
        SaveEditsVersion++;
        Kernel.Playback(who, $"save edits {(on ? "on" : "off")}");
    }

    /// <summary>The objects set apart from the run's start (the session shares these with its start).</summary>
    public IReadOnlyDictionary<ObjectId, bool> SaveEditsChoices => saveEdits;

    /// <summary>A shared session's settings, all at once (each copy follows the session's).</summary>
    public void FollowSaveEdits(bool byDefault, IEnumerable<KeyValuePair<ObjectId, bool>> choices)
    {
        runDefault = byDefault;
        saveEdits.Clear();
        foreach (var (obj, on) in choices) if (on != byDefault) saveEdits[obj] = on;
        SaveEditsVersion++;
    }

    /// <summary>A new run (Play) or none (Stop): every object back to the start.</summary>
    void NewSaveEditsRun(bool running)
    {
        runDefault = running ? SaveEditsByDefault : null;
        saveEdits.Clear();
        SaveEditsVersion++;
    }

    /// <summary>Before Stop: the lines that would keep what this run changed in the running game only, with the values
    /// it has now: what was made, moved or taken away for now first, then fields (by <c>#id</c>, as renames for now
    /// don't break them), then data assets' fields. Stop's "Keep them" runs them as one undo step.</summary>
    public List<string> UnkeptLines()
    {
        var lines = new List<string>();
        var live = Active;
        if (live == null || !Running) return lines;
        lines.AddRange(NowStructure.Lines(live));
        foreach (var (obj, comp, field) in NowEdits.Of(live))
        {
            if (NowStructure.Deletes(live, obj)) continue;   // gone for now: its fields go with it
            if (live.Component(obj, comp) is not { } b) continue;
            Value v;
            try { v = live.Read(b, field); }
            catch (Exception e) when (e is KeyNotFoundException or FormatException) { continue; }
            if (v == null) continue;
            string type = b.TypeName + (b.componentName != null ? $"[\"{b.componentName}\"]" : "");
            lines.Add($"set #{obj}.{type}.{field} {v.ToJson()}");
        }
        foreach (var (path, field) in Runtime.AssetFieldsForNow())
            if (Runtime.GetAssetField(path, field) is { } v) lines.Add($"file set \"{path}\" fields.{field} {v.ToJson()}");
        return lines;
    }
}

public sealed partial class CommandText
{
    /// <summary><c>save edits &lt;obj&gt; on|off</c>: whether this run's edits to the object reach the scene;
    /// <c>save edits &lt;obj&gt;</c> answers on or off.</summary>
    Answer SaveEdits(Scanner s, Who who)
    {
        var bridge = LiveOf();
        ObjectId id;
        if (s.Peek() is { } t && t.StartsWith('#') && ObjectId.TryParse(t.AsSpan(1), out var raw)) { s.Word(); id = raw; }
        else id = Obj(s).Id;
        string name = k.Scene.Get(id)?.Name ?? bridge.Active?.Find(id)?.name ?? "#" + id;
        if (s.AtEnd) return Answer.Yes(bridge.SavesEdits(id) ? "on" : "off");
        string to = s.Word();
        s.End();
        if (to is not ("on" or "off")) throw new CommandError("save edits <obj> on|off");
        bridge.SetSavesEdits(id, to == "on", who);
        return Answer.Yes(to == "on" ? $"{name}: this run's edits are saved to the scene" : $"{name}: this run's edits are for the run only");
    }
}
