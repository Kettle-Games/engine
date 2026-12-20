using System.Collections.Concurrent;
using Kettle;
using Kettle.Render;

/// <summary>A scene's models, read and parsed on a worker while the scene is built, as Unity's scene load brings
/// a scene's meshes in with it. The renderer takes each one the first time it draws it (its
/// <see cref="SceneRenderer.ModelLoader"/>), so the first frame of a new scene has no files to read or parse, only
/// GPU uploads. A model no scene named is read when it's asked for, as before.</summary>
sealed class ModelPrefetch
{
    readonly string root;
    readonly ConcurrentDictionary<string, Task<ModelData>> ahead = new(StringComparer.Ordinal);

    public ModelPrefetch(string root) => this.root = root;

    /// <summary>Starts reading every model the scene's saved objects name (a field called "model", as the Model and
    /// SkinnedMeshRenderer components keep it), one worker task per model.</summary>
    public int Start(SceneData scene)
    {
        int started = 0;
        foreach (var o in scene.Objects)
            foreach (var c in o.Components)
                if (c.Get("model") is { Kind: ValueKind.String } v && v.AsString is { Length: > 0 } path && !ahead.ContainsKey(path)
                    && ahead.TryAdd(path, Task.Run(() => Read(path)))) started++;
        return started;
    }

    /// <summary>The renderer's loader: the model read ahead (waiting for it if its worker is still at it), else read now.
    /// Each is handed over once; the renderer keeps what it uploads.</summary>
    public ModelData Load(string path)
    {
        using var zone = loadZone.Begin();
        return ahead.TryRemove(path, out var task) ? task.GetAwaiter().GetResult() : Read(path);
    }

    static readonly Kettle.Platform.Zone loadZone = Kettle.Platform.Profiler.Zone("models read (or waited for)");

    ModelData Read(string path) => ModelFormat.Read(File.ReadAllBytes(Path.Combine(root, path)), path);
}
