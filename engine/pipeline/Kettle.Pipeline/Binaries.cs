using System.Buffers.Binary;
using System.Text;

namespace Kettle.Pipeline;

/// <summary>What a shipped program asks of the machine it runs on: the shared libraries each native file loads (ELF
/// DT_NEEDED, PE imports) and, on Linux, the newest glibc symbol version it uses. A build fails when a file needs a
/// library that is neither in its folder nor part of the system every player has (a clean Windows or a Steam Deck).
/// Libraries loaded later by name (SDL's Vulkan, X11, Wayland, ALSA/PulseAudio; D3D12) are the system's own.</summary>
public static class Binaries
{
    public sealed class Needs
    {
        public readonly List<string> Libraries = new();
        /// <summary>The newest GLIBC_x.y version an ELF file binds to, or null.</summary>
        public Version Glibc;
        /// <summary>A .NET assembly (a PE file with a CLI header): IL, not native code; its import of mscoree.dll is
        /// the old loader's stub, not something the machine must have.</summary>
        public bool Managed;
    }

    /// <summary>Libraries every Linux desktop and SteamOS has (glibc and the GCC runtime).</summary>
    public static readonly string[] LinuxSystem =
    {
        "libc.so.6", "libm.so.6", "libdl.so.2", "libpthread.so.0", "librt.so.1", "ld-linux-x86-64.so.2",
        "ld-linux-aarch64.so.1", "libgcc_s.so.1", "libstdc++.so.6",
    };

    /// <summary>DLLs that come with Windows 10 and later (the universal C runtime included; the Visual C++
    /// redistributable — vcruntime140, msvcp140 — is not, so a file needing it fails the build).</summary>
    public static readonly string[] WindowsSystem =
    {
        "kernel32.dll", "user32.dll", "gdi32.dll", "winmm.dll", "imm32.dll", "ole32.dll", "oleaut32.dll", "version.dll",
        "advapi32.dll", "setupapi.dll", "shell32.dll", "hid.dll", "bcrypt.dll", "ws2_32.dll", "ntdll.dll", "crypt32.dll",
        "secur32.dll", "sspicli.dll", "iphlpapi.dll", "dbghelp.dll", "d3d12.dll", "dxgi.dll", "dwmapi.dll", "uxtheme.dll",
        "shlwapi.dll", "psapi.dll", "normaliz.dll", "ucrtbase.dll", "cfgmgr32.dll", "powrprof.dll", "mswsock.dll",
        "xinput1_4.dll", "comctl32.dll", "comdlg32.dll", "userenv.dll", "winhttp.dll", "dinput8.dll", "dsound.dll",
        "mfplat.dll", "mmdevapi.dll", "avrt.dll", "propsys.dll", "wintrust.dll", "rpcrt4.dll", "combase.dll",
        "ncrypt.dll",   // .NET's cryptography (a game that hashes or signs something)
    };

    public static bool IsNative(string path)
    {
        Span<byte> head = stackalloc byte[4];
        using var f = File.OpenRead(path);
        if (f.Read(head) < 4) return false;
        return (head[0] == 0x7F && head[1] == 'E' && head[2] == 'L' && head[3] == 'F') || (head[0] == 'M' && head[1] == 'Z') || IsMachO(head);
    }

    // 64-bit Mach-O (CF FA ED FE) or a universal file holding several (CA FE BA BE)
    static bool IsMachO(ReadOnlySpan<byte> h) => (h[0] == 0xCF && h[1] == 0xFA && h[2] == 0xED && h[3] == 0xFE) || (h[0] == 0xCA && h[1] == 0xFE && h[2] == 0xBA && h[3] == 0xBE);

    public static Needs Read(string path)
    {
        byte[] d = File.ReadAllBytes(path);
        if (d.Length > 4 && d[0] == 0x7F && d[1] == 'E') return Elf(d);
        if (d.Length > 0x40 && d[0] == 'M' && d[1] == 'Z') return Pe(d);
        if (d.Length > 32 && IsMachO(d)) return MachO(d);
        throw new InvalidOperationException(path + ": not an ELF, PE or Mach-O file");
    }

