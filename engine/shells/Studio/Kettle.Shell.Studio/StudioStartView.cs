using System.Numerics;
using Kettle.Kernel;

namespace Kettle.Shells.Studio;

/// <summary>Where the view looks when another scene opens. A scene seen before in this run gets its own view back;
/// a new one is looked at where its game starts (its camera, else its player's spawn point), else all of it. Before,
/// the view stayed where it was, so Bards' Overworld (its ground 40 m up, a kilometre from the origin) opened on an
/// empty grid.</summary>
public sealed partial class StudioShell
{
    string viewFor;
    readonly Dictionary<string, (Vector3 pivot, float distance, float yaw, float pitch)> views = new();

    /// <summary>Once a frame: a scene opened since the last frame gets its view.</summary>
    void FollowSceneView()
    {
        string open = k.ActiveScene;
        if (open == viewFor) return;
        if (viewFor != null) views[viewFor] = (Camera.Pivot, Camera.Distance, Camera.Yaw, Camera.Pitch);
        bool first = viewFor == null;
        viewFor = open;
        OwnGround = open != null && HasTerrain(k.Scene);
        if (open == null) return;
        if (views.TryGetValue(open, out var v))
        {
            Camera.Pivot = v.pivot; Camera.Distance = v.distance; Camera.Yaw = v.yaw; Camera.Pitch = v.pitch;
            return;
        }
        var start = StartOf(k.Scene);
        var at = start is { } s ? Placement.World(k.Scene, s).Translation + new Vector3(0, 1.5f, 0) : (Vector3?)null;
        // the scene the editor started on keeps the view it started with (the selection, else the origin) unless where
        // its game starts is far from there
        if (first && (at == null || Vector3.Distance(at.Value, Camera.Pivot) < 60)) return;
        if (at != null) Camera.Frame(at.Value, 9, instant: true);
        else Camera.FrameObjects(k.Scene, k.Scene.Roots, instant: true);
    }

    /// <summary>The open scene has its own ground (a Terrain): the grid at height 0 isn't drawn, as it would be over
    /// everything when the ground isn't at 0 (Bards' is 40 m up). Unity's grid is hidden under such ground anyway.</summary>
    public bool OwnGround { get; private set; }

    static bool HasTerrain(SceneData scene)
    {
        foreach (var o in scene.Objects)
            foreach (var c in o.Components)
                if (c.Type == "Terrain") return true;
        return false;
    }

    /// <summary>Where a scene's game starts: an object with a camera, else one with a spawn point (a component named
    /// "…SpawnPoint" or "…Spawner"), else none.</summary>
    static ObjectId? StartOf(SceneData scene)
    {
        ObjectId? spawn = null;
        foreach (var o in scene.Objects)
            foreach (var c in o.Components)
            {
                if (c.Type == "Camera") return o.Id;
                if (spawn == null && (c.Type.EndsWith("SpawnPoint", StringComparison.Ordinal) || c.Type.EndsWith("Spawner", StringComparison.Ordinal))) spawn = o.Id;
            }
        return spawn;
    }
}
