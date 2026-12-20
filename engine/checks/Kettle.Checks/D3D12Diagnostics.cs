using System.Runtime.InteropServices;
using System.Text;

namespace Kettle.Checks;

/// <summary>D3D12's own account of a removed device, for debugging runs on Windows (KETTLE_GPU_DEBUG=1): the removal
/// reason, DRED's auto-breadcrumbs (each command list's operations and how far the GPU got through them) and page
/// fault, and the debug layer's stored messages. SDL doesn't hand out its ID3D12Device, but D3D12CreateDevice on the
/// same adapter returns the device that already exists there: it is taken (and held) just after SDL makes the device,
/// because once the device is removed D3D12CreateDevice only answers DXGI_ERROR_DEVICE_REMOVED. Only used after a
/// fault; nothing here runs per frame.</summary>
static unsafe class D3D12Diagnostics
{
    static readonly Guid DredSettingsId = new("82bc481c-6b9b-4030-aedb-7ee3d1df1e63");
    static readonly Guid DredId = new("98931d33-5ae8-4791-aa3c-1a73a2934e71");
    static readonly Guid DeviceId = new("189819f1-1db6-4b57-be54-1821339b85f7");
    static readonly Guid InfoQueueId = new("0742a90b-c387-483f-b946-30a7e4e61458");
    const int FeatureLevel11 = 0xb000, DredForcedOn = 2;

    [DllImport("d3d12.dll")] static extern int D3D12GetDebugInterface(Guid* riid, IntPtr* debug);
    [DllImport("d3d12.dll")] static extern int D3D12CreateDevice(IntPtr adapter, int minimumFeatureLevel, Guid* riid, IntPtr* device);

    static bool on;
    static IntPtr held;   // SDL's device, taken right after it was made (one reference, let go with the device)

    /// <summary>Turns DRED's breadcrumbs and page-fault reporting on; before the device is made.</summary>
    internal static void Enable()
    {
        if (!OperatingSystem.IsWindows()) return;
        try
        {
            IntPtr settings;
            Guid id = DredSettingsId;
            if (D3D12GetDebugInterface(&id, &settings) < 0 || settings == 0) { Console.WriteLine("D3D12: DRED isn't available"); return; }
            ((delegate* unmanaged[Stdcall]<IntPtr, int, void>)Slot(settings, 3))(settings, DredForcedOn);   // SetAutoBreadcrumbsEnablement
            ((delegate* unmanaged[Stdcall]<IntPtr, int, void>)Slot(settings, 4))(settings, DredForcedOn);   // SetPageFaultEnablement
            Release(settings);
            on = true;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { }
    }

    /// <summary>Takes hold of the device SDL just made (the default adapter's, as SDL picks it), while it still answers.</summary>
    internal static void Capture()
    {
        if (!on || held != 0) return;
        IntPtr device;
        Guid id = DeviceId;
        int hr = D3D12CreateDevice(0, FeatureLevel11, &id, &device);
        if (hr < 0 || device == 0) { Console.WriteLine($"D3D12: couldn't take hold of the device: {Hr(hr)}"); return; }
        held = device;
    }

    /// <summary>Lets go of the held device (before the GPU device is disposed, so the lost one can go).</summary>
    internal static void Forget()
    {
        if (held != 0) { Release(held); held = 0; }
    }

    /// <summary>What D3D12 knows about the removal, as lines for the log; null when DRED wasn't turned on.</summary>
    internal static string Report()
    {
        if (!on) return null;
        var sb = new StringBuilder("D3D12 after the device was lost:\n");
        if (held == 0) return sb.Append("  no device held (taken when SDL made it)").ToString();
        IntPtr device = held;
        {
            int reason = ((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(device, 37))(device);   // GetDeviceRemovedReason
            sb.Append("  removal reason: ").Append(Hr(reason));
            if (reason == 0) sb.Append(" (not removed: this may be another adapter's device, not SDL's)");
            sb.Append('\n');
            if (Query(device, DredId) is var dred && dred != 0)
            {
                Breadcrumbs(dred, sb);
                PageFault(dred, sb);
                Release(dred);
            }
            if (Query(device, InfoQueueId) is var queue && queue != 0)
            {
                Messages(queue, sb);
                Release(queue);
            }
            else sb.Append("  no info queue (the debug layer isn't on)\n");
        }
        return sb.ToString();
    }

    // D3D12_AUTO_BREADCRUMB_NODE (x64): names 0..24, list 32, queue 40, BreadcrumbCount 48, pLastBreadcrumbValue 56,
    // pCommandHistory 64, pNext 72
    static void Breadcrumbs(IntPtr dred, StringBuilder sb)
    {
        IntPtr head = 0;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(dred, 3))(dred, &head);   // GetAutoBreadcrumbsOutput
        if (hr < 0) { sb.Append("  breadcrumbs: ").Append(Hr(hr)).Append('\n'); return; }
        int lists = 0, shown = 0;
        for (byte* n = (byte*)head; n != null && lists < 256; n = *(byte**)(n + 72), lists++)
        {
            uint count = *(uint*)(n + 48);
            uint* last = *(uint**)(n + 56);
            int* ops = *(int**)(n + 64);
            uint done = last == null ? 0 : *last;
            if (done >= count || shown >= 4) continue;   // finished lists say nothing
            shown++;
            string list = Name(*(IntPtr*)(n + 0), *(IntPtr*)(n + 8)), queue = Name(*(IntPtr*)(n + 16), *(IntPtr*)(n + 24));
            sb.Append($"  command list {list} on queue {queue}: {done} of {count} operations done\n   ");
            // every draw counted so the stop can be matched to a pass; the ops around the stop named
            int draws = 0, passes = 0;
            for (uint i = 0; i < count && i < done; i++)
            {
                if (ops[i] is 3 or 4) draws++;
                if (ops[i] == 12) passes++;
            }
            sb.Append($" before the stop: {draws} draws, {passes} render-target clears\n   ");
            uint from = done > 24 ? done - 24 : 0, to = Math.Min(count, done + 8);
            for (uint i = from; i < to; i++)
            {
                if (i == done) sb.Append(" >>");
                sb.Append(' ').Append(Op(ops[i]));
                if (i == done) sb.Append("<<");
            }
            sb.Append('\n');
        }
        if (shown == 0) sb.Append($"  breadcrumbs: {lists} command lists, all finished\n");
    }

    // D3D12_DRED_PAGE_FAULT_OUTPUT: PageFaultVA, existing allocations, recently freed allocations;
    // D3D12_DRED_ALLOCATION_NODE: ObjectNameA, ObjectNameW, AllocationType, pNext (24)
    static void PageFault(IntPtr dred, StringBuilder sb)
    {
        var output = stackalloc IntPtr[3];
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(dred, 4))(dred, output);   // GetPageFaultAllocationOutput
        if (hr < 0) { sb.Append("  page fault: ").Append(Hr(hr)).Append('\n'); return; }
        if (output[0] == 0) { sb.Append("  no page fault\n"); return; }
        sb.Append($"  page fault at GPU address 0x{(ulong)output[0]:X}\n");
        Allocations("existing allocations there", (byte*)output[1], sb);
        Allocations("recently freed allocations there", (byte*)output[2], sb);
    }

