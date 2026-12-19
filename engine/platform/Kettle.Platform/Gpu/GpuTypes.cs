using System.Numerics;

namespace Kettle.Platform;

/// <summary>The texture formats the engine renders with. (SDL's types never leave the platform layer.)</summary>
public enum GpuFormat
{
    Rgba8Srgb, Rgba8, Rgba16F, Depth32F, R8,
    // block-compressed, 4×4 texels per 16-byte block: sampled only (made from cooked KTX2 levels)
    Bc7Srgb, Bc7, Bc5, Astc4x4Srgb, Astc4x4,
}
/// <summary>The shader bytecode a device takes: SPIR-V on Vulkan, DXIL on Direct3D 12, MSL on Metal.</summary>
public enum ShaderBytecode { Spirv, Dxil, Msl }
/// <summary>How the window's picture reaches the screen: SDR (8-bit sRGB), HDR10 (10-bit, BT.2020 primaries, PQ
/// encoded) or scRGB (16-bit float, linear BT.709, 1.0 = 80 nits).</summary>
public enum DisplayOutput { Sdr, Hdr10, ScRgb }
public enum ShaderStage { Vertex, Fragment }
public enum VertexFormat { Float2, Float3, Float4 }
public enum CullMode { None, Back, Front }
public enum DepthTest { Off, Less, LessEqual, Always }
/// <summary>Premultiplied: the colour is already multiplied by its alpha (One, OneMinusSrcAlpha).</summary>
public enum BlendMode { Opaque, Alpha, Additive, Premultiplied }
[Flags] public enum BufferUsage { Vertex = 1, Index = 2, Storage = 4 }

public readonly record struct VertexAttribute(int Location, VertexFormat Format, int Offset);

/// <summary>Everything a graphics pipeline is made from. Pipelines are made once, at load, never while drawing.</summary>
public struct PipelineDesc
{
    public GpuShader Vertex, Fragment;
    public VertexAttribute[] Attributes;
    public int Stride;
    public GpuFormat Color;
    public bool HasDepth;
    public DepthTest DepthTest;
    public bool DepthWrite;
    public CullMode Cull;
    public BlendMode Blend;
    /// <summary>No colour target: a depth-only pass (shadow maps).</summary>
    public bool DepthOnly;
    /// <summary>Depth bias in depth units and per unit of slope (shadow casters, against acne).</summary>
    public float DepthBias, SlopeBias;
    public string Name;
}

/// <summary>A colour target of a pass: cleared to <see cref="Clear"/> or kept (when <see cref="Load"/>).</summary>
public struct ColorTarget
{
    public GpuTexture Texture;
    public bool Load;
    public Vector4 Clear;
}

public struct DepthTarget
{
    public GpuTexture Texture;
    public bool Load;
    public float Clear;
}
