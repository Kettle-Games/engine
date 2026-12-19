using System.Diagnostics.CodeAnalysis;

namespace Kettle;

/// <summary>
/// Data made in code or loaded as an asset rather than living on an object (Unity's ScriptableObject). Made with
/// <see cref="CreateInstance{T}"/>, which calls Awake and OnEnable as Unity's does; <see cref="Behaviour.Destroy(object)"/>
/// calls OnDisable and OnDestroy.
/// </summary>
public abstract class ScriptableObject : Object
{
    internal bool destroyed;
    internal override bool gone => destroyed;

    protected internal virtual void Awake() { }
    protected internal virtual void OnEnable() { }
    protected internal virtual void OnDisable() { }
    protected internal virtual void OnDestroy() { }
    protected internal virtual void OnValidate() { }

    const DynamicallyAccessedMemberTypes Made = DynamicallyAccessedMemberTypes.PublicParameterlessConstructor | DynamicallyAccessedMemberTypes.NonPublicConstructors;

    public static T CreateInstance<[DynamicallyAccessedMembers(Made)] T>() where T : ScriptableObject => (T)CreateInstance(typeof(T));

    public static ScriptableObject CreateInstance([DynamicallyAccessedMembers(Made)] Type type)
    {
        var o = (ScriptableObject)Activator.CreateInstance(type, nonPublic: true)!;
        o.Awake();
        o.OnEnable();
        return o;
    }

    internal void Destroy()
    {
        if (destroyed) return;
        destroyed = true;
        OnDisable();
        OnDestroy();
    }

    /// <summary>A copy made by Instantiate starts its life: Awake and OnEnable, as Unity's does.</summary>
    internal void Created()
    {
        destroyed = false;
        Awake();
        OnEnable();
    }

    public override string ToString() => $"{name} ({GetType().Name})";
}

/// <summary>An asset saved in a field by its name (an input action as "Input Actions:Player/Move"): a field of a
/// NamedAsset type is saved as the name and made from it when the scene loads; the type finds what the name means
/// when it's used.</summary>
public abstract class NamedAsset : ScriptableObject
{
    public string assetName;
}

/// <summary>Unity's Resources: assets loaded by name at run time. A game's host sets <see cref="Loader"/> to its
/// converted assets; without one nothing is found, and code falls back as it would on a missing asset.</summary>
public static class Resources
{
    /// <summary>(path, type) → the asset, or null.</summary>
    public static Func<string, Type, object> Loader;

    public static T Load<T>(string path) where T : class => Loader?.Invoke(path, typeof(T)) as T;
    public static object Load(string path, Type type) => Loader?.Invoke(path, type);
    public static object Load(string path) => Loader?.Invoke(path, typeof(object));
    public static void UnloadUnusedAssets() { }

    /// <summary>Unity's built-in assets by file name ("Cube.fbx"); the modules that have them set this (the Render
    /// module: the primitive meshes).</summary>
    public static Func<string, Type, object> BuiltinLoader;
    public static T GetBuiltinResource<T>(string path) where T : class => BuiltinLoader?.Invoke(path, typeof(T)) as T;
    public static object GetBuiltinResource(Type type, string path) => BuiltinLoader?.Invoke(path, type);
}

/// <summary>The window's size in pixels (Unity's Screen); hosts set it each frame.</summary>
public static class Screen
{
    public static int width { get; set; } = 1280;
    public static int height { get; set; } = 720;
    public static float dpi { get; set; } = 96;
    public static bool fullScreen { get; set; }
}