    static void Allocations(string what, byte* n, StringBuilder sb)
    {
        sb.Append("   ").Append(what).Append(':');
        int k = 0;
        for (; n != null && k < 16; n = *(byte**)(n + 24), k++)
            sb.Append(' ').Append(Name(*(IntPtr*)n, *(IntPtr*)(n + 8))).Append($" (type {*(int*)(n + 16)})");
        if (k == 0) sb.Append(" none");
        sb.Append('\n');
    }

    // D3D12_MESSAGE: Category 0, Severity 4, ID 8, pDescription 16, DescriptionByteLength 24
    static void Messages(IntPtr queue, StringBuilder sb)
    {
        ulong stored = ((delegate* unmanaged[Stdcall]<IntPtr, ulong>)Slot(queue, 8))(queue);   // GetNumStoredMessages
        sb.Append($"  debug layer: {stored} messages stored\n");
        var getMessage = (delegate* unmanaged[Stdcall]<IntPtr, ulong, byte*, nuint*, int>)Slot(queue, 5);
        for (ulong i = stored > 40 ? stored - 40 : 0; i < stored; i++)
        {
            nuint size = 0;
            if (getMessage(queue, i, null, &size) < 0 || size == 0) continue;
            byte* m = (byte*)NativeMemory.Alloc(size);
            try
            {
                if (getMessage(queue, i, m, &size) < 0) continue;
                string severity = *(int*)(m + 4) switch { 0 => "CORRUPTION", 1 => "ERROR", 2 => "WARNING", 3 => "INFO", _ => "MESSAGE" };
                sb.Append($"   {severity} #{*(int*)(m + 8)}: {Marshal.PtrToStringAnsi(*(IntPtr*)(m + 16))}\n");
            }
            finally { NativeMemory.Free(m); }
        }
    }

    static IntPtr Query(IntPtr o, Guid iid)
    {
        IntPtr p = 0;
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, IntPtr*, int>)Slot(o, 0))(o, &iid, &p);
        return hr < 0 ? 0 : p;
    }

    static void Release(IntPtr o) => ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(o, 2))(o);
    static IntPtr Slot(IntPtr o, int i) => (*(IntPtr**)o)[i];
    static string Name(IntPtr a, IntPtr w) => w != 0 ? Marshal.PtrToStringUni(w) : a != 0 ? Marshal.PtrToStringAnsi(a) : "(unnamed)";

    static string Hr(int hr) => (uint)hr switch
    {
        0 => "S_OK",
        0x887A0005 => "DXGI_ERROR_DEVICE_REMOVED",
        0x887A0006 => "DXGI_ERROR_DEVICE_HUNG (the GPU took too long or stopped responding)",
        0x887A0007 => "DXGI_ERROR_DEVICE_RESET (a badly formed command)",
        0x887A0020 => "DXGI_ERROR_DRIVER_INTERNAL_ERROR",
        0x887A0001 => "DXGI_ERROR_INVALID_CALL",
        0x8007000E => "E_OUTOFMEMORY",
        0x80070057 => "E_INVALIDARG",
        _ => $"0x{(uint)hr:X8}",
    };

    static readonly string[] Ops =
    [
        "SetMarker", "BeginEvent", "EndEvent", "DrawInstanced", "DrawIndexedInstanced", "ExecuteIndirect", "Dispatch",
        "CopyBufferRegion", "CopyTextureRegion", "CopyResource", "CopyTiles", "ResolveSubresource", "ClearRenderTargetView",
        "ClearUnorderedAccessView", "ClearDepthStencilView", "ResourceBarrier", "ExecuteBundle", "Present", "ResolveQueryData",
        "BeginSubmission", "EndSubmission",
    ];
    static string Op(int op) => op >= 0 && op < Ops.Length ? Ops[op] : "op" + op;
}
