// Copied from main (src/Kettle.Shaders/Compiler/DxcNative.cs, the Linux Vulkan work); unchanged but for the namespace.
using System;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Text;
using Vortice.Dxc;

namespace Kettle.Pipeline.Shaders
{
    /// <summary>
    /// IDxcCompiler3::Compile and an include handler called through DXC's vtable directly. Vortice marshals strings as
    /// UTF-16, which is DXC's <c>wchar_t</c> on Windows only: on Linux and macOS <c>wchar_t</c> is 32 bits, so Vortice's
    /// arguments arrive garbled ("invalid profile") and include names too. This passes <c>wchar_t</c> strings of the
    /// platform's width and reads them back the same way; everything else still goes through Vortice.
    /// </summary>
    static unsafe class DxcNative
    {
        static readonly bool Wide32 = !OperatingSystem.IsWindows();

        public static IntPtr AllocWide(string s)
        {
            byte[] b = Wide32 ? Encoding.UTF32.GetBytes(s + "\0") : Encoding.Unicode.GetBytes(s + "\0");
            var p = (IntPtr)NativeMemory.Alloc((nuint)b.Length);
            Marshal.Copy(b, 0, p, b.Length);
            return p;
        }

        public static string ReadWide(IntPtr p)
        {
            if (p == IntPtr.Zero) return null;
            var sb = new StringBuilder();
            if (Wide32) { for (int* c = (int*)p; *c != 0; c++) sb.Append(char.ConvertFromUtf32(*c)); }
            else { for (char* c = (char*)p; *c != 0; c++) sb.Append(*c); }
            return sb.ToString();
        }

        [StructLayout(LayoutKind.Sequential)]
        struct Buffer { public void* Ptr; public nuint Size; public uint Encoding; }

        /// <summary>IDxcCompiler3::Compile (vtable slot 3, after IUnknown's three).</summary>
        public static IDxcResult Compile(IDxcCompiler3 compiler, string source, string[] args, IncludeHandler include)
        {
            byte[] src = Encoding.UTF8.GetBytes(source);
            var argv = (IntPtr*)NativeMemory.AllocZeroed((nuint)(Math.Max(1, args.Length) * sizeof(IntPtr)));
            try
            {
                for (int i = 0; i < args.Length; i++) argv[i] = AllocWide(args[i]);
                fixed (byte* sp = src)
                {
                    var buf = new Buffer { Ptr = sp, Size = (nuint)src.Length, Encoding = (uint)Vortice.Dxc.Dxc.DXC_CP_UTF8 };
                    Guid iid = typeof(IDxcResult).GUID;
                    void* result = null;
                    var vtbl = *(void***)compiler.NativePointer;
                    var fn = (delegate* unmanaged<IntPtr, Buffer*, IntPtr*, uint, IntPtr, Guid*, void**, int>)vtbl[3];
                    int hr = fn(compiler.NativePointer, &buf, argv, (uint)args.Length, include?.Pointer ?? IntPtr.Zero, &iid, &result);
                    if (hr < 0 || result == null) throw new Exception($"DXC Compile failed: 0x{hr:X8}");
                    return new IDxcResult((IntPtr)result);
                }
            }
            finally
            {
                for (int i = 0; i < args.Length; i++) if (argv[i] != IntPtr.Zero) NativeMemory.Free((void*)argv[i]);
                NativeMemory.Free(argv);
            }
        }

        /// <summary>A native IDxcIncludeHandler: a vtable of QueryInterface, AddRef, Release, LoadSource, and a handle
        /// back to this object. DXC holds it only during the Compile call.</summary>
        public sealed class IncludeHandler : IDisposable
        {
            static readonly void** Vtbl = MakeVtbl();
            readonly IDxcUtils utils;
            readonly Func<string, (string path, string text)?> resolve;
            GCHandle self;
            public IntPtr Pointer;
            public string Failure;

            public IncludeHandler(IDxcUtils utils, Func<string, (string path, string text)?> resolve)
            {
                this.utils = utils;
                this.resolve = resolve;
                self = GCHandle.Alloc(this);
                var obj = (IntPtr*)NativeMemory.Alloc((nuint)(2 * sizeof(IntPtr)));
                obj[0] = (IntPtr)Vtbl;
                obj[1] = GCHandle.ToIntPtr(self);
                Pointer = (IntPtr)obj;
            }

            static void** MakeVtbl()
            {
                var v = (void**)NativeMemory.Alloc((nuint)(4 * sizeof(IntPtr)));
                v[0] = (delegate* unmanaged<IntPtr, Guid*, IntPtr*, int>)&QueryInterface;
                v[1] = (delegate* unmanaged<IntPtr, uint>)&AddRef;
                v[2] = (delegate* unmanaged<IntPtr, uint>)&Release;
                v[3] = (delegate* unmanaged<IntPtr, IntPtr, IntPtr*, int>)&LoadSource;
                return v;
            }

            [UnmanagedCallersOnly] static int QueryInterface(IntPtr self, Guid* iid, IntPtr* obj) { *obj = self; return 0; }
            [UnmanagedCallersOnly] static uint AddRef(IntPtr self) => 1;
            [UnmanagedCallersOnly] static uint Release(IntPtr self) => 1;

            [UnmanagedCallersOnly]
            static int LoadSource(IntPtr self, IntPtr fileName, IntPtr* blobOut)
            {
                *blobOut = IntPtr.Zero;
                var h = (IncludeHandler)GCHandle.FromIntPtr(((IntPtr*)self)[1]).Target;
                (string path, string text)? found;
                try { found = h.resolve(ReadWide(fileName)); }
                catch (Exception e) { h.Failure = e.Message; return unchecked((int)0x80004005); }
                if (found == null) return unchecked((int)0x80070002); // file not found: DXC tries the next path
                byte[] bytes = Encoding.UTF8.GetBytes(found.Value.text);
                fixed (byte* p = bytes)
                {
                    var blob = h.utils.CreateBlob((IntPtr)p, (uint)bytes.Length, (uint)Vortice.Dxc.Dxc.DXC_CP_UTF8); // copies
                    blob.AddRef();               // the reference DXC takes over
                    *blobOut = blob.NativePointer;
                    blob.Dispose();
                }
                return 0;
            }

            public void Dispose()
            {
                if (Pointer != IntPtr.Zero) { NativeMemory.Free((void*)Pointer); Pointer = IntPtr.Zero; }
                if (self.IsAllocated) self.Free();
            }
        }
    }
}
