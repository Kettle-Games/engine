using System.Numerics;
using System.Runtime.InteropServices;
using System.Text;

namespace Kettle.Render;

public enum AlphaMode { Opaque, Mask, Blend }

/// <summary>glTF's metallic-roughness material. Factors are linear; each texture is an index into the model's
/// textures (-1: none). The metal-roughness texture has roughness in G and metallic in B, as in glTF.</summary>
public sealed class MaterialData
{
    public string Name = "";
    public Vector4 BaseColor = Vector4.One;
    public Vector3 Emissive;
    public float Metallic = 1, Roughness = 1;
    public float NormalScale = 1, OcclusionStrength = 1;
    public AlphaMode Alpha;
    public float AlphaCutoff = 0.5f;
    public bool DoubleSided;
    public int BaseColorTexture = -1, NormalTexture = -1, MetallicRoughnessTexture = -1, OcclusionTexture = -1, EmissiveTexture = -1;
}

/// <summary>An RGBA8 image with its mip chain (level 0 first; rows top to bottom).</summary>
public sealed class TextureData
{
    public string Name = "";
    public int Width, Height;
    /// <summary>Colour (base colour, emissive) is sRGB; data (normals, metal-roughness, occlusion) is linear.</summary>
    public bool Srgb = true;
    public readonly List<byte[]> Levels = new();

    /// <summary>A texture from one level of RGBA8 pixels, with the rest of the mip chain made by a 2×2 box filter
    /// (in linear light for sRGB colour, so mips don't darken).</summary>
    public static TextureData WithMips(string name, int width, int height, byte[] rgba, bool srgb)
    {
        var t = new TextureData { Name = name, Width = width, Height = height, Srgb = srgb };
        t.Levels.Add(rgba);
        int w = width, h = height;
        var src = rgba;
        while (w > 1 || h > 1)
        {
            int nw = Math.Max(1, w / 2), nh = Math.Max(1, h / 2);
            var dst = new byte[nw * nh * 4];
            for (int y = 0; y < nh; y++)
                for (int x = 0; x < nw; x++)
                    for (int c = 0; c < 4; c++)
                    {
                        float sum = 0;
                        for (int dy = 0; dy < 2; dy++)
                            for (int dx = 0; dx < 2; dx++)
                            {
                                int sx = Math.Min(w - 1, x * 2 + dx), sy = Math.Min(h - 1, y * 2 + dy);
                                byte v = src[(sy * w + sx) * 4 + c];
                                sum += srgb && c < 3 ? ToLinear[v] : v / 255f;
                            }
                        float avg = sum / 4;
                        dst[(y * nw + x) * 4 + c] = (byte)Math.Clamp(MathF.Round((srgb && c < 3 ? FromLinear(avg) : avg) * 255), 0, 255);
                    }
            t.Levels.Add(dst);
            src = dst; w = nw; h = nh;
        }
        return t;
    }

    static readonly float[] ToLinear = Enumerable.Range(0, 256).Select(i =>
    {
        float s = i / 255f;
        return s <= 0.04045f ? s / 12.92f : MathF.Pow((s + 0.055f) / 1.055f, 2.4f);
    }).ToArray();

    static float FromLinear(float l) => l <= 0.0031308f ? l * 12.92f : 1.055f * MathF.Pow(l, 1 / 2.4f) - 0.055f;
}

/// <summary>A part of a model's node tree: its parent (-1 for a root), transform relative to the parent and the
/// mesh it draws (-1: none).</summary>
public struct ModelNode
{
    public string Name;
    public int Parent;
    public Matrix4x4 Local;
    public int Mesh;
    /// <summary>The skin its mesh is drawn with (-1: none, a rigid mesh). A skinned node's own transform is ignored,
    /// as glTF says: its bones place it.</summary>
    public int Skin;
}

