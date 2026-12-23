using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Kettle.Platform;
using SDL;
using Vortice.Vulkan;
using static Vortice.Vulkan.Vulkan;

namespace Kettle.Gpu.Vulkan;

/// <summary>Puts the direct Vulkan back end behind <see cref="GpuDevice"/>: KETTLE_GPU_BACKEND=vulkan then picks it.
/// Called only where the player is built with the direct back ends (the Kettle.Gpu.Direct switch).</summary>
public static class VulkanGpu
{
    public static void Register() => GpuDevice.Direct ??= () => new VulkanBackEnd();

    /// <summary>With KETTLE_GPU_DEBUG=1 and the Khronos validation layer installed: whether it is on, and what it has
    /// said (warnings and errors, also written to stderr).</summary>
    public static bool Validating { get; internal set; }
    public static int ValidationMessages;
    public static string LastValidationMessage;

    [UnmanagedCallersOnly]
    internal static unsafe uint Report(VkDebugUtilsMessageSeverityFlagsEXT severity, VkDebugUtilsMessageTypeFlagsEXT type,
        VkDebugUtilsMessengerCallbackDataEXT* data, void* user)
    {
        LastValidationMessage = Marshal.PtrToStringUTF8((nint)data->pMessage);
        Interlocked.Increment(ref ValidationMessages);
        Console.Error.WriteLine($"vulkan {severity}: {LastValidationMessage}");
        return 0;
    }
}

/// <summary>
/// M15's direct Vulkan back end (Vulkan 1.3: dynamic rendering, timeline semaphores). Slice U1a: headless only;
/// textures, buffers, clear passes and reading frames back. Shaders, pipelines and draws come next ("not yet").
/// Synchronisation is deliberately simple for now: a full barrier around each copy and each layout change.
/// </summary>
internal sealed unsafe class VulkanBackEnd : GpuBackEnd
{
    const int Slots = 2;   // frames in flight

    VkInstance instance;
    VkInstanceApi vki;
    VkDebugUtilsMessengerEXT messenger;
    VkPhysicalDevice physical;
    VkDevice device;
    VkDeviceApi vk;
    VkQueue queue;
    uint family;
    VkPhysicalDeviceMemoryProperties memory;
    VkSemaphore timeline;
    ulong submitted;   // the timeline value of the last submit
    readonly VkCommandPool[] pools = new VkCommandPool[Slots];
    readonly VkCommandBuffer[] cmds = new VkCommandBuffer[Slots];
    readonly ulong[] slotDone = new ulong[Slots];
    int slot;
    long frames;
    VkCommandBuffer cmd;
    Tex passColor, passDepth;
    Buf readBuffer;

    sealed class Tex
    {
        public VkImage Image; public VkDeviceMemory Memory; public VkImageView View;
        public VkImageLayout Layout; public VkImageAspectFlags Aspect; public bool Sampled;
        public Buf Rows;   // staging for in-frame row uploads
    }

    sealed class Buf
    {
        public VkBuffer Buffer; public VkDeviceMemory Memory; public byte* Mapped; public ulong Size;
        public Buf Staging;   // host-visible, one copy per frame in flight
    }

