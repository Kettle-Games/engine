using System.Numerics;
using System.Runtime.InteropServices;
using Kettle.Platform;

namespace Kettle.Render;

// Bards' terrain look ("Kettle/Flat Terrain", which Bards' Atmosphere sets as every terrain's materialTemplate),
// reimplemented from what that shader does: the terrain's layer (Bards has one, a colour map painted over the whole
// world) times _Brightness, lit by Bards' flat lighting (the sun wrapped by _Wrap plus Atmosphere's, its shadows, the
// sky and ground ambient tinted on the sunless side by _ShadowTint, point lights, fog), with the smooth normal
// of the heightmap (Atmosphere's terrainSmoothness, _TerrainShape.x; without it, faceted by _Faceted). It draws
// through the lit shader's flat mode, or, while a game's surface detail on Flat Terrain is on (SurfaceDetails.cs),
// through the terrain shader with that detail cooked in. Not yet: more than one layer (the control map), holes.
public sealed partial class SceneRenderer
{
    internal const string FlatTerrainShader = "Kettle/Flat Terrain";
    static readonly int TerrainShapeId = Shader.PropertyToID("_TerrainShape");
    readonly Dictionary<Texture2D, GpuMaterial> terrainMaterials = new();

    /// <summary>Draws a terrain mesh (its uv 0 to 1 across the terrain, v down as on the GPU) with Bards' look when
    /// <paramref name="template"/> is on "Kettle/Flat Terrain"; false when it isn't (the terrain draws itself as before).
    /// <paramref name="layer"/> is its first layer's picture, repeated <paramref name="tiling"/> times across it
    /// (null: the terrain's <paramref name="color"/>).</summary>
    public bool DrawFlatTerrain(MeshData mesh, in Matrix4x4 world, Material template, Color color, Texture2D layer, float tiling)
    {
        if (template?.shader?.name != FlatTerrainShader) return false;
        if (mesh == null || mesh.Indices.Count == 0) return true;
        int before = drawCount;
        DrawMesh(mesh, 0, world, layer != null ? Color.white : color, Color.black, 0, 1);
        if (drawCount == before) return true;
        ref var d = ref draws[drawCount - 1];
        FlatLitInputs(ref d, template);
        var values = template.values;
        float wrap = values.TryGetValue(WrapId, out var w) ? w.X : 0.1f;
        bool faceted = !values.TryGetValue(FacetedId, out var f) || f.X > 0.5f;
        if (Shader.GetGlobalVector(TerrainShapeId).X >= 0.5f) faceted = false;   // Atmosphere's smooth ground
        d.Material.Params2 = new Vector4(0, 0, faceted ? 2 : 1, wrap + Shader.GetGlobalVector(SunParamsId).X);
        if (layer != null)
        {
            d.Textures = TerrainMaterial(layer);
            d.Material.Params.W = Math.Max(tiling, 1e-3f);   // the flat mode's uv scale
            UseDetail(ref d, FlatTerrainShader, template);
        }
        return true;
    }

    /// <summary>A material whose base colour is the layer's picture (made once a texture; kept up with its Apply).</summary>
    GpuMaterial TerrainMaterial(Texture2D layer)
    {
        var texture = ResolveTexture(layer);
        if (!terrainMaterials.TryGetValue(layer, out var m))
        {
            m = new GpuMaterial
            {
                Normal = defaultMaterial.Normal, MetalRough = defaultMaterial.MetalRough, Occlusion = defaultMaterial.Occlusion,
                Emissive = defaultMaterial.Emissive, Uniforms = defaultMaterial.Uniforms, Pipeline = 0,
            };
            terrainMaterials[layer] = m;
        }
        m.BaseColor = texture;
        return m;
    }
}
