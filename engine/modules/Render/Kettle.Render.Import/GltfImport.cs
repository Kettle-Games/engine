using System.Numerics;
using SharpGLTF.Schema2;
using StbImageSharp;
using GltfAlpha = SharpGLTF.Schema2.AlphaMode;

namespace Kettle.Render.Import;

/// <summary>
/// glTF 2.0 (.glb) into a <see cref="ModelData"/>: triangles, normals (flat ones made where a mesh has none, as the
/// spec asks), UVs, tangents (made from UVs where missing), metallic-roughness materials with their five textures,
/// and the default scene's node tree. glTF is right-handed; Kettle is left-handed like Unity, so X is mirrored and
/// triangles turned round, as Unity's glTF importers do. Skins, morph targets and animation aren't read yet.
/// </summary>
public static class GltfImport
{
    public static ModelData Import(byte[] glb, string name)
    {
        var root = ModelRoot.ParseGLB(glb, new ReadSettings { Validation = SharpGLTF.Validation.ValidationMode.TryFix });
        var model = new ModelData { Name = name };
        var textures = new Dictionary<(int image, bool srgb), int>();

        int Texture(MaterialChannel? channel, bool srgb)
        {
            var image = channel?.Texture?.PrimaryImage;
            if (image == null) return -1;
            if (textures.TryGetValue((image.LogicalIndex, srgb), out int known)) return known;
            var content = image.Content;
            int index = -1;
            if (content.IsPng || content.IsJpg)
            {
                var decoded = ImageResult.FromMemory(content.Content.ToArray(), ColorComponents.RedGreenBlueAlpha);
                string tn = string.IsNullOrEmpty(image.Name) ? $"image{image.LogicalIndex}" : image.Name;
                model.Textures.Add(TextureData.WithMips(tn, decoded.Width, decoded.Height, decoded.Data, srgb));
                index = model.Textures.Count - 1;
            }
            else Log.Warn($"{name}: image {image.LogicalIndex} is {content.MimeType}; only PNG and JPEG are read");
            textures[(image.LogicalIndex, srgb)] = index;
            return index;
        }

        foreach (var m in root.LogicalMaterials)
        {
            var baseColor = m.FindChannel("BaseColor");
            var mr = m.FindChannel("MetallicRoughness");
            var normal = m.FindChannel("Normal");
            var occlusion = m.FindChannel("Occlusion");
            var emissive = m.FindChannel("Emissive");
            var x = new MaterialData
            {
                Name = m.Name ?? "",
                BaseColor = baseColor?.Color ?? Vector4.One,
                Metallic = mr?.GetFactor("MetallicFactor") ?? 1,
                Roughness = mr?.GetFactor("RoughnessFactor") ?? 1,
                NormalScale = normal?.GetFactor("NormalScale") ?? 1,
                OcclusionStrength = occlusion?.GetFactor("OcclusionStrength") ?? 1,
                Alpha = m.Alpha switch { GltfAlpha.MASK => Kettle.Render.AlphaMode.Mask, GltfAlpha.BLEND => Kettle.Render.AlphaMode.Blend, _ => Kettle.Render.AlphaMode.Opaque },
                AlphaCutoff = m.AlphaCutoff,
                DoubleSided = m.DoubleSided,
            };
            if (emissive != null)
            {
                var e = emissive.Value.Color;
                float strength = 1;
                foreach (var p in emissive.Value.Parameters) if (p.Name == "EmissiveStrength") strength = (float)p.Value;
                x.Emissive = new Vector3(e.X, e.Y, e.Z) * strength;
            }
            x.BaseColorTexture = Texture(baseColor, true);
            x.MetallicRoughnessTexture = Texture(mr, false);
            x.NormalTexture = Texture(normal, false);
            x.OcclusionTexture = Texture(occlusion, false);
            x.EmissiveTexture = Texture(emissive, true);
            model.Materials.Add(x);
        }
        // primitives without a material get glTF's default one (white, fully metallic... the spec's defaults are
        // metallic 1, roughness 1; a plain grey reads better and is what viewers show)
        int defaultMaterial = -1;
        int DefaultMaterial()
        {
            if (defaultMaterial < 0) { model.Materials.Add(new MaterialData { Name = "default", Metallic = 0, Roughness = 0.8f }); defaultMaterial = model.Materials.Count - 1; }
            return defaultMaterial;
        }

        foreach (var mesh in root.LogicalMeshes)
        {
            var data = new MeshData(string.IsNullOrEmpty(mesh.Name) ? $"mesh{mesh.LogicalIndex}" : mesh.Name);
            bool needTangents = false;
            foreach (var prim in mesh.Primitives)
            {
                if (prim.DrawPrimitiveType != PrimitiveType.TRIANGLES && prim.DrawPrimitiveType != PrimitiveType.TRIANGLE_STRIP && prim.DrawPrimitiveType != PrimitiveType.TRIANGLE_FAN) continue;
                var positions = prim.GetVertexAccessor("POSITION")?.AsVector3Array();
                if (positions == null) continue;
                var normals = prim.GetVertexAccessor("NORMAL")?.AsVector3Array();
                var uvs = prim.GetVertexAccessor("TEXCOORD_0")?.AsVector2Array();
                var tangents = prim.GetVertexAccessor("TANGENT")?.AsVector4Array();
                int first = data.Indices.Count;
                int baseVertex = data.Vertices.Count;
                var tris = prim.GetTriangleIndices().ToList();
                if (normals == null)
                {
                    // flat normals: every triangle gets its own three corners
                    foreach (var (a, b, c) in tris)
                    {
                        var pa = Mirror(positions[a]); var pb = Mirror(positions[b]); var pc = Mirror(positions[c]);
                        // turned round (a, c, b): the mirror flipped it; this way cross(b - a, c - a) points out
                        var n = Vector3.Cross(pc - pa, pb - pa);
                        n = n.LengthSquared() > 1e-20f ? Vector3.Normalize(n) : Vector3.UnitY;
                        int v = data.Vertices.Count;
                        data.Vertices.Add(new Vertex(pa, n, uvs != null ? uvs[a] : default));
                        data.Vertices.Add(new Vertex(pc, n, uvs != null ? uvs[c] : default));
                        data.Vertices.Add(new Vertex(pb, n, uvs != null ? uvs[b] : default));
                        data.Indices.Add((uint)v); data.Indices.Add((uint)v + 1); data.Indices.Add((uint)v + 2);
                    }
                    needTangents = true;
                }
                else
                {
                    for (int i = 0; i < positions.Count; i++)
                    {
                        var v = new Vertex(Mirror(positions[i]), Mirror(normals[i]), uvs != null ? uvs[i] : default);
                        if (tangents != null) { var t = tangents[i]; v.Tangent = new Vector4(-t.X, t.Y, t.Z, -t.W); }
                        data.Vertices.Add(v);
                    }
                    foreach (var (a, b, c) in tris)
                    {
                        data.Indices.Add((uint)(baseVertex + a)); data.Indices.Add((uint)(baseVertex + c)); data.Indices.Add((uint)(baseVertex + b));
                    }
                    if (tangents == null) needTangents = true;
                }
                int material = prim.Material != null ? prim.Material.LogicalIndex : DefaultMaterial();
                data.SubMeshes.Add(new SubMesh { FirstIndex = first, IndexCount = data.Indices.Count - first, Material = material });
            }
            if (needTangents)
            {
                // keep tangents a file gave; make the rest
                var given = data.Vertices.Select(v => v.Tangent).ToArray();
                data.ComputeTangents();
                var span = System.Runtime.InteropServices.CollectionsMarshal.AsSpan(data.Vertices);
                for (int i = 0; i < span.Length; i++) if (given[i] != default) span[i].Tangent = given[i];
            }
            model.Meshes.Add(data);
        }

        // the default scene's nodes, parents before children
        var scene = root.DefaultScene ?? root.LogicalScenes.FirstOrDefault();
        if (scene != null)
            foreach (var n in scene.VisualChildren) AddNode(model, n, -1);
        return model;
    }