    public VulkanBackEnd()
    {
        Check(vkInitialize(), "loading Vulkan");
        Driver = "vulkan"; Bytecode = ShaderBytecode.Spirv;
        var app = new VkApplicationInfo { apiVersion = VkVersion.Version_1_3 };
        var ici = new VkInstanceCreateInfo { pApplicationInfo = &app };
        byte* validation = (byte*)Unsafe.AsPointer(ref MemoryMarshal.GetReference("VK_LAYER_KHRONOS_validation\0"u8));
        byte* debugUtils = (byte*)Unsafe.AsPointer(ref MemoryMarshal.GetReference("VK_EXT_debug_utils\0"u8));
        bool validating = Environment.GetEnvironmentVariable("KETTLE_GPU_DEBUG") == "1" && HasLayer("VK_LAYER_KHRONOS_validation");
        if (validating)
        {
            ici.enabledLayerCount = 1; ici.ppEnabledLayerNames = &validation;
            ici.enabledExtensionCount = 1; ici.ppEnabledExtensionNames = &debugUtils;
        }
        VkInstance inst;
        Check(vkCreateInstance(&ici, &inst), "vkCreateInstance");
        instance = inst;
        vki = GetApi(instance);
        if (validating)
        {
            var mci = new VkDebugUtilsMessengerCreateInfoEXT
            {
                messageSeverity = VkDebugUtilsMessageSeverityFlagsEXT.Warning | VkDebugUtilsMessageSeverityFlagsEXT.Error,
                messageType = VkDebugUtilsMessageTypeFlagsEXT.General | VkDebugUtilsMessageTypeFlagsEXT.Validation,
                pfnUserCallback = &VulkanGpu.Report,
            };
            Check(vki.vkCreateDebugUtilsMessengerEXT(&mci, out messenger), "vkCreateDebugUtilsMessengerEXT");
            VulkanGpu.Validating = true;
        }
        physical = PickDevice(out family);
        vki.vkGetPhysicalDeviceMemoryProperties(physical, out memory);
        var props = vki.vkGetPhysicalDeviceProperties(physical);
        Adapter = $"{Marshal.PtrToStringUTF8((nint)props.deviceName)}, Vulkan {props.apiVersion.Major}.{props.apiVersion.Minor}.{props.apiVersion.Patch}";

        float priority = 1;
        var qci = new VkDeviceQueueCreateInfo { queueFamilyIndex = family, queueCount = 1, pQueuePriorities = &priority };
        var f13 = new VkPhysicalDeviceVulkan13Features { dynamicRendering = true, synchronization2 = true };
        var f12 = new VkPhysicalDeviceVulkan12Features { timelineSemaphore = true, pNext = &f13 };
        var f2 = new VkPhysicalDeviceFeatures2 { pNext = &f12 };
        var dci = new VkDeviceCreateInfo { pNext = &f2, queueCreateInfoCount = 1, pQueueCreateInfos = &qci };
        VkDevice dev;
        Check(vki.vkCreateDevice(physical, &dci, &dev), "vkCreateDevice");
        device = dev;
        vk = GetApi(instance, device);
        VkQueue q;
        vk.vkGetDeviceQueue(family, 0, &q);
        queue = q;

        var tci = new VkSemaphoreTypeCreateInfo { semaphoreType = VkSemaphoreType.Timeline, initialValue = 0 };
        var sci = new VkSemaphoreCreateInfo { pNext = &tci };
        VkSemaphore sem;
        Check(vk.vkCreateSemaphore(&sci, &sem), "vkCreateSemaphore");
        timeline = sem;
        for (int i = 0; i < Slots; i++)
        {
            Check(vk.vkCreateCommandPool(VkCommandPoolCreateFlags.Transient, family, out pools[i]), "vkCreateCommandPool");
            var ai = new VkCommandBufferAllocateInfo { commandPool = pools[i], level = VkCommandBufferLevel.Primary, commandBufferCount = 1 };
            VkCommandBuffer c;
            Check(vk.vkAllocateCommandBuffers(&ai, &c), "vkAllocateCommandBuffers");
            cmds[i] = c;
        }
    }

    static bool HasLayer(string name)
    {
        uint n = 0;
        vkEnumerateInstanceLayerProperties(&n, null);
        var layers = new VkLayerProperties[n];
        fixed (VkLayerProperties* p = layers) vkEnumerateInstanceLayerProperties(&n, p);
        foreach (var l in layers) if (Marshal.PtrToStringUTF8((nint)l.layerName) == name) return true;
        return false;
    }

