using System.Runtime.InteropServices;
using System.Text;

namespace Kettle.Platform;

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

    /// <summary>Asks the GPU API for the adapter named <paramref name="adapter"/> (SDL's name for it). Only Vulkan is
    /// asked today: a throwaway instance, the device whose name matches, its extensions. Nothing is kept.</summary>
    internal static GpuCapabilities Probe(string driver, string adapter)
    {
        if (driver != "vulkan") return new GpuCapabilities { Source = $"{driver}: not asked until its direct back end" };
        try { return VulkanProbe.Ask(adapter); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            return new GpuCapabilities { Source = "vulkan: " + e.Message };
        }
    }
}

public sealed unsafe partial class GpuDevice
{
    GpuCapabilities capabilities;

    /// <summary>What the GPU can do beyond SDL3 GPU (asked once, on first use; never per frame).</summary>
    public GpuCapabilities Capabilities => capabilities ??= GpuCapabilities.Probe(Driver, Adapter);
}

/// <summary>Just enough Vulkan, by hand, to list a device's extensions (no bindings package for this).</summary>
static unsafe class VulkanProbe
{
    const uint ApplicationInfo = 0, InstanceCreateInfo = 1;

    [StructLayout(LayoutKind.Sequential)]
    struct VkApplicationInfo { public uint sType; public void* pNext; public byte* appName; public uint appVersion; public byte* engineName; public uint engineVersion; public uint apiVersion; }

    [StructLayout(LayoutKind.Sequential)]
    struct VkInstanceCreateInfo { public uint sType; public void* pNext; public uint flags; public VkApplicationInfo* app; public uint layerCount; public byte** layers; public uint extensionCount; public byte** extensions; }

    internal static GpuCapabilities Ask(string adapter)
    {
        string lib = OperatingSystem.IsWindows() ? "vulkan-1.dll" : OperatingSystem.IsMacOS() ? "libvulkan.1.dylib" : "libvulkan.so.1";
        if (!NativeLibrary.TryLoad(lib, out var handle)) throw new DllNotFoundException($"no {lib}");
        try
        {
            var getProc = (delegate* unmanaged<void*, byte*, void*>)NativeLibrary.GetExport(handle, "vkGetInstanceProcAddr");
            void* Proc(void* instance, string name)
            {
                var bytes = Encoding.ASCII.GetBytes(name + "\0");
                fixed (byte* p = bytes) return getProc(instance, p);
            }
            var create = (delegate* unmanaged<VkInstanceCreateInfo*, void*, void**, int>)Proc(null, "vkCreateInstance");
            if (create == null) throw new InvalidOperationException("no vkCreateInstance");
            var app = new VkApplicationInfo { sType = ApplicationInfo, apiVersion = (1u << 22) | (2u << 12) };
            var info = new VkInstanceCreateInfo { sType = InstanceCreateInfo, app = &app };
            void* instance;
            int made = create(&info, null, &instance);
            if (made != 0) throw new InvalidOperationException($"vkCreateInstance: {made}");
            try
            {
                var destroyed = (delegate* unmanaged<void*, void*, void>)Proc(instance, "vkDestroyInstance");
                var devices = (delegate* unmanaged<void*, uint*, void**, int>)Proc(instance, "vkEnumeratePhysicalDevices");
                var properties = (delegate* unmanaged<void*, byte*, void>)Proc(instance, "vkGetPhysicalDeviceProperties");
                var extensions = (delegate* unmanaged<void*, byte*, uint*, byte*, int>)Proc(instance, "vkEnumerateDeviceExtensionProperties");
                uint n = 0;
                devices(instance, &n, null);
                var list = new void*[Math.Max(n, 1)];
                fixed (void** l = list) devices(instance, &n, l);
                void* chosen = null;
                string chosenName = null;
                var props = new byte[2048];   // VkPhysicalDeviceProperties is ~830 bytes; the name is at byte 20
                for (int i = 0; i < n; i++)
                {
                    fixed (byte* p = props) properties(list[i], p);
                    string name = Encoding.UTF8.GetString(props, 20, Math.Max(0, Array.IndexOf(props, (byte)0, 20) - 20));
                    if (chosen == null || adapter != null && adapter.StartsWith(name, StringComparison.Ordinal)) { chosen = list[i]; chosenName = name; }
                }
                if (chosen == null) return new GpuCapabilities { Source = "vulkan: no device" };
                uint count = 0;
                extensions(chosen, null, &count, null);
                const int Stride = 260;   // VkExtensionProperties: char[256] + uint
                var ext = new byte[Math.Max(count, 1) * Stride];
                fixed (byte* e = ext) extensions(chosen, null, &count, e);
                var names = new HashSet<string>(StringComparer.Ordinal);
                for (int i = 0; i < count; i++)
                {
                    int at = i * Stride, end = Array.IndexOf(ext, (byte)0, at, 256);
                    names.Add(Encoding.ASCII.GetString(ext, at, (end < 0 ? at + 256 : end) - at));
                }
                if (destroyed != null) destroyed(instance, null);
                instance = null;
                return new GpuCapabilities
                {
                    RayQuery = names.Contains("VK_KHR_acceleration_structure") && names.Contains("VK_KHR_ray_query"),
                    RayTracingPipeline = names.Contains("VK_KHR_acceleration_structure") && names.Contains("VK_KHR_ray_tracing_pipeline"),
                    MeshShaders = names.Contains("VK_EXT_mesh_shader"),
                    Bindless = names.Contains("VK_EXT_descriptor_indexing") && names.Contains("VK_KHR_buffer_device_address"),
                    Source = $"vulkan: {chosenName}, {count} extensions",
                };
            }
            finally
            {
                if (instance != null) ((delegate* unmanaged<void*, void*, void>)Proc(instance, "vkDestroyInstance"))(instance, null);
            }
        }
        finally { NativeLibrary.Free(handle); }
    }
}
