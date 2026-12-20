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
            if (c.Material != null && c.Material.shader?.name == GroundFogShader) { groundFog = c.Material; continue; }
            if (IsGrass(c.Material)) { DrawGrass(c.Mesh, c.SubMesh, c.Material, Graphics.Worlds(c)); continue; }
            Color color = Color.white, emissive = Color.black;
            float metallic = 0, roughness = 0.5f;
            c.Material?.Apply(ref color, ref emissive, ref metallic, ref roughness);
            c.Properties?.Apply(ref color, ref emissive, ref metallic, ref roughness);
            var tint = c.Mesh.SubMeshColor(c.SubMesh);
            if (IsFoliage(c.Material)) { DrawFoliage(c.Mesh.Data, c.SubMesh, c.Material, Graphics.Worlds(c), c.Shadows, c.DrawFade, color, tint); continue; }
            color = new Color(color.r * tint.r, color.g * tint.g, color.b * tint.b, color.a * tint.a);
            bool transparent = c.Material != null && c.Material.Transparent;
            var worlds = Graphics.Worlds(c);
            var tints = Graphics.Tints(c);
            // several opaque copies: GPU instancing; one, or see-through copies (sorted one by one): ordinary draws
            if (Instancing && worlds.Length > 1 && !transparent)
            {
                DrawMeshInstanced(c.Mesh.Data, c.SubMesh, worlds, tints, color, emissive, metallic, roughness, c.Shadows);
                continue;
            }
            for (int i = 0; i < worlds.Length; i++)
            {
                var col = color;
                if (i < tints.Length) col = new Color(color.r * Gamma(tints[i].X), color.g * Gamma(tints[i].Y), color.b * Gamma(tints[i].Z), color.a * tints[i].W);
                DrawMesh(c.Mesh.Data, c.SubMesh, worlds[i], col, emissive, metallic, roughness, c.Shadows, transparent);
            }
        }
    }

    /// <summary>A linear tint as the sRGB factor that gives it once the colour is made linear (one-by-one draws take
    /// sRGB colours; instanced tints multiply in linear light).</summary>
    static float Gamma(float linear) => linear <= 0.0031308f ? linear * 12.92f : 1.055f * MathF.Pow(linear, 1 / 2.4f) - 0.055f;
}