    VkPhysicalDevice PickDevice(out uint queueFamily)
    {
        uint n = 0;
        vki.vkEnumeratePhysicalDevices(&n, null);
        if (n == 0) throw new InvalidOperationException("no Vulkan device");
        var list = stackalloc VkPhysicalDevice[(int)n];
        vki.vkEnumeratePhysicalDevices(&n, list);
        VkPhysicalDevice best = default;
        queueFamily = 0;
        int bestScore = -1;
        var qs = stackalloc VkQueueFamilyProperties[64];   // once, outside the loop (a device has a handful of families)
        for (int i = 0; i < n; i++)
        {
            var p = vki.vkGetPhysicalDeviceProperties(list[i]);
            if (p.apiVersion < VkVersion.Version_1_3) continue;
            uint qn = 0;
            vki.vkGetPhysicalDeviceQueueFamilyProperties(list[i], &qn, null);
            qn = Math.Min(qn, 64u);
            vki.vkGetPhysicalDeviceQueueFamilyProperties(list[i], &qn, qs);
            int fam = -1;
            for (int q = 0; q < qn && fam < 0; q++) if ((qs[q].queueFlags & VkQueueFlags.Graphics) != 0) fam = q;
            if (fam < 0) continue;
            int score = p.deviceType switch { VkPhysicalDeviceType.DiscreteGpu => 3, VkPhysicalDeviceType.IntegratedGpu => 2, VkPhysicalDeviceType.Cpu => 0, _ => 1 };
            if (score > bestScore) { bestScore = score; best = list[i]; queueFamily = (uint)fam; }
        }
        if (bestScore < 0) throw new InvalidOperationException("no Vulkan 1.3 device with a graphics queue");
        return best;
    }

    static void Check(VkResult r, string what)
    {
        if (r != VkResult.Success) throw new InvalidOperationException($"{what}: {r}");
    }

    [System.Runtime.CompilerServices.MethodImpl(System.Runtime.CompilerServices.MethodImplOptions.NoInlining)]
    static NotSupportedException NotYet(string what) => new($"not yet: {what} on the direct Vulkan back end");

    static Tex T(GpuTexture t) => (Tex)GCHandle.FromIntPtr(t.Native).Target!;
    static Buf B(nint handle) => (Buf)GCHandle.FromIntPtr(handle).Target!;

    // ---- the device ----

    public override bool Alive => device.IsNotNull;
    public override void Claim(SDL_Window* window) => throw NotYet("a window");
    public override bool SupportsOutput(SDL_Window* window, DisplayOutput output) => output == DisplayOutput.Sdr;
    public override bool SetOutput(SDL_Window* window, DisplayOutput output) => output == DisplayOutput.Sdr;
    public override void SetVSync(SDL_Window* window, bool on) { }

    public override bool SupportsFormat(GpuFormat format)
    {
        vki.vkGetPhysicalDeviceFormatProperties(physical, Format(format), out var p);
        return (p.optimalTilingFeatures & VkFormatFeatureFlags.SampledImage) != 0;
    }

    public override void WaitIdle() { if (device.IsNotNull) vk.vkDeviceWaitIdle(); }

    public override void Release(SDL_Window* window)
    {
        WaitIdle();
        if (readBuffer != null) { Free(readBuffer); readBuffer = null; }
    }

    public override void Dispose()
    {
        if (device.IsNull) return;
        vk.vkDeviceWaitIdle();
        for (int i = 0; i < Slots; i++) vk.vkDestroyCommandPool(pools[i]);
        vk.vkDestroySemaphore(timeline);
        vk.vkDestroyDevice();
        device = default;
        if (messenger.IsNotNull) vki.vkDestroyDebugUtilsMessengerEXT(messenger);
        vki.vkDestroyInstance();
        instance = default;
    }

    // ---- memory ----

    uint MemoryType(uint bits, VkMemoryPropertyFlags want)
    {
        for (int i = 0; i < memory.memoryTypeCount; i++)
            if ((bits & (1u << i)) != 0 && (memory.memoryTypes[i].propertyFlags & want) == want) return (uint)i;
        throw new InvalidOperationException($"no Vulkan memory that is {want}");
    }

