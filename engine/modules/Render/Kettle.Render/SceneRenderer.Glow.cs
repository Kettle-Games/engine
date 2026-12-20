using System.Numerics;

namespace Kettle.Render;

/// <summary>Bards' additive passes, drawn by the lit shader's additive pipelines (lit[4], lit[5]): "Bards/Inspiration
/// Glow", a material Bards' muses and Inspiration append to a renderer's materials so its mesh draws again as a soft
/// wash and a rim brightening toward the silhouette, and "Bards/Inspiration Ring", the composer's unlit additive
/// circle (a LineRenderer). Reimplemented from what those shaders do; the glow covers every sub-mesh (Unity draws a
/// material past the last sub-mesh with the last sub-mesh, which is the whole mesh for Bards' one-part props).</summary>
public sealed partial class SceneRenderer
{
    internal const string InspirationGlowShader = "Bards/Inspiration Glow", InspirationRingShader = "Bards/Inspiration Ring";
    static readonly int GlowColorId = Shader.PropertyToID("_Color"), GlowPowerId = Shader.PropertyToID("_Power"),
        GlowIntensityId = Shader.PropertyToID("_Intensity"), GlowBaseId = Shader.PropertyToID("_Base");
    const int AdditivePipeline = 4;   // lit[4]: additive, culled; lit[5]: additive, two-sided

    internal static bool IsGlow(Material m) => m?.shader?.name == InspirationGlowShader;
    internal static bool IsRing(Material m) => m?.shader?.name == InspirationRingShader;

    /// <summary>The renderer's glow material, if one is among its materials.</summary>
    internal static Material GlowOf(Renderer r)
    {
        var ms = r.m_Materials;
        for (int i = 0; i < ms.Length; i++) if (IsGlow(ms[i])) return ms[i];
        return null;
    }

    /// <summary>Draw <paramref name="i"/> again with the glow (it is left as it was).</summary>
    void GlowCopy(int i, Material glow)
    {
        if (draws[i].Foliage != 0 || draws[i].Grass != 0 || draws[i].InstanceCount > 0) return;
        if (drawCount == draws.Length) Array.Resize(ref draws, draws.Length * 2);
        ref var g = ref draws[drawCount++];
        g = draws[i];
        g.Ground = 0;
        Glow(ref g, glow);
    }

    static void Glow(ref Draw d, Material glow)
    {
        var v = glow.values;
        var c = v.TryGetValue(GlowColorId, out var cv) ? cv : new Vector4(1, 0.85f, 0.45f, 1);
        float power = v.TryGetValue(GlowPowerId, out var p) ? p.X : 2.5f, wash = v.TryGetValue(GlowBaseId, out var b) ? b.X : 0.15f;
        float intensity = v.TryGetValue(GlowIntensityId, out var k) ? k.X : 0;
        d.Material = new MaterialUniforms
        {
            BaseColor = new Vector4(ToLinear(c.X), ToLinear(c.Y), ToLinear(c.Z), 1),
            Params = new Vector4(Math.Clamp(power, 0.5f, 8), Math.Clamp(wash, 0, 1), Math.Max(0, intensity), 0),
            Params2 = new Vector4(0, 0, 3, 0),
        };
        d.Pipeline = AdditivePipeline;
        d.CastsShadows = false;
    }

    /// <summary>A sub-mesh of a mesh made in code, drawn with the glow.</summary>
    internal void DrawGlow(MeshData mesh, int subMesh, in Matrix4x4 world, Material glow)
    {
        int before = drawCount;
        DrawMesh(mesh, subMesh, world, Color.white, Color.black, 0, 1, false);
        if (drawCount > before) Glow(ref draws[drawCount - 1], glow);
    }

    /// <summary>A line on "Bards/Inspiration Ring": its colour added to the picture, weighted by its alpha, both sides.</summary>
    internal void DrawRing(MeshData mesh, in Matrix4x4 world, Color color)
    {
        int before = drawCount;
        DrawMesh(mesh, 0, world, color, Color.black, 0, 1, false);
        if (drawCount == before) return;
        ref var d = ref draws[drawCount - 1];
        d.Material = new MaterialUniforms
        {
            BaseColor = new Vector4(Linear(color), Math.Clamp(color.a, 0, 1)),
            Params2 = new Vector4(0, 0, 4, 0),
        };
        d.Pipeline = AdditivePipeline + 1;
        d.CastsShadows = false;
    }
}
