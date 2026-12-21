using System.Numerics;

namespace Kettle.Render;

/// <summary>
/// A <see cref="Mesh"/> field that names a .kmodel (the converter writes a Unity mesh asset a script's field names as
/// a one-mesh .kmodel at the asset's own path): loaded as a Mesh object, as Unity hands the script its mesh asset.
/// Positions, normals, tangents, UVs (back in Unity's bottom-left origin, as a script's own meshes have them), vertex
/// colours, UV channels 1 and 2 and the sub-meshes' triangles carry over.
/// </summary>
static class MeshAsset
{
    /// <summary>The worker's part (Runtime.AssetPreparers): a .kmodel or mesh .asset parsed; null for anything else.</summary>
    internal static object Prepare(string path, byte[] bytes)
        => (path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase) || path.EndsWith(".kmodel", StringComparison.OrdinalIgnoreCase)) && ModelFormat.Is(bytes)
            ? ModelFormat.Read(bytes, Path.GetFileNameWithoutExtension(path)) : null;

    internal static object Load(Runtime r, string path, Type type)
    {
        if (!type.IsAssignableFrom(typeof(Mesh)) || type == typeof(object)) return null;
        if (!path.EndsWith(".asset", StringComparison.OrdinalIgnoreCase) && !path.EndsWith(".kmodel", StringComparison.OrdinalIgnoreCase)) return null;
        // read and parsed on a worker while the scene was read (Runtime.ReadAhead), or here
        if (r.TakePrepared(path) is not ModelData model)
        {
            var bytes = r.ReadFile?.Invoke(path);
            if (bytes == null || !ModelFormat.Is(bytes)) return null;   // a data asset's document, or nothing there
            model = ModelFormat.Read(bytes, Path.GetFileNameWithoutExtension(path));
        }
        if (model.Meshes.Count == 0) throw new FormatException("a model with no mesh");
        return Mesh.Loaded(model.Meshes[0], Path.GetFileNameWithoutExtension(path));   // the file's data kept as what's drawn
    }
}