    VkDeviceMemory Allocate(VkMemoryRequirements req, VkMemoryPropertyFlags want)
    {
        var ai = new VkMemoryAllocateInfo { allocationSize = req.size, memoryTypeIndex = MemoryType(req.memoryTypeBits, want) };
        VkDeviceMemory m;
        Check(vk.vkAllocateMemory(&ai, &m), "vkAllocateMemory");
        return m;
    }

    Buf MakeBuffer(ulong size, VkBufferUsageFlags usage, bool host)
    {
        var bci = new VkBufferCreateInfo { size = size, usage = usage, sharingMode = VkSharingMode.Exclusive };
        VkBuffer buffer;
        Check(vk.vkCreateBuffer(&bci, &buffer), "vkCreateBuffer");
        vk.vkGetBufferMemoryRequirements(buffer, out var req);
        var mem = Allocate(req, host ? VkMemoryPropertyFlags.HostVisible | VkMemoryPropertyFlags.HostCoherent : VkMemoryPropertyFlags.DeviceLocal);
        Check(vk.vkBindBufferMemory(buffer, mem, 0), "vkBindBufferMemory");
        var b = new Buf { Buffer = buffer, Memory = mem, Size = size };
        if (host)
        {
            void* p;
            Check(vk.vkMapMemory(mem, 0, size, 0, &p), "vkMapMemory");
            b.Mapped = (byte*)p;
        }
        return b;
    }

    void Free(Buf b)
    {
        if (b.Staging != null) Free(b.Staging);
        vk.vkDestroyBuffer(b.Buffer);
        vk.vkFreeMemory(b.Memory);
    }

    // ---- synchronisation ----

    void Barrier(VkCommandBuffer c)
    {
        var m = new VkMemoryBarrier { srcAccessMask = VkAccessFlags.MemoryWrite, dstAccessMask = VkAccessFlags.MemoryRead | VkAccessFlags.MemoryWrite };
        vk.vkCmdPipelineBarrier(c, VkPipelineStageFlags.AllCommands, VkPipelineStageFlags.AllCommands, 0, 1, &m, 0, null, 0, null);
    }

    void Transition(VkCommandBuffer c, Tex t, VkImageLayout to)
    {
        if (t.Layout == to) return;
        var b = new VkImageMemoryBarrier
        {
            srcAccessMask = VkAccessFlags.MemoryWrite, dstAccessMask = VkAccessFlags.MemoryRead | VkAccessFlags.MemoryWrite,
            oldLayout = t.Layout, newLayout = to, srcQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED, dstQueueFamilyIndex = VK_QUEUE_FAMILY_IGNORED,
            image = t.Image, subresourceRange = new VkImageSubresourceRange(t.Aspect, 0, VK_REMAINING_MIP_LEVELS, 0, 1),
        };
        vk.vkCmdPipelineBarrier(c, VkPipelineStageFlags.AllCommands, VkPipelineStageFlags.AllCommands, 0, 0, null, 0, null, 1, &b);
        t.Layout = to;
    }

    /// <summary>Submits <paramref name="c"/>, signalling the next timeline value, which it returns.</summary>
    ulong Submit(VkCommandBuffer c)
    {
        Check(vk.vkEndCommandBuffer(c), "vkEndCommandBuffer");
        ulong value = ++submitted;
        var sem = timeline;
        var ts = new VkTimelineSemaphoreSubmitInfo { signalSemaphoreValueCount = 1, pSignalSemaphoreValues = &value };
        var si = new VkSubmitInfo { pNext = &ts, commandBufferCount = 1, pCommandBuffers = &c, signalSemaphoreCount = 1, pSignalSemaphores = &sem };
        Check(vk.vkQueueSubmit(queue, 1, &si, VkFence.Null), "vkQueueSubmit");
        return value;
    }

    void WaitFor(ulong value)
    {
        var sem = timeline;
        var wi = new VkSemaphoreWaitInfo { semaphoreCount = 1, pSemaphores = &sem, pValues = &value };
        Check(vk.vkWaitSemaphores(&wi, ulong.MaxValue), "vkWaitSemaphores");
    }

