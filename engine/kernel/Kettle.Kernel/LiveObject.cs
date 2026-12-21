using System.Diagnostics;

namespace Kettle.Kernel;

/// <summary>A running object read as scene data, for the inspector of what the game spawned (EditorSpec 4.8,
/// R10Spawned): <see cref="LiveObject"/> gives its components and live field values as an <see cref="ObjectData"/>.
/// Its edits are for the run only (<see cref="EditVerb"/> says <c>now</c>): <c>now #id.Type.field value</c>.</summary>
public sealed partial class LiveBridge
{
    readonly ObjectData liveObject = new();
    ObjectId liveObjectOf;
    LiveScene liveObjectScene;
    long liveObjectAt, liveObjectFrame = -1;
    int liveObjectEdits = -1;
    bool liveObjectRead;

    /// <summary>How often <see cref="LiveObject"/> reads the game again while it runs (the inspector's four times a second).</summary>
    public double LiveObjectEvery = 0.25;

    /// <summary>Goes up each time <see cref="LiveObject"/> was read again (shells redraw on it).</summary>
    public int LiveObjectVersion { get; private set; }

    /// <summary>A running object of the active scene (one the game spawned, say) as scene data: its name, parent,
    /// children, components and every authorable field's value now. Null when nothing runs or it isn't live (gone).
    /// Call it every frame: it's one record, kept and reused, read again only when the object asked for changes, a
    /// <c>now</c> edit was made, the scene restarted, or the game moved on and <see cref="LiveObjectEvery"/> has passed
    /// (<paramref name="fresh"/> reads it now). In between, and while paused, it makes nothing. The record is the
    /// bridge's: don't change it, and copy what you keep.</summary>
    public ObjectData LiveObject(ObjectId id, bool fresh = false)
    {
        var live = Running ? Active : null;
        if (live == null || id.IsNone) { liveObjectRead = false; liveObjectScene = null; return null; }
        long now = Stopwatch.GetTimestamp();
        bool again = fresh || id != liveObjectOf || !ReferenceEquals(live, liveObjectScene) || NowEdits.Version != liveObjectEdits
                     || Runtime.Frame != liveObjectFrame && Stopwatch.GetElapsedTime(liveObjectAt, now).TotalSeconds >= LiveObjectEvery;
        if (!again) return liveObjectRead ? liveObject : null;
        if (id != liveObjectOf || !ReferenceEquals(live, liveObjectScene)) { liveObject.Components.Clear(); liveObject.Id = ObjectId.None; }
        liveObjectOf = id; liveObjectScene = live; liveObjectAt = now; liveObjectFrame = Runtime.Frame; liveObjectEdits = NowEdits.Version;
        liveObjectRead = live.ReadObject(id, liveObject);
        LiveObjectVersion++;
        return liveObjectRead ? liveObject : null;
    }
}