/// <summary>A skeleton a skinned mesh is drawn with (glTF's skin): its bones, by node and by name, and each bone's
/// inverse bind matrix (the mesh's space into the bone's, at the pose the mesh was modelled in).</summary>
public sealed class SkinData
{
    public string Name = "";
    /// <summary>The bones' nodes in this model (-1 where a bone isn't one of its nodes: a converted Unity mesh names
    /// bones that live in the scene).</summary>
    public int[] Joints = [];
    /// <summary>The bones' names: how a <see cref="SkinnedMeshRenderer"/> finds them under its root bone.</summary>
    public string[] JointNames = [];
    public Matrix4x4[] InverseBind = [];
    /// <summary>The node the skeleton hangs from (-1: not given).</summary>
    public int Skeleton = -1;
}

public enum AnimationPath { Translation, Rotation, Scale }
public enum AnimationInterpolation { Step, Linear, CubicSpline }

/// <summary>Keys for one part of one node: 3 floats a key for translation and scale, 4 (x, y, z, w) for rotation;
/// cubic splines store in-tangent, value, out-tangent for each key, as glTF does. Already in Kettle's space.</summary>
public sealed class AnimationChannel
{
    public int Node;
    public AnimationPath Path;
    public AnimationInterpolation Interpolation = AnimationInterpolation.Linear;
    public float[] Times = [];
    public float[] Values = [];
}

/// <summary>A model's animation (glTF's), as plain keys per node: the Animation module turns it into a clip.</summary>
public sealed class AnimationData
{
    public string Name = "";
    public readonly List<AnimationChannel> Channels = new();
    public float Length => Channels.Count == 0 ? 0 : Channels.Max(c => c.Times.Length > 0 ? c.Times[^1] : 0);
}

/// <summary>A model as the renderer uses it: meshes (with sub-meshes naming materials), materials, textures and the
/// node tree, already in Kettle's space (left-handed, +Y up, metres). The pipeline makes it from glTF; a build
/// stores it as a .kmodel (<see cref="ModelFormat"/>) at the source file's path.</summary>
public sealed class ModelData
{
    public string Name = "";
    public readonly List<MeshData> Meshes = new();
    public readonly List<MaterialData> Materials = new();
    public readonly List<TextureData> Textures = new();
    public readonly List<ModelNode> Nodes = new();
    public readonly List<SkinData> Skins = new();
    public readonly List<AnimationData> Animations = new();

    /// <summary>Each node's transform relative to the model (parents come before children).</summary>
    public Matrix4x4[] WorldMatrices()
    {
        var w = new Matrix4x4[Nodes.Count];
        for (int i = 0; i < Nodes.Count; i++)
            w[i] = Nodes[i].Parent >= 0 ? Nodes[i].Local * w[Nodes[i].Parent] : Nodes[i].Local;
        return w;
    }
}

/// <summary>KTX 2.0 (Khronos' texture container) for uncompressed RGBA8 with mips: what builds ship textures in.
/// Written from the published specification. Basis Universal supercompression isn't used yet (see QUESTIONS.md).</summary>
public static class Ktx2
{
    static readonly byte[] Identifier = { 0xAB, 0x4B, 0x54, 0x58, 0x20, 0x32, 0x30, 0xBB, 0x0D, 0x0A, 0x1A, 0x0A };
    const uint VkRgba8Unorm = 37, VkRgba8Srgb = 43;

    public static bool Is(ReadOnlySpan<byte> data) => data.Length >= 12 && data[..12].SequenceEqual(Identifier);