    /// <summary>Records into a one-off command buffer and waits for it (load time).</summary>
    VkCommandBuffer BeginOnce()
    {
        WaitFor(slotDone[slot]);
        Check(vk.vkResetCommandPool(pools[slot], 0), "vkResetCommandPool");
        var bi = new VkCommandBufferBeginInfo { flags = VkCommandBufferUsageFlags.OneTimeSubmit };
        Check(vk.vkBeginCommandBuffer(cmds[slot], &bi), "vkBeginCommandBuffer");
        return cmds[slot];
    }

    // ---- resources ----

    public override void Create(GpuTexture t, bool sampled, bool target)
    {
        bool depth = t.Format == GpuFormat.Depth32F;
        var usage = VkImageUsageFlags.TransferSrc | VkImageUsageFlags.TransferDst;
        if (target) usage |= depth ? VkImageUsageFlags.DepthStencilAttachment : VkImageUsageFlags.ColorAttachment;
        if (sampled) usage |= VkImageUsageFlags.Sampled;
        var format = Format(t.Format);
        var ici = new VkImageCreateInfo
        {
            imageType = VkImageType.Image2D, format = format, extent = new VkExtent3D(t.Width, t.Height, 1),
            mipLevels = (uint)t.Levels, arrayLayers = 1, samples = VkSampleCountFlags.Count1, tiling = VkImageTiling.Optimal,
            usage = usage, sharingMode = VkSharingMode.Exclusive, initialLayout = VkImageLayout.Undefined,
        };
        VkImage image;
        Check(vk.vkCreateImage(&ici, &image), $"texture {t.Name}");
        vk.vkGetImageMemoryRequirements(image, out var req);
        var mem = Allocate(req, VkMemoryPropertyFlags.DeviceLocal);
        Check(vk.vkBindImageMemory(image, mem, 0), "vkBindImageMemory");
        var aspect = depth ? VkImageAspectFlags.Depth : VkImageAspectFlags.Color;
        var vci = new VkImageViewCreateInfo
        {
            image = image, viewType = VkImageViewType.Image2D, format = format, components = VkComponentMapping.Identity,
            subresourceRange = new VkImageSubresourceRange(aspect, 0, (uint)t.Levels, 0, 1),
        };
        VkImageView view;
        Check(vk.vkCreateImageView(&vci, &view), "vkCreateImageView");
        var tex = new Tex { Image = image, Memory = mem, View = view, Layout = VkImageLayout.Undefined, Aspect = aspect, Sampled = sampled };
        t.Native = GCHandle.ToIntPtr(GCHandle.Alloc(tex));
    }

    void CopyIn(VkCommandBuffer c, Tex tex, Buf staging, ulong offset, int level, int x, int y, int w, int h)
    {
        Transition(c, tex, VkImageLayout.TransferDstOptimal);
        var region = new VkBufferImageCopy
        {
            bufferOffset = offset, imageSubresource = new VkImageSubresourceLayers(VkImageAspectFlags.Color, (uint)level, 0, 1),
            imageOffset = new VkOffset3D(x, y, 0), imageExtent = new VkExtent3D(w, h, 1),
        };
        vk.vkCmdCopyBufferToImage(c, staging.Buffer, tex.Image, VkImageLayout.TransferDstOptimal, 1, &region);
        if (tex.Sampled) Transition(c, tex, VkImageLayout.ShaderReadOnlyOptimal);
    }

    public override void UploadNow(GpuTexture t, ReadOnlySpan<byte> pixels, int level)
    {
        int lw = Math.Max(1, t.Width >> level), lh = Math.Max(1, t.Height >> level);
        int size = GpuTexture.LevelSize(t.Format, lw, lh);
        var staging = MakeBuffer((ulong)size, VkBufferUsageFlags.TransferSrc, host: true);
        pixels[..size].CopyTo(new Span<byte>(staging.Mapped, size));
        bool inFrame = cmd.IsNotNull;
        var c = inFrame ? throw NotYet("a load-time upload inside a frame") : BeginOnce();
        CopyIn(c, T(t), staging, 0, level, 0, 0, lw, lh);
        WaitFor(slotDone[slot] = Submit(c));
        Free(staging);
    }

