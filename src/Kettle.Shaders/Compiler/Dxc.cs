using System;
using System.Runtime.InteropServices;
using System.Text;
using SharpGen.Runtime;
using Vortice.Dxc;

namespace Kettle.Shaders
{
    /// <summary>A DXC instance (not thread-safe: one per thread). Preprocesses with our include
    /// resolution and compiles to DXIL with the reflection split off.</summary>
    sealed class DxcSession : IDisposable
    {
        readonly IDxcCompiler3 compiler;
        readonly IDxcUtils utils;

        public DxcSession()
        {
            compiler = Dxc.CreateDxcCompiler<IDxcCompiler3>();
            utils = Dxc.CreateDxcUtils();
        }

        /// <summary>Runs the preprocessor. <paramref name="resolve"/> maps an include request (as DXC
        /// spells it) to (path, text) or null. Returns null on failure with the errors.</summary>
        public string Preprocess(string source, string fileName, string[] defines, Func<string, (string path, string text)?> resolve, out string errors)
        {
            var args = new System.Collections.Generic.List<string> { "-P", "-HV", "2021", "-Wno-unknown-pragmas" };
            foreach (var d in defines) { args.Add("-D"); args.Add(d); }
            IDxcResult result;
            string failure;
            if (OperatingSystem.IsWindows())
            {
                using var handler = new IncludeHandler(utils, resolve);
                result = compiler.Compile(source, Prepend(fileName, args.ToArray()), handler);
                failure = handler.Failure;
            }
            else
            {
                using var handler = new DxcNative.IncludeHandler(utils, resolve);
                result = DxcNative.Compile(compiler, source, Prepend(fileName, args.ToArray()), handler);
                failure = handler.Failure;
            }
            using var _ = result;
            errors = failure ?? result.GetErrors();
            if (result.GetStatus().Failure) return null;
            using var blob = result.GetOutput(DxcOutKind.Hlsl);
            return BlobText(blob);
        }

        /// <summary>Compiles preprocessed HLSL (no includes left). Returns false with errors on failure.</summary>
        public bool Compile(string source, string fileName, string entry, string profile, out byte[] dxil, out byte[] reflection, out string errors)
        {
            dxil = reflection = null;
            var args = new[]
            {
                "-E", entry, "-T", profile, "-HV", "2021", "-O3", "-Qstrip_reflect", "-Qstrip_debug",
                "-Wno-unknown-pragmas", "-Wno-conversion", "-Wno-parentheses-equality",
            };
            using var result = Run(source, Prepend(fileName, args));
            errors = result.GetErrors();
            if (result.GetStatus().Failure) return false;
            dxil = result.GetObjectBytecodeArray();
            using (var refl = result.GetOutput(DxcOutKind.Reflection)) reflection = refl.AsBytes();
            return true;
        }

        /// <summary>Compiles preprocessed HLSL to SPIR-V for SDL's Vulkan backend (see <see cref="Spirv"/>). The module
        /// still carries its semantic tags: <see cref="Spirv.Link"/> uses and strips them.</summary>
        public bool CompileSpirv(string source, string fileName, string entry, string profile, out byte[] spv, out string errors)
        {
            spv = null;
            var args = new System.Collections.Generic.List<string>
            {
                "-E", entry, "-T", profile, "-HV", "2021", "-O3",
                "-Wno-unknown-pragmas", "-Wno-conversion", "-Wno-parentheses-equality", "-Wno-ignored-attributes",
            };
            args.AddRange(Spirv.Args);
            using var result = Run(Spirv.AddVulkanAttributes(source), Prepend(fileName, args.ToArray()));
            errors = result.GetErrors();
            if (result.GetStatus().Failure) return false;
            spv = result.GetObjectBytecodeArray();
            return true;
        }

        /// <summary>Compiles a self-contained engine shader (no includes) for the current <see cref="ShaderTarget"/>.</summary>
        public static byte[] CompileBuiltin(string source, string entry, bool fragment, string name)
        {
            using var s = new DxcSession();
            string profile = (fragment ? "ps" : "vs") + "_6_0";
            if (ShaderTarget.Current == ShaderBytecode.Spirv)
            {
                if (!s.CompileSpirv(source, name + ".hlsl", entry, profile, out var spv, out string err))
                    throw new Exception($"builtin shader {name}:{entry}: {err}");
                return Spirv.Link(spv, vertex: !fragment, vertexOutputs: null);
            }
            var args = new[] { "-E", entry, "-T", profile, "-HV", "2021", "-O3", "-Qstrip_reflect", "-Qstrip_debug" };
            using var result = s.Run(source, Prepend(name + ".hlsl", args));
            if (result.GetStatus().Failure) throw new Exception($"builtin shader {name}:{entry}: {result.GetErrors()}");
            return result.GetObjectBytecodeArray();
        }

        /// <summary>Reads a reflection blob into <paramref name="stage"/>.</summary>
        public void Reflect(byte[] reflection, StageReflection stage, bool vertexStage, System.Collections.Generic.List<string> problems)
        {
            unsafe
            {
                fixed (byte* p = reflection)
                {
                    using var blob = utils.CreateBlob((IntPtr)p, (uint)reflection.Length, 0);
                    using var refl = utils.CreateReflection<D3D12ShaderReflection>(blob);
                    DxilReflection.Read(refl.NativePointer, stage, vertexStage, problems);
                }
            }
        }

        [Guid("5A58797D-A72C-478D-8BA2-EFC6B0EFE88E")]
        sealed class D3D12ShaderReflection : ComObject
        {
            public D3D12ShaderReflection(IntPtr native) : base(native) { }
        }

        /// <summary>Compile without includes: through Vortice on Windows, through <see cref="DxcNative"/> elsewhere
        /// (32-bit wchar_t).</summary>
        IDxcResult Run(string source, string[] args)
            => OperatingSystem.IsWindows() ? compiler.Compile(source, args, null) : DxcNative.Compile(compiler, source, args, null);

        static string[] Prepend(string fileName, string[] args)
        {
            // DXC takes the main file's name as a positional argument (it names #line and relative includes).
            var all = new string[args.Length + 1];
            all[0] = fileName;
            Array.Copy(args, 0, all, 1, args.Length);
            return all;
        }

        static string BlobText(IDxcBlob blob)
        {
            var bytes = blob.AsSpan();
            int n = bytes.Length;
            while (n > 0 && bytes[n - 1] == 0) n--;
            return Encoding.UTF8.GetString(bytes.Slice(0, n));
        }

        public void Dispose()
        {
            compiler.Dispose();
            utils.Dispose();
        }

        sealed class IncludeHandler : CallbackBase, IDxcIncludeHandler
        {
            readonly IDxcUtils utils;
            readonly Func<string, (string path, string text)?> resolve;
            public string Failure;

            public IncludeHandler(IDxcUtils utils, Func<string, (string path, string text)?> resolve)
            {
                this.utils = utils;
                this.resolve = resolve;
            }

            public Result LoadSource(string fileName, out IDxcBlob includeSource)
            {
                includeSource = null;
                (string path, string text)? found;
                try { found = resolve(fileName); }
                catch (Exception e) { Failure = e.Message; return Result.Fail; }
                if (found == null) return new Result(unchecked((int)0x80070002)); // file not found: DXC tries the next path
                byte[] bytes = Encoding.UTF8.GetBytes(found.Value.text);
                unsafe
                {
                    fixed (byte* p = bytes)
                        includeSource = utils.CreateBlob((IntPtr)p, (uint)bytes.Length, (uint)Dxc.DXC_CP_UTF8);
                }
                return Result.Ok;
            }
        }
    }
}