    static void AddNode(ModelData model, Node node, int parent)
    {
        int index = model.Nodes.Count;
        model.Nodes.Add(new ModelNode
        {
            Name = node.Name ?? "",
            Parent = parent,
            Local = Mirror(node.LocalMatrix),
            Mesh = node.Mesh?.LogicalIndex ?? -1,
        });
        foreach (var child in node.VisualChildren) AddNode(model, child, index);
    }

    static Vector3 Mirror(Vector3 v) => new(-v.X, v.Y, v.Z);

    /// <summary>The same transform seen in the mirrored space: F·M·F with F = scale(-1, 1, 1).</summary>
    static Matrix4x4 Mirror(Matrix4x4 m)
    {
        var f = Matrix4x4.CreateScale(-1, 1, 1);
        return f * m * f;
    }

    /// <summary>A PNG or JPEG as a texture with mips: colour (sRGB) unless <paramref name="srgb"/> is false.</summary>
    public static TextureData Image(byte[] file, string name, bool srgb = true)
    {
        var decoded = ImageResult.FromMemory(file, ColorComponents.RedGreenBlueAlpha);
        return TextureData.WithMips(name, decoded.Width, decoded.Height, decoded.Data, srgb);
    }
}

/// <summary>What the Render module cooks in a build: .glb into .kmodel and images into KTX2, each stored at its
/// source path (references by path keep working). Hosts register these with the pipeline's cookers.</summary>
public static class RenderCookers
{
    public const string ModelSettings = "kmodel-1", TextureSettings = "ktx2-rgba8-mips-1";

    public static IEnumerable<(string Extension, string Settings, Func<string, byte[], byte[]> Cook)> All()
    {
        yield return (".glb", ModelSettings, (path, src) => ModelFormat.Write(GltfImport.Import(src, Path.GetFileNameWithoutExtension(path))));
        foreach (var ext in new[] { ".png", ".jpg", ".jpeg" })
            yield return (ext, TextureSettings, (path, src) => Ktx2.Write(GltfImport.Image(src, Path.GetFileNameWithoutExtension(path))));
    }

    /// <summary>The editor's model loader: imports the project's .glb directly (no cook step while editing).</summary>
    public static Func<string, ModelData> EditorLoader(string projectRoot) => path =>
    {
        byte[] bytes = File.ReadAllBytes(Path.Combine(projectRoot, path));
        return ModelFormat.Is(bytes) ? ModelFormat.Read(bytes, path) : GltfImport.Import(bytes, Path.GetFileNameWithoutExtension(path));
    };
}