    public static byte[] Write(TextureData t)
    {
        int levels = t.Levels.Count;
        // the data format descriptor: one basic block, four 8-bit samples (R, G, B, A)
        var dfd = new MemoryStream();
        var d = new BinaryWriter(dfd);
        d.Write(4u + 24 + 16 * 4);           // total size
        d.Write(0u);                          // vendor 0 (Khronos), descriptor type 0 (basic)
        d.Write((ushort)2);                   // version
        d.Write((ushort)(24 + 16 * 4));       // block size
        d.Write((byte)1);                     // colour model: RGBSDA
        d.Write((byte)1);                     // primaries: BT.709
        d.Write((byte)(t.Srgb ? 2 : 1));      // transfer: sRGB or linear
        d.Write((byte)0);                     // flags: straight alpha
        d.Write(0u);                          // texel block 1×1×1×1 (stored minus one)
        d.Write(4u); d.Write(0u);             // bytes per plane
        for (int c = 0; c < 4; c++)
        {
            d.Write((ushort)(c * 8));                                       // bit offset
            d.Write((byte)7);                                               // bit length minus one
            byte channel = (byte)(c == 3 ? 15 : c);
            if (c == 3 && t.Srgb) channel |= 0x10;                          // alpha stays linear in sRGB
            d.Write(channel);
            d.Write(0u);                                                    // sample position
            d.Write(0u); d.Write(255u);                                     // lower, upper
        }
        d.Flush();
        byte[] dfdBytes = dfd.ToArray();

        int header = 12 + 9 * 4 + 4 * 4 + 2 * 8;
        int levelIndex = levels * 24;
        int dfdOffset = header + levelIndex;
        long dataStart = Align(dfdOffset + dfdBytes.Length, 16);
        // levels are stored smallest first
        var offsets = new long[levels];
        long at = dataStart;
        for (int i = levels - 1; i >= 0; i--) { at = Align(at, 4); offsets[i] = at; at += t.Levels[i].Length; }

        var ms = new MemoryStream();
        var w = new BinaryWriter(ms);
        w.Write(Identifier);
        w.Write(t.Srgb ? VkRgba8Srgb : VkRgba8Unorm);
        w.Write(1u);                          // type size
        w.Write((uint)t.Width); w.Write((uint)t.Height); w.Write(0u);
        w.Write(0u); w.Write(1u);             // layers, faces
        w.Write((uint)levels);
        w.Write(0u);                          // no supercompression
        w.Write((uint)dfdOffset); w.Write((uint)dfdBytes.Length);
        w.Write(0u); w.Write(0u);             // no key/value data
        w.Write(0ul); w.Write(0ul);           // no supercompression global data
        for (int i = 0; i < levels; i++) { w.Write((ulong)offsets[i]); w.Write((ulong)t.Levels[i].Length); w.Write((ulong)t.Levels[i].Length); }
        w.Write(dfdBytes);
        for (int i = levels - 1; i >= 0; i--)
        {
            while (ms.Position < offsets[i]) w.Write((byte)0);
            w.Write(t.Levels[i]);
        }
        w.Flush();
        return ms.ToArray();
    }

    public static TextureData Read(ReadOnlySpan<byte> data, string name = "")
    {
        if (!Is(data)) throw new FormatException($"{name}: not a KTX2 file");
        static uint U32(ReadOnlySpan<byte> d, int at) => BitConverter.ToUInt32(d.Slice(at, 4));
        static ulong U64(ReadOnlySpan<byte> d, int at) => BitConverter.ToUInt64(d.Slice(at, 8));
        uint format = U32(data, 12);
        if (format != VkRgba8Srgb && format != VkRgba8Unorm) throw new FormatException($"{name}: KTX2 format {format} (only RGBA8 is read)");
        if (U32(data, 44) != 0) throw new FormatException($"{name}: supercompressed KTX2 isn't read yet");
        var t = new TextureData { Name = name, Width = (int)U32(data, 20), Height = (int)U32(data, 24), Srgb = format == VkRgba8Srgb };
        int levels = Math.Max(1, (int)U32(data, 40));
        for (int i = 0; i < levels; i++)
        {
            int at = 80 + i * 24;
            t.Levels.Add(data.Slice((int)U64(data, at), (int)U64(data, at + 8)).ToArray());
        }
        return t;
    }

    static long Align(long v, int a) => (v + a - 1) / a * a;
}

/// <summary>The .kmodel file: a <see cref="ModelData"/> as little-endian binary, textures inside as KTX2. Loading it
/// is a few memory copies (no parsing of text, no image decoding).</summary>
public static class ModelFormat
{
    static readonly byte[] Magic = "KMDL"u8.ToArray();
    const int Version = 2;   // 2: skins (bone weights, skeletons) and animations

    public static bool Is(ReadOnlySpan<byte> data) => data.Length >= 4 && data[..4].SequenceEqual(Magic);