    /// <summary>Every problem with a folder about to ship: a native file that needs a library the folder doesn't
    /// hold and the system doesn't give. Also returns what the folder needs from the system, and the newest glibc.</summary>
    public static (List<string> problems, SortedSet<string> system, Version glibc) CheckFolder(string folder, bool windows)
    {
        var problems = new List<string>();
        var system = new SortedSet<string>(StringComparer.OrdinalIgnoreCase);
        Version glibc = null;
        var files = Directory.EnumerateFiles(folder, "*", SearchOption.AllDirectories).ToList();
        var here = new HashSet<string>(files.Select(Path.GetFileName), windows ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal);
        foreach (string file in files)
        {
            if (!IsNative(file)) continue;
            if (!windows && file.EndsWith(".dll", StringComparison.OrdinalIgnoreCase)) continue; // a managed assembly (a Mono app), not native code
            Needs n;
            try { n = Read(file); }
            catch (Exception e) when (e is InvalidOperationException or ArgumentOutOfRangeException or IndexOutOfRangeException)
            { problems.Add($"{Path.GetFileName(file)}: can't read it ({e.Message})"); continue; }
            if (n.Managed) continue; // a game's plugin assembly (compiled into the player too): no native imports
            if (n.Glibc != null && (glibc == null || n.Glibc > glibc)) glibc = n.Glibc;
            foreach (string lib in n.Libraries)
            {
                // Mach-O names a library by path: @rpath/@loader_path/@executable_path ones must be in the folder
                if (lib.StartsWith('@') ? here.Contains(Path.GetFileName(lib)) : here.Contains(lib)) continue;
                if (IsSystem(lib, windows)) { system.Add(windows ? lib.ToLowerInvariant() : lib); continue; }
                problems.Add($"{Path.GetFileName(file)} needs {lib}, which isn't in the folder or the system");
            }
        }
        return (problems, system, glibc);
    }

    public static bool IsSystem(string lib, bool windows)
    {
        if (lib.StartsWith("/usr/lib/", StringComparison.Ordinal) || lib.StartsWith("/System/Library/", StringComparison.Ordinal)) return true; // macOS and iOS
        if (!windows) return Array.IndexOf(LinuxSystem, lib) >= 0;
        string l = lib.ToLowerInvariant();
        return l.StartsWith("api-ms-win-", StringComparison.Ordinal) || l.StartsWith("ext-ms-", StringComparison.Ordinal)
            || Array.IndexOf(WindowsSystem, l) >= 0;
    }

    // ELF64 little-endian: the dynamic section's DT_NEEDED entries and .gnu.version_r's version names.
    static Needs Elf(byte[] d)
    {
        if (d[4] != 2 || d[5] != 1) throw new InvalidOperationException("only 64-bit little-endian ELF is read");
        var n = new Needs();
        long shoff = (long)U64(d, 0x28);
        int shentsize = U16(d, 0x3A), shnum = U16(d, 0x3C);
        for (int i = 0; i < shnum; i++)
        {
            int s = (int)(shoff + (long)i * shentsize);
            uint type = U32(d, s + 4);
            int offset = (int)U64(d, s + 0x18), size = (int)U64(d, s + 0x20);
            int link = (int)U32(d, s + 0x28), info = (int)U32(d, s + 0x2C);
            int strtab = (int)U64(d, (int)(shoff + (long)link * shentsize) + 0x18);
            if (type == 6) // SHT_DYNAMIC
            {
                for (int e = offset; e + 16 <= offset + size; e += 16)
                {
                    long tag = (long)U64(d, e);
                    if (tag == 0) break;
                    if (tag == 1) n.Libraries.Add(Str(d, strtab + (int)U64(d, e + 8))); // DT_NEEDED
                }
            }
            else if (type == 0x6ffffffe) // SHT_GNU_verneed
            {
                int v = offset;
                for (int k = 0; k < info; k++)
                {
                    int cnt = U16(d, v + 2), aux = v + (int)U32(d, v + 8);
                    for (int j = 0; j < cnt; j++)
                    {
                        string name = Str(d, strtab + (int)U32(d, aux + 8));
                        if (name.StartsWith("GLIBC_", StringComparison.Ordinal) && Version.TryParse(name[6..], out var ver)
                            && (n.Glibc == null || ver > n.Glibc)) n.Glibc = ver;
                        aux += (int)U32(d, aux + 12);
                    }
                    uint next = U32(d, v + 12);
                    if (next == 0) break;
                    v += (int)next;
                }
            }
        }
        return n;
    }

