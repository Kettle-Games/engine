using System.Numerics;
using SharpGLTF.Schema2;
using StbImageSharp;
using GltfAlpha = SharpGLTF.Schema2.AlphaMode;

namespace Kettle.Render.Import;

/// <summary>
/// glTF 2.0 (.glb) into a <see cref="ModelData"/>: triangles, normals (flat ones made where a mesh has none, as the
/// spec asks), UVs, tangents (made from UVs where missing), metallic-roughness materials with their five textures,
/// and the default scene's node tree. glTF is right-handed; Kettle is left-handed like Unity, so X is mirrored and
/// triangles turned round, as Unity's glTF importers do. Skins (up to four bones a vertex) and node animations are
/// read too, mirrored the same way; morph targets aren't read yet.
/// </summary>
public static class GltfImport
{
    /// <summary>A .glb, or a .gltf whose buffers and images are inside it (data URIs).</summary>
    public static ModelData Import(byte[] file, string name)
    {
        try { return Read(file, name); }
        // a damaged file, or one still being saved: the parsers throw whatever they tripped on (their own exceptions,
        // an index past an accessor), and a loader needs one kind that says the file can't be read
        catch (Exception e) when (e is not (FormatException or OutOfMemoryException)) { throw new FormatException($"{name}: can't be read as glTF: {e.Message}", e); }
    }

    static ModelData Read(byte[] file, string name)
    {
        var settings = new ReadSettings { Validation = SharpGLTF.Validation.ValidationMode.TryFix };
        ModelRoot root;
        if (file.Length > 0 && file[0] == (byte)'{')
        {
            var context = ReadContext.CreateFromDictionary(new Dictionary<string, ArraySegment<byte>> { ["model.gltf"] = file });
            context.Validation = settings.Validation;
            root = context.ReadSchema2("model.gltf");
        }
        else root = ModelRoot.ParseGLB(file, settings);
        return Import(root, name);
    }