    public static byte[] Write(ModelData m)
    {
        var ms = new MemoryStream();
        var w = new BinaryWriter(ms, Encoding.UTF8);
        w.Write(Magic); w.Write(Version);
        w.Write(m.Name);
        w.Write(m.Textures.Count);
        foreach (var t in m.Textures) { var k = Ktx2.Write(t); w.Write(t.Name); w.Write(k.Length); w.Write(k); }
        w.Write(m.Materials.Count);
        foreach (var x in m.Materials)
        {
            w.Write(x.Name);
            W(w, x.BaseColor); W(w, x.Emissive);
            w.Write(x.Metallic); w.Write(x.Roughness); w.Write(x.NormalScale); w.Write(x.OcclusionStrength);
            w.Write((int)x.Alpha); w.Write(x.AlphaCutoff); w.Write(x.DoubleSided);
            w.Write(x.BaseColorTexture); w.Write(x.NormalTexture); w.Write(x.MetallicRoughnessTexture); w.Write(x.OcclusionTexture); w.Write(x.EmissiveTexture);
        }
        w.Write(m.Meshes.Count);
        foreach (var mesh in m.Meshes)
        {
            w.Write(mesh.Name);
            w.Write(mesh.Vertices.Count);
            w.Write(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(mesh.Vertices)));
            w.Write(mesh.Indices.Count);
            w.Write(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(mesh.Indices)));
            w.Write(mesh.SubMeshes.Count);
            foreach (var s in mesh.SubMeshes) { w.Write(s.FirstIndex); w.Write(s.IndexCount); w.Write(s.Material); }
            int skin = mesh.IsSkinned ? mesh.Skin.Count : 0;
            w.Write(skin);
            if (skin > 0) w.Write(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(mesh.Skin)));
        }
        w.Write(m.Nodes.Count);
        foreach (var n in m.Nodes)
        {
            w.Write(n.Name ?? ""); w.Write(n.Parent); w.Write(n.Mesh); w.Write(n.Skin);
            w.Write(MemoryMarshal.AsBytes(new ReadOnlySpan<Matrix4x4>(in n.Local)));
        }
        w.Write(m.Skins.Count);
        foreach (var s in m.Skins)
        {
            w.Write(s.Name ?? ""); w.Write(s.Skeleton); w.Write(s.Joints.Length);
            for (int j = 0; j < s.Joints.Length; j++)
            {
                w.Write(s.Joints[j]); w.Write(j < s.JointNames.Length ? s.JointNames[j] ?? "" : "");
                w.Write(MemoryMarshal.AsBytes(new ReadOnlySpan<Matrix4x4>(in s.InverseBind[j])));
            }
        }
        w.Write(m.Animations.Count);
        foreach (var a in m.Animations)
        {
            w.Write(a.Name ?? ""); w.Write(a.Channels.Count);
            foreach (var c in a.Channels)
            {
                w.Write(c.Node); w.Write((int)c.Path); w.Write((int)c.Interpolation);
                w.Write(c.Times.Length); w.Write(MemoryMarshal.AsBytes(c.Times.AsSpan()));
                w.Write(c.Values.Length); w.Write(MemoryMarshal.AsBytes(c.Values.AsSpan()));
            }
        }
        w.Flush();
        return ms.ToArray();
    }

    public static ModelData Read(byte[] data, string name = "")
    {
        if (!Is(data)) throw new FormatException($"{name}: not a .kmodel");
        var r = new BinaryReader(new MemoryStream(data), Encoding.UTF8);
        r.ReadBytes(4);
        int version = r.ReadInt32();
        if (version < 1 || version > Version) throw new FormatException($"{name}: .kmodel version {version}, this engine reads 1 to {Version} (cook it again)");
        var m = new ModelData { Name = r.ReadString() };
        int textures = r.ReadInt32();
        for (int i = 0; i < textures; i++) { string tn = r.ReadString(); m.Textures.Add(Ktx2.Read(r.ReadBytes(r.ReadInt32()), tn)); }
        int materials = r.ReadInt32();
        for (int i = 0; i < materials; i++)
        {
            var x = new MaterialData { Name = r.ReadString(), BaseColor = V4(r), Emissive = V3(r) };
            x.Metallic = r.ReadSingle(); x.Roughness = r.ReadSingle(); x.NormalScale = r.ReadSingle(); x.OcclusionStrength = r.ReadSingle();
            x.Alpha = (AlphaMode)r.ReadInt32(); x.AlphaCutoff = r.ReadSingle(); x.DoubleSided = r.ReadBoolean();
            x.BaseColorTexture = r.ReadInt32(); x.NormalTexture = r.ReadInt32(); x.MetallicRoughnessTexture = r.ReadInt32(); x.OcclusionTexture = r.ReadInt32(); x.EmissiveTexture = r.ReadInt32();
            m.Materials.Add(x);
        }
        int meshes = r.ReadInt32();
        for (int i = 0; i < meshes; i++)
        {
            var mesh = new MeshData(r.ReadString());
            int vc = r.ReadInt32();
            CollectionsMarshal.SetCount(mesh.Vertices, vc);
            r.Read(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(mesh.Vertices)));
            int ic = r.ReadInt32();
            CollectionsMarshal.SetCount(mesh.Indices, ic);
            r.Read(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(mesh.Indices)));
            int sc = r.ReadInt32();
            for (int s = 0; s < sc; s++) mesh.SubMeshes.Add(new SubMesh { FirstIndex = r.ReadInt32(), IndexCount = r.ReadInt32(), Material = r.ReadInt32() });
            if (version >= 2)
            {
                int skin = r.ReadInt32();
                CollectionsMarshal.SetCount(mesh.Skin, skin);
                r.Read(MemoryMarshal.AsBytes(CollectionsMarshal.AsSpan(mesh.Skin)));
            }
            m.Meshes.Add(mesh);
        }
        int nodes = r.ReadInt32();
        for (int i = 0; i < nodes; i++)
        {
            var n = new ModelNode { Name = r.ReadString(), Parent = r.ReadInt32(), Mesh = r.ReadInt32(), Skin = version >= 2 ? r.ReadInt32() : -1 };
            r.Read(MemoryMarshal.AsBytes(new Span<Matrix4x4>(ref n.Local)));
            m.Nodes.Add(n);
        }
        if (version < 2) return m;
        int skins = r.ReadInt32();
        for (int i = 0; i < skins; i++)
        {
            var s = new SkinData { Name = r.ReadString(), Skeleton = r.ReadInt32() };
            int joints = r.ReadInt32();
            s.Joints = new int[joints]; s.JointNames = new string[joints]; s.InverseBind = new Matrix4x4[joints];
            for (int j = 0; j < joints; j++)
            {
                s.Joints[j] = r.ReadInt32(); s.JointNames[j] = r.ReadString();
                r.Read(MemoryMarshal.AsBytes(new Span<Matrix4x4>(ref s.InverseBind[j])));
            }
            m.Skins.Add(s);
        }
        int animations = r.ReadInt32();
        for (int i = 0; i < animations; i++)
        {
            var a = new AnimationData { Name = r.ReadString() };
            int channels = r.ReadInt32();
            for (int c = 0; c < channels; c++)
            {
                var ch = new AnimationChannel { Node = r.ReadInt32(), Path = (AnimationPath)r.ReadInt32(), Interpolation = (AnimationInterpolation)r.ReadInt32() };
                ch.Times = new float[r.ReadInt32()]; r.Read(MemoryMarshal.AsBytes(ch.Times.AsSpan()));
                ch.Values = new float[r.ReadInt32()]; r.Read(MemoryMarshal.AsBytes(ch.Values.AsSpan()));
                a.Channels.Add(ch);
            }
            m.Animations.Add(a);
        }
        return m;
    }

    static void W(BinaryWriter w, Vector4 v) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); w.Write(v.W); }
    static void W(BinaryWriter w, Vector3 v) { w.Write(v.X); w.Write(v.Y); w.Write(v.Z); }
    static Vector4 V4(BinaryReader r) => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
    static Vector3 V3(BinaryReader r) => new(r.ReadSingle(), r.ReadSingle(), r.ReadSingle());
}