    // PE32/PE32+: the import directory's DLL names.
    static Needs Pe(byte[] d)
    {
        var n = new Needs();
        int pe = (int)U32(d, 0x3C);
        if (U32(d, pe) != 0x00004550) throw new InvalidOperationException("no PE signature");
        int sections = U16(d, pe + 6), optSize = U16(d, pe + 20), opt = pe + 24;
        int dirs = opt + (U16(d, opt) == 0x20B ? 112 : 96);
        if (optSize >= dirs - opt + 15 * 8 && U32(d, dirs + 14 * 8) != 0) n.Managed = true; // the CLI header's directory
        uint importRva = U32(d, dirs + 8);
        if (importRva == 0) return n;
        int Offset(uint rva)
        {
            for (int i = 0; i < sections; i++)
            {
                int s = opt + optSize + i * 40;
                uint vsize = U32(d, s + 8), va = U32(d, s + 12), rawSize = U32(d, s + 16), raw = U32(d, s + 20);
                if (rva >= va && rva < va + Math.Max(vsize, rawSize)) return (int)(rva - va + raw);
            }
            throw new InvalidOperationException($"RVA {rva:x} is in no section");
        }
        for (int p = Offset(importRva); ; p += 20)
        {
            uint name = U32(d, p + 12);
            if (name == 0 && U32(d, p) == 0) break;
            n.Libraries.Add(Str(d, Offset(name)));
        }
        return n;
    }

    // Mach-O: the dylib load commands' names (the first slice of a universal file; every slice links the same)
    static Needs MachO(byte[] d)
    {
        int at = 0;
        if (d[0] == 0xCA)
        {
            if (BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(4)) == 0) throw new InvalidOperationException("an empty universal file");
            at = (int)BinaryPrimitives.ReadUInt32BigEndian(d.AsSpan(8 + 8)); // fat_arch: cputype, cpusubtype, offset …
            if (!(d[at] == 0xCF && d[at + 1] == 0xFA && d[at + 2] == 0xED && d[at + 3] == 0xFE)) throw new InvalidOperationException("only 64-bit Mach-O is read");
        }
        var n = new Needs();
        uint count = U32(d, at + 16);
        int cmd = at + 32;
        for (uint i = 0; i < count; i++)
        {
            uint kind = U32(d, cmd), size = U32(d, cmd + 4);
            // LC_LOAD_DYLIB, LC_LOAD_WEAK_DYLIB, LC_REEXPORT_DYLIB, LC_LAZY_LOAD_DYLIB, LC_LOAD_UPWARD_DYLIB
            if (kind is 0xC or 0x80000018 or 0x8000001F or 0x20 or 0x80000023) n.Libraries.Add(Str(d, cmd + (int)U32(d, cmd + 8)));
            if (size < 8) throw new InvalidOperationException("a broken load command");
            cmd += (int)size;
        }
        return n;
    }

    static ushort U16(byte[] d, int at) => BinaryPrimitives.ReadUInt16LittleEndian(d.AsSpan(at));
    static uint U32(byte[] d, int at) => BinaryPrimitives.ReadUInt32LittleEndian(d.AsSpan(at));
    static ulong U64(byte[] d, int at) => BinaryPrimitives.ReadUInt64LittleEndian(d.AsSpan(at));
    static string Str(byte[] d, int at) => Encoding.ASCII.GetString(d, at, Array.IndexOf(d, (byte)0, at) - at);
}