    public override void Release(GpuTexture t)
    {
        if (t.Native == 0) return;
        var h = GCHandle.FromIntPtr(t.Native);
        var tex = (Tex)h.Target!;
        h.Free();
        if (device.IsNull) return;
        // a texture may still be drawn with in a frame in flight
        WaitFor(submitted);
        vk.vkDestroyImageView(tex.View);
        vk.vkDestroyImage(tex.Image);
        vk.vkFreeMemory(tex.Memory);
        if (tex.Rows != null) Free(tex.Rows);
    }

    public override void Create(GpuBuffer b, BufferUsage usage, string name)
    {
        var u = VkBufferUsageFlags.TransferDst;
        if ((usage & BufferUsage.Vertex) != 0) u |= VkBufferUsageFlags.VertexBuffer;
        if ((usage & BufferUsage.Index) != 0) u |= VkBufferUsageFlags.IndexBuffer;
        if ((usage & BufferUsage.Storage) != 0) u |= VkBufferUsageFlags.StorageBuffer;
        var buf = MakeBuffer((ulong)b.Size, u, host: false);
        buf.Staging = MakeBuffer((ulong)b.Size * Slots, VkBufferUsageFlags.TransferSrc, host: true);
        b.Native = GCHandle.ToIntPtr(GCHandle.Alloc(buf));
    }

    void CopyIn(VkCommandBuffer c, Buf buf, ReadOnlySpan<byte> data, int offset)
    {
        ulong from = (ulong)slot * buf.Size + (ulong)offset;
        data.CopyTo(new Span<byte>(buf.Staging.Mapped + from, data.Length));
        Barrier(c);
        var region = new VkBufferCopy { srcOffset = from, dstOffset = (ulong)offset, size = (ulong)data.Length };
        vk.vkCmdCopyBuffer(c, buf.Staging.Buffer, buf.Buffer, 1, &region);
        Barrier(c);
    }

    public override void UploadNow(GpuBuffer b, ReadOnlySpan<byte> data)
    {
        if (cmd.IsNotNull) throw NotYet("a load-time upload inside a frame");
        var c = BeginOnce();
        CopyIn(c, B(b.Native), data, 0);
        WaitFor(slotDone[slot] = Submit(c));
    }

    public override void Release(GpuBuffer b)
    {
        if (b.Native == 0) return;
        var h = GCHandle.FromIntPtr(b.Native);
        var buf = (Buf)h.Target!;
        h.Free();
        if (device.IsNull) return;
        WaitFor(submitted);
        Free(buf);
    }

    public override nint CreateShader(byte[] code, ShaderStage stage, string entry, int samplers, int uniformBuffers, int storageBuffers) => throw NotYet("shaders");
    public override void ReleaseShader(nint shader) { }
    public override nint CreateSampler(bool linear, bool clamp, bool mirror, bool compare, int anisotropy) => throw NotYet("samplers");
    public override void ReleaseSampler(nint sampler) { }
    public override nint CreatePipeline(in PipelineDesc desc) => throw NotYet("pipelines");
    public override void ReleasePipeline(nint pipeline) { }

    // ---- frames ----

    public override void BeginFrame()
    {
        slot = (int)(frames % Slots);
        cmd = BeginOnce();
    }

    public override nint EndFrame(SDL_Window* window, GpuTexture present, bool fence)
    {
        if (window != null) throw NotYet("presenting to a window");
        ulong value = slotDone[slot] = Submit(cmd);
        cmd = default; frames++;
        return fence ? (nint)value : 0;
    }

