using System.Text;

namespace Kettle.Gpu.Vulkan;

/// <summary>What the GPU under the device can do beyond SDL3 GPU's portable set: what the ultra tier's passes need
/// (ray queries over acceleration structures, mesh shaders, bindless descriptors). Read once, when first asked.
/// <see cref="BackEndHas"/> says whether the back end in use can reach them: SDL3 GPU never can, so on it the ultra tier
/// is its settings without the ray-traced passes.</summary>
public sealed class GpuCapabilities
{
    /// <summary>VK_KHR_acceleration_structure + VK_KHR_ray_query (DXR 1.1, Metal ray queries: once those back ends exist).</summary>
    public bool RayQuery { get; init; }
    /// <summary>VK_KHR_ray_tracing_pipeline.</summary>
    public bool RayTracingPipeline { get; init; }
    /// <summary>VK_EXT_mesh_shader.</summary>
    public bool MeshShaders { get; init; }
    /// <summary>VK_EXT_descriptor_indexing (bindless) with buffer device addresses.</summary>
    public bool Bindless { get; init; }
    /// <summary>The adapter the answers are for (the GPU API's own name for it), or why there are none.</summary>
    public string Source { get; init; } = "";
    /// <summary>The device's back end: "sdl" today (a direct one at milestone 15).</summary>
    public string BackEnd { get; init; } = "sdl";
    /// <summary>The back end can use what the GPU has (false on SDL3 GPU, whatever the GPU).</summary>
    public bool BackEndHas => BackEnd != "sdl";

    public static readonly GpuCapabilities None = new() { Source = "not asked" };

    public override string ToString()
    {
        var sb = new StringBuilder();
        void Add(bool on, string name) { if (on) sb.Append(sb.Length > 0 ? ", " : "").Append(name); }
        Add(RayQuery, "ray queries"); Add(RayTracingPipeline, "ray tracing pipelines"); Add(MeshShaders, "mesh shaders"); Add(Bindless, "bindless");
        return $"{(sb.Length > 0 ? sb.ToString() : "none of the ultra features")} ({Source}; back end {BackEnd})";
    }

    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Kettle.Platform.GpuDevice, GpuCapabilities> asked = new();

    /// <summary>What <paramref name="device"/>'s GPU can do: asked once a device (never per frame), then kept.</summary>
    public static GpuCapabilities Of(Kettle.Platform.GpuDevice device) => asked.GetValue(device, d => VulkanProbe.Probe(d.Driver, d.Adapter));
}

