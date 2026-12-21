using System.Runtime.InteropServices;
using System.Text;
using Kettle.Platform;

namespace Kettle.Gpu.Vulkan;

/// <summary>Just enough Vulkan, by hand, to list a device's extensions (no bindings package for this).</summary>
public static unsafe class VulkanProbe
{
    const uint ApplicationInfo = 0, InstanceCreateInfo = 1;

    [StructLayout(LayoutKind.Sequential)]
    struct VkApplicationInfo { public uint sType; public void* pNext; public byte* appName; public uint appVersion; public byte* engineName; public uint engineVersion; public uint apiVersion; }

    [StructLayout(LayoutKind.Sequential)]
    struct VkInstanceCreateInfo { public uint sType; public void* pNext; public uint flags; public VkApplicationInfo* app; public uint layerCount; public byte** layers; public uint extensionCount; public byte** extensions; }

    /// <summary>For GpuCapabilities.Prober: only Vulkan is asked today (a throwaway instance, the device whose name
    /// matches SDL's adapter, its extensions; nothing kept). D3D12 and Metal wait for their direct back ends.</summary>
    public static GpuCapabilities Probe(string driver, string adapter)
    {
        if (driver != "vulkan") return new GpuCapabilities { Source = $"{driver}: not asked until its direct back end" };
        try { return Ask(adapter); }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or InvalidOperationException)
        {
            return new GpuCapabilities { Source = "vulkan: " + e.Message };
        }
    }

    static GpuCapabilities Ask(string adapter)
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
