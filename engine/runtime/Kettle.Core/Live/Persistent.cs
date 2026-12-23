namespace Kettle;

// Unity's DontDestroyOnLoad: a scene of the runtime's own that a Single scene load leaves alone. Objects are moved into
// it between phases (at the end of a load and of a frame, and before a named load), never during one, so a behaviour
// can keep itself from its Awake or Start.
public sealed partial class Runtime
{
    /// <summary>The persistent scene's name (Unity's).</summary>
    public const string PersistentSceneName = "DontDestroyOnLoad";

    LiveScene persistent;
    readonly List<(Entity e, LiveScene to)> toMove = new();   // to null: the persistent scene

    /// <summary>The scene of objects kept across scene loads (Unity's DontDestroyOnLoad scene), made when first needed.
    /// It runs as the others do, but isn't the active scene, isn't counted by <see cref="SceneManager.sceneCount"/>, and
    /// a Single load doesn't unload it.</summary>
    public LiveScene PersistentScene
    {
        get
        {
            if (persistent == null || !Scenes.Contains(persistent))
            {
                persistent = new LiveScene(this, PersistentSceneName, PersistentSceneName, SeedOf(PersistentSceneName));
                Scenes.Add(persistent);
            }
            return persistent;
        }
    }

    /// <summary>True for the persistent scene.</summary>
    public bool IsPersistent(LiveScene s) => s != null && s == persistent;

    /// <summary>Keeps an object (its whole top-level object, as Unity does) across scene loads, from the next point
    /// between phases.</summary>
    internal void Keep(Entity e)
    {
        while (e.parent != null) e = e.parent;
        if (e.destroyed || e.scene == null || e.scene == persistent || e.scene.runtime != this) return;
        toMove.Add((e, null));
    }

    /// <summary>Moves a top-level object to another scene at the next point between phases.</summary>
    internal void Move(Entity e, LiveScene to) => toMove.Add((e, to));

    void MoveKept()
    {
        if (toMove.Count == 0) return;
        var moves = toMove.ToArray();   // only when something moves
        toMove.Clear();
        for (int i = 0; i < moves.Length; i++)
        {
            var (e, to) = moves[i];
            if (e.destroyed || e.scene == null || !Scenes.Contains(e.scene)) continue;
            if (e.parent != null) { Problem($"{e.name} can't move to another scene: it isn't a top-level object"); continue; }
            to ??= PersistentScene;
            if (Scenes.Contains(to)) e.scene.MoveTo(e, to);
        }
    }

    /// <summary>The loaded scenes but the persistent one, in load order.</summary>
    internal int LoadedSceneCount => Scenes.Count - (persistent != null && Scenes.Contains(persistent) ? 1 : 0);

    internal LiveScene LoadedSceneAt(int index)
    {
        for (int i = 0; i < Scenes.Count; i++)
        {
            if (Scenes[i] == persistent) continue;
            if (index-- == 0) return Scenes[i];
        }
        throw new ArgumentOutOfRangeException(nameof(index));
    }
}

public sealed partial class LiveScene
{
    /// <summary>Moves a top-level object and everything under it to another scene of the same runtime (Unity's
    /// SceneManager.MoveGameObjectToScene). Its behaviours keep their state, their pending Start and their coroutines.
    /// Not during a phase of either scene.</summary>
    public void MoveTo(Entity root, LiveScene to)
    {
        if (to == this || root.destroyed || root.scene != this) return;
        if (to.runtime != runtime) throw new ArgumentException("a scene of another runtime", nameof(to));
        if (root.parent != null) throw new ArgumentException($"{root.name} isn't a top-level object", nameof(root));
        roots.Remove(root);
        to.roots.Add(root);
        MoveTree(root, to);
        for (int i = coroutines.Count - 1; i >= 0; i--)
            if (coroutines[i].owner?.entity?.scene == to) { to.coroutines.Add(coroutines[i]); coroutines.RemoveAt(i); }
    }

    void MoveTree(Entity e, LiveScene to)
    {
        entities.Remove(e.id);
        to.entities[e.id] = e;
        e.scene = to;
        foreach (var b in e.components)
        {
            if (!behaviours.Remove(b) && !added.Remove(b)) continue;
            toStart.Remove(b);
            b.seq = to.nextSeq++;
            if (to.inPhase) to.added.Add(b); else to.InsertSorted(b);   // InsertSorted queues Start; a started one skips it
        }
        foreach (var c in e.children) MoveTree(c, to);
    }
}
