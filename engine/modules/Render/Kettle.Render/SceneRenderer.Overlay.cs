using System.Collections;
using System.Numerics;
using System.Reflection;

namespace Kettle.Render;

/// <summary>What a shell draws over the editor's view and reads about the live scene, without holding the renderer's
/// own types (docs/Shells.md): a look (a mesh and its materials) drawn at a matrix in the editor's view only, an
/// object's drawn bounds, and a scene camera's view. Nothing here allocates per frame once a look is made.</summary>
public readonly struct ViewLook
{
    internal readonly Mesh Mesh;
    internal readonly Material[] Materials;
    internal ViewLook(Mesh mesh, Material[] materials) { Mesh = mesh; Materials = materials ?? []; }

    /// <summary>No mesh found.</summary>
    public bool IsEmpty => Mesh == null;
    /// <summary>The mesh's bounds in its own space.</summary>
    public Bounds Bounds => Mesh?.bounds ?? default;
    /// <summary>A copy of the mesh's vertex positions (once, for a hull: not per frame).</summary>
    public Vector3[] Vertices() => Mesh?.vertices ?? [];
}

public sealed partial class SceneRenderer
{
    /// <summary>The look of a game's data object (a scatter kind, say): the first mesh among its fields (a Mesh, or the
    /// first in a Mesh[] or list) and its materials (a Material[] or a Material). Empty when it has no mesh. Reads the
    /// fields once: keep the look, don't ask every frame.</summary>
    [System.Diagnostics.CodeAnalysis.UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "a game's scripts are kept whole in the player (TrimmerRootAssembly), so their fields are there")]
    public static ViewLook LookOf(object data)
    {
        if (data == null) return default;
        Kettle.Render.Mesh mesh = null;
        Material[] materials = null;
        foreach (var f in data.GetType().GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance))
        {
            object v;
            try { v = f.GetValue(data); } catch (Exception e) when (e is FieldAccessException or TargetInvocationException) { continue; }
            switch (v)
            {
                case Kettle.Render.Mesh m when mesh == null: mesh = m; break;
                case Kettle.Render.Mesh[] ms when mesh == null: foreach (var m in ms) if (m != null) { mesh = m; break; } break;
                case Material[] mats when materials == null: materials = mats; break;
                case Material mat when materials == null: materials = [mat]; break;
                case IList list when mesh == null && f.FieldType.IsGenericType && f.FieldType.GetGenericArguments()[0] == typeof(Kettle.Render.Mesh):
                    foreach (var m in list) if (m is Kettle.Render.Mesh mm) { mesh = mm; break; }
                    break;
            }
        }
        return mesh == null ? default : new ViewLook(mesh, materials);
    }

    /// <summary>Draws a look at <paramref name="world"/> in the editor's view only, this frame (each part of its mesh
    /// with its material, the last material for parts past them; parts with none aren't drawn). Game cameras and
    /// captures don't see it.</summary>
    public void DrawInView(in ViewLook look, in Matrix4x4 world)
    {
        if (look.Mesh == null || look.Materials.Length == 0 || SceneViewCamera is not { } view) return;   // no editor's view this frame: nothing
        int parts = Math.Max(1, look.Mesh.subMeshCount);
        for (int i = 0; i < parts; i++)
        {
            var mat = look.Materials[Math.Min(i, look.Materials.Length - 1)];
            if (mat == null) continue;
            Graphics.RenderMesh(new RenderParams(mat) { camera = view }, look.Mesh, i, world);
        }
    }

    /// <summary>A live object's drawn box in its own space (its renderer's local bounds); false when it draws
    /// nothing, or nothing with a size.</summary>
    public static bool TryLocalBounds(LiveScene scene, ObjectId id, out Bounds local)
    {
        local = default;
        if (scene?.Find(id) is not { destroyed: false } e || e.GetComponent<Renderer>() is not { } r) return false;
        local = r.localBounds;
        return local.size.X > 0 || local.size.Y > 0 || local.size.Z > 0;
    }

    /// <summary>Looking through a live scene camera, as the game draws it: its view, its own projection (field of
    /// view or orthographic size, near and far) at <paramref name="aspect"/>, and where it is. False when the object
    /// is gone or has no camera.</summary>
    public static bool TryCameraView(LiveScene scene, ObjectId id, float aspect, out Matrix4x4 view, out Matrix4x4 projection, out Vector3 eye)
    {
        view = projection = Matrix4x4.Identity; eye = default;
        if (scene?.Find(id) is not { destroyed: false } e || e.GetComponent<Camera>() is not { } cam) return false;
        var world = cam.transform.localToWorldMatrix;
        if (!Matrix4x4.Decompose(world, out _, out var rot, out eye)) return false;
        Matrix4x4.Invert(Matrix4x4.CreateFromQuaternion(rot) * Matrix4x4.CreateTranslation(eye), out view);
        projection = cam.Projection(aspect > 0 ? aspect : 16 / 9f);
        return true;
    }
}