    public override void EndFrameAndRead(GpuTexture target, Span<byte> into)
    {
        int size = target.Width * target.Height * GpuTexture.BytesPerPixel(target.Format);
        if (readBuffer == null || readBuffer.Size != (ulong)size)
        {
            if (readBuffer != null) { WaitFor(submitted); Free(readBuffer); }
            readBuffer = MakeBuffer((ulong)size, VkBufferUsageFlags.TransferDst, host: true);
        }
        CopyOut(T(target), readBuffer, target.Width, target.Height);
        WaitFor(slotDone[slot] = Submit(cmd));
        new ReadOnlySpan<byte>(readBuffer.Mapped, size).CopyTo(into);
        cmd = default; frames++;
    }

    void CopyOut(Tex tex, Buf to, int w, int h)
    {
        var back = tex.Layout;
        Transition(cmd, tex, VkImageLayout.TransferSrcOptimal);
        var region = new VkBufferImageCopy
        {
            imageSubresource = new VkImageSubresourceLayers(tex.Aspect, 0, 0, 1), imageExtent = new VkExtent3D(w, h, 1),
        };
        vk.vkCmdCopyImageToBuffer(cmd, tex.Image, VkImageLayout.TransferSrcOptimal, to.Buffer, 1, &region);
        if (back != VkImageLayout.Undefined) Transition(cmd, tex, back);
        Barrier(cmd);   // the copy's writes, made visible to the host once the timeline says so
    }

    public override void SubmitAndWait()
    {
        WaitFor(slotDone[slot] = Submit(cmd));
        cmd = BeginOnce();
    }

    public override void Abandon(bool inPass)
    {
        if (cmd.IsNull) return;
        if (inPass) EndPass();
        var c = cmd;
        cmd = default;
        // refused (a lost device): the slot's last finished value stays, and the next frame's own calls report it
        try { slotDone[slot] = Submit(c); frames++; }
        catch (InvalidOperationException) { submitted = slotDone[slot]; }
    }

    public override void Upload(GpuBuffer b, ReadOnlySpan<byte> data, int offset, bool whole) => CopyIn(cmd, B(b.Native), data, offset);

    public override void UploadRegion(GpuTexture t, ReadOnlySpan<byte> pixels, int x, int y, int w, int rows)
    {
        var tex = T(t);
        ulong full = (ulong)(t.Width * t.Height * GpuTexture.BytesPerPixel(t.Format));
        tex.Rows ??= MakeBuffer(full * Slots, VkBufferUsageFlags.TransferSrc, host: true);
        int size = rows * w * GpuTexture.BytesPerPixel(t.Format);
        ulong from = (ulong)slot * full;
        pixels[..size].CopyTo(new Span<byte>(tex.Rows.Mapped + from, size));
        CopyIn(cmd, tex, tex.Rows, from, 0, x, y, w, rows);
    }

    public override void BeginPass(in ColorTarget color, in DepthTarget depth)
    {
        passColor = color.Texture != null ? T(color.Texture) : null;
        passDepth = depth.Texture != null ? T(depth.Texture) : null;
        var c = new VkRenderingAttachmentInfo();
        var d = new VkRenderingAttachmentInfo();
        var size = color.Texture ?? depth.Texture!;
        var area = new VkRect2D(0, 0, (uint)size.Width, (uint)size.Height);
        if (passColor != null)
        {
            Transition(cmd, passColor, VkImageLayout.ColorAttachmentOptimal);
            c.imageView = passColor.View; c.imageLayout = VkImageLayout.ColorAttachmentOptimal;
            c.loadOp = color.Load ? VkAttachmentLoadOp.Load : VkAttachmentLoadOp.Clear; c.storeOp = VkAttachmentStoreOp.Store;
            c.clearValue = new VkClearValue(color.Clear.X, color.Clear.Y, color.Clear.Z, color.Clear.W);
        }
        if (passDepth != null)
        {
            Transition(cmd, passDepth, VkImageLayout.DepthStencilAttachmentOptimal);
            d.imageView = passDepth.View; d.imageLayout = VkImageLayout.DepthStencilAttachmentOptimal;
            d.loadOp = depth.Load ? VkAttachmentLoadOp.Load : VkAttachmentLoadOp.Clear; d.storeOp = VkAttachmentStoreOp.Store;
            d.clearValue = new VkClearValue(depth.Clear, 0);
        }
        var ri = new VkRenderingInfo
        {
            renderArea = area, layerCount = 1,
            colorAttachmentCount = passColor != null ? 1u : 0u, pColorAttachments = passColor != null ? &c : null,
            pDepthAttachment = passDepth != null ? &d : null,
        };
        vk.vkCmdBeginRendering(cmd, &ri);
    }

