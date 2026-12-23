using System.Runtime.InteropServices;

namespace Kettle.Platform;

/// <summary>
/// Whether Direct3D 12 has removed SDL's device (a driver update or crash, a GPU reset, a laptop's GPU switched off).
/// SDL doesn't say: it goes on recording, and the first uniforms pushed after the removal are copied through a null
/// pointer, which ends the process. SDL doesn't hand out its ID3D12Device either, but a process has one per adapter, so
/// D3D12CreateDevice on the adapter SDL picks (the fast one) returns SDL's. It is only borrowed: a reference kept past
/// SDL's own would keep the removed device, and no new one could be made.
/// </summary>
internal static unsafe class D3D12Removal
{
    [DllImport("d3d12.dll")] static extern int D3D12CreateDevice(IntPtr adapter, int minimumFeatureLevel, Guid* riid, IntPtr* device);
    [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(Guid* riid, IntPtr* factory);

    /// <summary>The device SDL has just made, or 0 when it can't be told (an older Windows, a headset's adapter).</summary>
    public static IntPtr Borrow()
    {
        if (!OperatingSystem.IsWindows()) return 0;
        try
        {
            IntPtr factory, adapter, device;
            Guid factory6 = new("c1b6694f-ff09-44a9-b03c-77900a0a1d17"), adapter1 = new("29038f61-3839-4626-91fd-086879011a05"), id = new("189819f1-1db6-4b57-be54-1821339b85f7");
            if (CreateDXGIFactory1(&factory6, &factory) < 0) return 0;
            const int highPerformance = 2, enumAdapterByGpuPreference = 29, featureLevel11 = 0xb000;
            int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, int, Guid*, IntPtr*, int>)(*(void***)factory)[enumAdapterByGpuPreference])(factory, 0, highPerformance, &adapter1, &adapter);
            Marshal.Release(factory);
            if (hr < 0) return 0;
            hr = D3D12CreateDevice(adapter, featureLevel11, &id, &device);
            Marshal.Release(adapter);
            if (hr < 0) return 0;
            return Marshal.Release(device) > 0 ? device : 0;   // nobody else holds it: a new one, not SDL's, and gone now
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException) { return 0; }
    }

    /// <summary>Why the device was removed (0: it wasn't).</summary>
    public static int Reason(IntPtr device)
    {
        const int getDeviceRemovedReason = 37;
        return device == 0 ? 0 : ((delegate* unmanaged[Stdcall]<IntPtr, int>)(*(void***)device)[getDeviceRemovedReason])(device);
    }

    public static string Name(int reason) => (uint)reason switch
    {
        0x887A0005 => "DXGI_ERROR_DEVICE_REMOVED", 0x887A0006 => "DXGI_ERROR_DEVICE_HUNG", 0x887A0007 => "DXGI_ERROR_DEVICE_RESET",
        0x887A0020 => "DXGI_ERROR_DRIVER_INTERNAL_ERROR", 0x887A0001 => "DXGI_ERROR_INVALID_CALL", _ => $"0x{reason:X8}",
    };
}
