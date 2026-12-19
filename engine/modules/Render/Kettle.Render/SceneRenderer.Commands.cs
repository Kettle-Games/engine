using System.Numerics;

namespace Kettle.Render;

public sealed partial class SceneRenderer
{
    /// <summary>Unity's <see cref="Graphics.RenderMesh"/> calls of this frame that <paramref name="camera"/> sees.</summary>
    void DrawQueued(Camera camera)
    {
        int mask = camera?.cullingMask ?? -1;
        foreach (ref readonly var c in Graphics.Queued)
        {
            if (c.Camera != null && !ReferenceEquals(c.Camera, camera)) continue;
            if ((mask & (1 << (c.Layer & 31))) == 0) continue;
            Color color = Color.white, emissive = Color.black;
            float metallic = 0, roughness = 0.5f;
            c.Material?.Apply(ref color, ref emissive, ref metallic, ref roughness);
            c.Properties?.Apply(ref color, ref emissive, ref metallic, ref roughness);
            var tint = c.Mesh.SubMeshColor(c.SubMesh);
            color = new Color(color.r * tint.r, color.g * tint.g, color.b * tint.b, color.a * tint.a);
            DrawMesh(c.Mesh.Data, c.SubMesh, c.World, color, emissive, metallic, roughness, c.Shadows, c.Material != null && c.Material.Transparent);
        }
    }
}