    public override void EndPass()
    {
        vk.vkCmdEndRendering(cmd);
        // targets read later in the frame are sampled: move them now, outside any pass
        if (passColor is { Sampled: true }) Transition(cmd, passColor, VkImageLayout.ShaderReadOnlyOptimal);
        if (passDepth is { Sampled: true }) Transition(cmd, passDepth, VkImageLayout.ShaderReadOnlyOptimal);
        passColor = passDepth = null;
    }

    // ---- in a pass (next slice) ----

    public override void Bind(GpuPipeline p) => throw NotYet("pipelines");
    public override void BindVertices(GpuBuffer b) => throw NotYet("vertex buffers");
    public override void BindIndices(GpuBuffer b) => throw NotYet("index buffers");
    public override void BindFragmentTexture(int slot, GpuTexture t, GpuSampler s) => throw NotYet("textures in a pass");
    public override void BindVertexStorage(int slot, GpuBuffer b) => throw NotYet("storage buffers");
    public override void BindFragmentStorage(int slot, GpuBuffer b) => throw NotYet("storage buffers");
    public override void Uniforms(bool vertex, int slot, void* data, int size) => throw NotYet("uniforms");
    public override void Scissor(int x, int y, int width, int height) => throw NotYet("scissors");
    public override void Viewport(int x, int y, int width, int height) => throw NotYet("viewports");
    public override void DrawIndexed(int indices, int instances, int firstIndex) => throw NotYet("draws");
    public override void Draw(int vertices, int instances, int firstVertex) => throw NotYet("draws");

    // ---- reading frames back ----

    public override nint CreateDownload(int bytes) => GCHandle.ToIntPtr(GCHandle.Alloc(MakeBuffer((ulong)bytes, VkBufferUsageFlags.TransferDst, host: true)));

    public override void ReleaseDownload(nint buffer)
    {
        var h = GCHandle.FromIntPtr(buffer);
        var b = (Buf)h.Target!;
        h.Free();
        if (device.IsNull) return;
        WaitFor(submitted);
        Free(b);
    }

    public override void CopyToDownload(GpuTexture source, nint buffer) => CopyOut(T(source), B(buffer), source.Width, source.Height);

    public override bool FenceDone(nint fence, bool wait)
    {
        if (wait) { WaitFor((ulong)fence); return true; }
        ulong value;
        vk.vkGetSemaphoreCounterValue(timeline, &value);
        return value >= (ulong)fence;
    }

    public override void ReleaseFence(nint fence) { }

    public override void ReadDownload(nint buffer, Span<byte> into) => new ReadOnlySpan<byte>(B(buffer).Mapped, into.Length).CopyTo(into);

    static VkFormat Format(GpuFormat f) => f switch
    {
        GpuFormat.Rgba8Srgb => VkFormat.R8G8B8A8Srgb,
        GpuFormat.Rgba8 => VkFormat.R8G8B8A8Unorm,
        GpuFormat.Rgba16F => VkFormat.R16G16B16A16Sfloat,
        GpuFormat.Depth32F => VkFormat.D32Sfloat,
        GpuFormat.R8 => VkFormat.R8Unorm,
        GpuFormat.Bc7Srgb => VkFormat.Bc7SrgbBlock,
        GpuFormat.Bc7 => VkFormat.Bc7UnormBlock,
        GpuFormat.Bc5 => VkFormat.Bc5UnormBlock,
        GpuFormat.Astc4x4Srgb => VkFormat.Astc4x4SrgbBlock,
        GpuFormat.Astc4x4 => VkFormat.Astc4x4UnormBlock,
        _ => VkFormat.Undefined,
    };
}
