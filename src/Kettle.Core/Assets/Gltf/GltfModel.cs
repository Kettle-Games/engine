using System;
using System.Collections.Generic;
using System.Numerics;

namespace Kettle.Assets.Gltf
{
    /// <summary>
    /// A glTF 2.0 model as plain data, in glTF's own space (right-handed, +Y up, a model faces +Z, metres): meshes with
    /// their vertex streams, PBR materials, images (encoded bytes), the node tree, skins and animation channels. Read by
    /// <see cref="GltfReader"/>; turning it into scene objects, materials and clips is the caller's (the engine's scene
    /// layer), so this stays free of any renderer or game types.
    /// </summary>
    public sealed class GltfModel
    {
        public string Source;
        public readonly List<GltfMesh> Meshes = new List<GltfMesh>();
        public readonly List<GltfMaterial> Materials = new List<GltfMaterial>();
        public readonly List<GltfImage> Images = new List<GltfImage>();
        public readonly List<GltfTexture> Textures = new List<GltfTexture>();
        public readonly List<GltfNode> Nodes = new List<GltfNode>();
        public readonly List<GltfSkin> Skins = new List<GltfSkin>();
        public readonly List<GltfAnimation> Animations = new List<GltfAnimation>();
        /// <summary>The default scene's root nodes.</summary>
        public int[] SceneRoots = Array.Empty<int>();
        /// <summary>What was skipped (unsupported extensions, sparse accessors, non-triangle primitives…).</summary>
        public readonly List<string> Notes = new List<string>();
    }

    public sealed class GltfMesh
    {
        public string Name;
        public readonly List<GltfPrimitive> Primitives = new List<GltfPrimitive>();
    }

    /// <summary>One draw of a mesh: its own vertices, triangles and material.</summary>
    public sealed class GltfPrimitive
    {
        public Vector3[] Positions;
        public Vector3[] Normals;
        public Vector4[] Tangents;
        public Vector2[] UV0, UV1;
        public Vector4[] Colors;
        /// <summary>Four joint indices per vertex (into the skin's joints), and their four weights.</summary>
        public int[] Joints;
        public float[] Weights;
        /// <summary>Triangle list (counter-clockwise front faces, as glTF has them).</summary>
        public int[] Indices;
        public int Material = -1;
    }

    public enum GltfAlphaMode { Opaque, Mask, Blend }

    public sealed class GltfMaterial
    {
        public string Name;
        public Vector4 BaseColor = Vector4.One;
        public GltfTextureRef BaseColorTexture;
        public float Metallic = 1f, Roughness = 1f;
        public GltfTextureRef MetallicRoughnessTexture;
        public GltfTextureRef NormalTexture;
        public float NormalScale = 1f;
        public GltfTextureRef OcclusionTexture;
        public float OcclusionStrength = 1f;
        public GltfTextureRef EmissiveTexture;
        public Vector3 Emissive;
        public GltfAlphaMode AlphaMode;
        public float AlphaCutoff = 0.5f;
        public bool DoubleSided;
        /// <summary>KHR_materials_unlit.</summary>
        public bool Unlit;
    }

    /// <summary>A texture slot: which texture (-1 = none) and which UV set.</summary>
    public struct GltfTextureRef
    {
        public int Texture;
        public int TexCoord;
        public bool Valid => Texture >= 0;
        public static GltfTextureRef None => new GltfTextureRef { Texture = -1 };
    }

    public sealed class GltfImage
    {
        public string Name;
        public string MimeType;
        /// <summary>The encoded file (PNG / JPEG), or null when it couldn't be found.</summary>
        public byte[] Data;
        public string Uri;
    }

    public enum GltfWrap { Repeat, Clamp, Mirror }

    public sealed class GltfTexture
    {
        public int Image = -1;
        public GltfWrap WrapS = GltfWrap.Repeat, WrapT = GltfWrap.Repeat;
        public bool Nearest;
    }

    public sealed class GltfNode
    {
        public string Name;
        public int Parent = -1;
        public int[] Children = Array.Empty<int>();
        public Vector3 Translation;
        public Quaternion Rotation = Quaternion.Identity;
        public Vector3 Scale = Vector3.One;
        public int Mesh = -1, Skin = -1;
    }

    public sealed class GltfSkin
    {
        public string Name;
        /// <summary>Node indices of the joints, in the order vertex joint indices use.</summary>
        public int[] Joints;
        /// <summary>One per joint (identity when the file has none); column-vector glTF matrices transposed into System.Numerics.</summary>
        public Matrix4x4[] InverseBind;
        public int SkeletonRoot = -1;
    }

    public sealed class GltfAnimation
    {
        public string Name;
        public readonly List<GltfChannel> Channels = new List<GltfChannel>();
        public float Length;
    }

    public enum GltfPath { Translation, Rotation, Scale, Weights }
    public enum GltfInterpolation { Linear, Step, CubicSpline }

    /// <summary>One animated property of one node: key times and values (3 floats per key for translation and scale, 4
    /// for rotation x,y,z,w; cubic splines hold in-tangent, value, out-tangent per key, as glTF lays them out).</summary>
    public sealed class GltfChannel
    {
        public int Node;
        public GltfPath Path;
        public GltfInterpolation Interpolation;
        public float[] Times;
        public float[] Values;
    }
}