    static ModelData Import(ModelRoot root, string name)
    {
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
            bool needTangents = false, skinned = false;
            foreach (var prim in mesh.Primitives)
            {
                if (prim.DrawPrimitiveType != PrimitiveType.TRIANGLES && prim.DrawPrimitiveType != PrimitiveType.TRIANGLE_STRIP && prim.DrawPrimitiveType != PrimitiveType.TRIANGLE_FAN) continue;
                var positions = prim.GetVertexAccessor("POSITION")?.AsVector3Array();
                if (positions == null) continue;
                var normals = prim.GetVertexAccessor("NORMAL")?.AsVector3Array();
                var uvs = prim.GetVertexAccessor("TEXCOORD_0")?.AsVector2Array();
                var tangents = prim.GetVertexAccessor("TANGENT")?.AsVector4Array();
                var joints = prim.GetVertexAccessor("JOINTS_0")?.AsVector4Array();
                var weights = prim.GetVertexAccessor("WEIGHTS_0")?.AsVector4Array();
                if (joints == null || weights == null) joints = weights = null;
                // a mesh is skinned when any of its primitives is; the others' vertices follow bone 0 at full weight
                if (joints != null && !skinned)
                {
                    skinned = true;
                    for (int v = 0; v < data.Vertices.Count; v++) data.Skin.Add(new SkinVertex { Weights = Vector4.UnitX });
                }
                SkinVertex SkinOf(int i)
                {
                    if (joints == null) return new SkinVertex { Weights = Vector4.UnitX };
                    var j = joints[i]; var w = weights[i];
                    float sum = w.X + w.Y + w.Z + w.W;
                    w = sum > 1e-6f ? w / sum : Vector4.UnitX;
                    return new SkinVertex { Joint0 = (ushort)j.X, Joint1 = (ushort)j.Y, Joint2 = (ushort)j.Z, Joint3 = (ushort)j.W, Weights = w };
                }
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
                        if (skinned) { data.Skin.Add(SkinOf(a)); data.Skin.Add(SkinOf(c)); data.Skin.Add(SkinOf(b)); }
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
                        if (skinned) data.Skin.Add(SkinOf(i));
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
        var nodeIndex = new Dictionary<int, int>();   // glTF node → model node
        if (scene != null)
            foreach (var n in scene.VisualChildren) AddNode(model, n, -1, nodeIndex);
        int Node(Node n) => n != null && nodeIndex.TryGetValue(n.LogicalIndex, out int i) ? i : -1;

        foreach (var skin in root.LogicalSkins)
        {
            int count = skin.JointsCount;
            var s = new SkinData { Name = skin.Name ?? "", Joints = new int[count], JointNames = new string[count], InverseBind = new Matrix4x4[count], Skeleton = Node(skin.Skeleton) };
            for (int j = 0; j < count; j++)
            {
                var (joint, inverseBind) = skin.GetJoint(j);
                s.Joints[j] = Node(joint);
                s.JointNames[j] = NodeName(joint);
                s.InverseBind[j] = Mirror(inverseBind);
            }
            model.Skins.Add(s);
        }
        // skinned meshes whose vertices name bones the skin doesn't have, and over-long bone lists, are refused here
        for (int i = 0; i < model.Nodes.Count; i++)
        {
            var n = model.Nodes[i];
            if (n.Skin < 0 || n.Mesh < 0) continue;
            int bones = model.Skins[n.Skin].Joints.Length;
            var mesh = model.Meshes[n.Mesh];
            if (!mesh.IsSkinned || bones > ushort.MaxValue || mesh.Skin.Any(v => v.Joint0 >= bones || v.Joint1 >= bones || v.Joint2 >= bones || v.Joint3 >= bones))
            {
                Log.Warn($"{name}: node {n.Name}'s skin doesn't fit its mesh; drawn rigid");
                n.Skin = -1; model.Nodes[i] = n;
            }
        }

        foreach (var a in root.LogicalAnimations)
        {
            var anim = new AnimationData { Name = string.IsNullOrEmpty(a.Name) ? $"animation{a.LogicalIndex}" : a.Name };
            foreach (var c in a.Channels)
            {
                int node = Node(c.TargetNode);
                if (node < 0) continue;
                var ch = new AnimationChannel { Node = node };
                switch (c.TargetNodePath)
                {
                    case PropertyPath.translation: ch.Path = AnimationPath.Translation; Keys(c.GetTranslationSampler(), ch, v => Mirror(v)); break;
                    case PropertyPath.scale: ch.Path = AnimationPath.Scale; Keys(c.GetScaleSampler(), ch, v => v); break;
                    case PropertyPath.rotation: ch.Path = AnimationPath.Rotation; Keys(c.GetRotationSampler(), ch); break;
                    default: continue;   // morph weights aren't read yet
                }
                anim.Channels.Add(ch);
            }
            if (anim.Channels.Count > 0) model.Animations.Add(anim);
        }
        return model;
    }

    /// <summary>A node's name, or node&lt;index&gt; for one without (bones are found by name).</summary>
    static string NodeName(Node n) => string.IsNullOrEmpty(n.Name) ? $"node{n.LogicalIndex}" : n.Name;

    static AnimationInterpolation Mode(AnimationInterpolationMode m) => m switch
    {
        AnimationInterpolationMode.STEP => AnimationInterpolation.Step,
        AnimationInterpolationMode.CUBICSPLINE => AnimationInterpolation.CubicSpline,
        _ => AnimationInterpolation.Linear,
    };

    static void Keys(IAnimationSampler<Vector3> sampler, AnimationChannel ch, Func<Vector3, Vector3> map)
    {
        ch.Interpolation = Mode(sampler.InterpolationMode);
        var times = new List<float>(); var values = new List<float>();
        void Add(Vector3 v) { v = map(v); values.Add(v.X); values.Add(v.Y); values.Add(v.Z); }
        if (ch.Interpolation == AnimationInterpolation.CubicSpline)
            foreach (var (t, (tin, v, tout)) in sampler.GetCubicKeys()) { times.Add(t); Add(tin); Add(v); Add(tout); }
        else foreach (var (t, v) in sampler.GetLinearKeys()) { times.Add(t); Add(v); }
        ch.Times = times.ToArray(); ch.Values = values.ToArray();
    }

    /// <summary>Rotations seen through the mirror: (x, y, z, w) → (x, −y, −z, w).</summary>
    static void Keys(IAnimationSampler<Quaternion> sampler, AnimationChannel ch)
    {
        ch.Interpolation = Mode(sampler.InterpolationMode);
        var times = new List<float>(); var values = new List<float>();
        void Add(Quaternion q) { values.Add(q.X); values.Add(-q.Y); values.Add(-q.Z); values.Add(q.W); }
        if (ch.Interpolation == AnimationInterpolation.CubicSpline)
            foreach (var (t, (tin, v, tout)) in sampler.GetCubicKeys()) { times.Add(t); Add(tin); Add(v); Add(tout); }
        else foreach (var (t, v) in sampler.GetLinearKeys()) { times.Add(t); Add(v); }
        ch.Times = times.ToArray(); ch.Values = values.ToArray();
    }

    static void AddNode(ModelData model, Node node, int parent, Dictionary<int, int> nodeIndex)
    {
        int index = model.Nodes.Count;
        nodeIndex[node.LogicalIndex] = index;
        model.Nodes.Add(new ModelNode
        {
            Name = NodeName(node),
            Parent = parent,
            Local = Mirror(node.LocalMatrix),
            Mesh = node.Mesh?.LogicalIndex ?? -1,
            Skin = node.Skin != null && node.Mesh != null ? node.Skin.LogicalIndex : -1,
        });
        foreach (var child in node.VisualChildren) AddNode(model, child, index, nodeIndex);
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
/// source path (references by path keep working). Models' textures are compressed for the target's GPUs (BC7/BC5 for
/// "bc", ASTC 4×4 for "astc"); loose pictures stay RGBA8 (scripts read them on the CPU). Hosts register these with the pipeline's cookers.</summary>
public static class RenderCookers
{
    public const string ModelSettings = "kmodel-2", TextureSettings = "ktx2-rgba8-mips-1";

    /// <summary>The cooker settings for a target's texture family: part of the content cache's key.</summary>
    public static string ModelSettingsFor(string family) => TextureCompression.Compresses(family) ? $"{ModelSettings}-{family}-1" : ModelSettings;
    public static string TextureSettingsFor(string family) => TextureCompression.Compresses(family) ? $"ktx2-{family}-mips-1" : TextureSettings;

    /// <summary>The cookers without a target (RGBA8 textures).</summary>
    public static IEnumerable<(string Extension, string Settings, Func<string, byte[], byte[]> Cook)> All()
    {
        foreach (var c in ForTargets()) yield return (c.Extension, c.Settings(null), (path, src) => c.Cook(path, src, null));
    }

    /// <summary>The cookers by the target's texture family (<c>TargetProfile.Textures</c>: "bc", "astc", "basis"...).</summary>
    public static IEnumerable<(string Extension, Func<string, string> Settings, Func<string, byte[], string, byte[]> Cook)> ForTargets()
    {
        yield return (".glb", ModelSettingsFor, (path, src, family) =>
            ModelFormat.Write(TextureCompression.Compress(GltfImport.Import(src, Path.GetFileNameWithoutExtension(path)), family)));
        // models already in Kettle's format (the Unity converter writes them) get their textures compressed the same way
        yield return (".kmodel", f => TextureCompression.Compresses(f) ? $"kmodel-textures-{f}-1" : "copy", (path, src, family) =>
            TextureCompression.Compresses(family) ? ModelFormat.Write(TextureCompression.Compress(ModelFormat.Read(src, path), family)) : src);
        // loose pictures are read on the CPU by scripts (Texture2D, Sprite, UI): RGBA8 for every target until sprites
        // have a GPU-side path that could take compressed blocks
        foreach (var ext in new[] { ".png", ".jpg", ".jpeg" })
            yield return (ext, _ => TextureSettings, (path, src, family) => Ktx2.Write(GltfImport.Image(src, Path.GetFileNameWithoutExtension(path))));
    }

    /// <summary>The editor's model loader: imports the project's .glb directly (no cook step while editing).</summary>
    public static Func<string, ModelData> EditorLoader(string projectRoot) => path =>
    {
        byte[] bytes = File.ReadAllBytes(Path.Combine(projectRoot, path));
        return ModelFormat.Is(bytes) ? ModelFormat.Read(bytes, path) : GltfImport.Import(bytes, Path.GetFileNameWithoutExtension(path));
    };
}
