using System;
using System.Collections.Generic;
using System.Text;
using System.Text.RegularExpressions;

namespace Kettle.Shaders
{
    /// <summary>The bytecode SDL3 GPU takes on this device: DXIL for D3D12 (Windows), SPIR-V for Vulkan (Linux,
    /// Steam Deck, and Windows with KETTLE_GPU_DRIVER=vulkan).</summary>
    public enum ShaderBytecode { Dxil, Spirv }

    public static class ShaderTarget
    {
        /// <summary>Set by the GPU device once it knows its backend; compilers made after that follow it.</summary>
        public static ShaderBytecode Current = OperatingSystem.IsWindows() ? ShaderBytecode.Dxil : ShaderBytecode.Spirv;

        /// <summary>Compiles a self-contained engine shader (no includes; SDL's register rules written out) for
        /// <see cref="Current"/>. Throws with DXC's errors.</summary>
        public static byte[] CompileBuiltin(string source, string entry, bool fragment, string name) => DxcSession.CompileBuiltin(source, entry, fragment, name);
    }

    /// <summary>
    /// HLSL → SPIR-V for SDL3 GPU's Vulkan backend, keeping the D3D12 binding rules the rest of the engine follows.
    /// <list type="bullet">
    /// <item>Registers already map: DXC puts <c>register(xN, spaceM)</c> at set M, binding N, which is SDL's Vulkan
    /// layout (set 0/2 textures then storage, set 1/3 uniform buffers). SDL binds a texture and its sampler as one
    /// combined image sampler, so each texture/sampler pair at tN/sN is marked <c>[[vk::combinedImageSampler]]</c>.</item>
    /// <item>Stage inputs and outputs: D3D12 links them by semantic, Vulkan by location, and DXC numbers locations in
    /// declaration order. With <c>-fspv-reflect</c> DXC tags each variable with its semantic, so the module is patched:
    /// vertex inputs TEXCOORDn get location n (SDL's vertex attribute locations), fragment inputs take the location the
    /// vertex shader wrote that semantic at. The tags are then stripped (drivers needn't know the extension).</item>
    /// <item>Constant buffers keep D3D's packing (<c>-fvk-use-dx-layout</c>), so the reflected offsets still hold, and
    /// SV_InstanceID starts at 0 for every draw as in D3D (<c>-fvk-support-nonzero-base-instance</c>).</item>
    /// </list>
    /// SDL's Vulkan backend flips the viewport, so clip space and texture rows match D3D12 without shader changes.
    /// </summary>
    public static class Spirv
    {
        public static readonly string[] Args =
        {
            "-spirv", "-fspv-target-env=vulkan1.0", "-fvk-use-dx-layout", "-fspv-reflect", "-fvk-support-nonzero-base-instance",
        };

        static readonly Regex Paired = new(
            @"(?<decl>\b(?:Texture1D|Texture1DArray|Texture2D|Texture2DArray|Texture3D|TextureCube|TextureCubeArray|SamplerState|SamplerComparisonState)\b(?:\s*<[^>;]*>)?\s+\w+\s*:\s*register\s*\(\s*[ts](?<n>\d+)\s*,\s*space(?<s>\d+)\s*\))",
            RegexOptions.Compiled);

        /// <summary>Marks every texture/sampler pair (tN/sN in one space) as one combined image sampler. Textures without
        /// a sampler at the same slot, and samplers without a texture, are left alone (multisampled textures are read with
        /// Load and have no sampler).</summary>
        public static string AddVulkanAttributes(string hlsl)
        {
            var textures = new HashSet<(string, string)>();
            var samplers = new HashSet<(string, string)>();
            foreach (Match m in Paired.Matches(hlsl))
            {
                bool sampler = m.Value.StartsWith("Sampler", StringComparison.Ordinal);
                (sampler ? samplers : textures).Add((m.Groups["n"].Value, m.Groups["s"].Value));
            }
            if (textures.Count == 0) return hlsl;
            return Paired.Replace(hlsl, m =>
            {
                var k = (m.Groups["n"].Value, m.Groups["s"].Value);
                if (!textures.Contains(k) || !samplers.Contains(k)) return m.Value;
                return $"[[vk::combinedImageSampler]][[vk::binding({k.Item1}, {k.Item2})]] " + m.Value;
            });
        }

        // ---- the module patcher ----

        const int OpExtension = 10, OpVariable = 59, OpDecorate = 71, OpDecorateId = 332, OpDecorateString = 5632, OpMemberDecorateString = 5633;
        const int DecLocation = 30, DecUserSemantic = 5635, DecUserType = 5636, DecCounterBuffer = 5634;
        const int StorageInput = 1, StorageOutput = 3;

        /// <summary>The semantic DXC tagged each stage input or output with (upper case, index 0 written out), and its location.</summary>
        public sealed class StageIo
        {
            public readonly Dictionary<string, int> Inputs = new(), Outputs = new();
        }

        /// <summary>Reads the tagged inputs and outputs of a module compiled with <see cref="Args"/>.</summary>
        public static StageIo ReadIo(byte[] spv)
        {
            var w = Words(spv);
            var semantic = new Dictionary<uint, string>();
            var location = new Dictionary<uint, int>();
            var storage = new Dictionary<uint, int>();
            Walk(w, (op, at, len) =>
            {
                if (op == OpDecorateString && len >= 4 && w[at + 2] == DecUserSemantic) semantic[w[at + 1]] = Normalize(ReadString(w, at + 3, len - 3));
                else if (op == OpDecorate && len >= 4 && w[at + 2] == DecLocation) location[w[at + 1]] = (int)w[at + 3];
                else if (op == OpVariable && len >= 4) storage[w[at + 2]] = (int)w[at + 3];
                return true;
            });
            var io = new StageIo();
            foreach (var (id, sem) in semantic)
            {
                if (!location.TryGetValue(id, out int loc) || !storage.TryGetValue(id, out int sc)) continue;
                if (sc == StorageInput) io.Inputs[sem] = loc;
                else if (sc == StorageOutput) io.Outputs[sem] = loc;
            }
            return io;
        }

        /// <summary>Gives vertex inputs TEXCOORDn location n, or fragment inputs the location in <paramref name="vertexOutputs"/>
        /// (a fragment input the vertex shader doesn't write goes past them all, where it reads zero as in D3D). Returns the
        /// patched module with the semantic tags and their extensions stripped.</summary>
        public static byte[] Link(byte[] spv, bool vertex, Dictionary<string, int> vertexOutputs = null)
        {
            var w = Words(spv);
            var semantic = new Dictionary<uint, string>();
            var storage = new Dictionary<uint, int>();
            Walk(w, (op, at, len) =>
            {
                if (op == OpDecorateString && len >= 4 && w[at + 2] == DecUserSemantic) semantic[w[at + 1]] = Normalize(ReadString(w, at + 3, len - 3));
                else if (op == OpVariable && len >= 4) storage[w[at + 2]] = (int)w[at + 3];
                return true;
            });
            int spare = 0;
            if (vertexOutputs != null) foreach (var l in vertexOutputs.Values) spare = Math.Max(spare, l + 4);
            var keep = new List<uint>(w.Length);
            for (int i = 0; i < 5; i++) keep.Add(w[i]);
            Walk(w, (op, at, len) =>
            {
                bool drop = false;
                if (op == OpDecorateString || op == OpMemberDecorateString)
                {
                    uint dec = w[at + (op == OpDecorateString ? 2 : 3)];
                    drop = dec == DecUserSemantic || dec == DecUserType;
                }
                else if (op == OpDecorateId && w[at + 2] == DecCounterBuffer) drop = true;
                else if (op == OpExtension)
                {
                    string ext = ReadString(w, at + 1, len - 1);
                    drop = ext == "SPV_GOOGLE_hlsl_functionality1" || ext == "SPV_GOOGLE_user_type";
                }
                else if (op == OpDecorate && len >= 4 && w[at + 2] == DecLocation
                    && semantic.TryGetValue(w[at + 1], out var sem) && storage.TryGetValue(w[at + 1], out int sc) && sc == StorageInput)
                {
                    int loc = -1;
                    if (vertex) { if (sem.StartsWith("TEXCOORD", StringComparison.Ordinal) && int.TryParse(sem.AsSpan(8), out int n)) loc = n; }
                    else if (vertexOutputs != null) loc = vertexOutputs.TryGetValue(sem, out int l) ? l : spare++;
                    if (loc >= 0)
                    {
                        for (int k = 0; k < len; k++) keep.Add(k == 3 ? (uint)loc : w[at + k]);
                        return true;
                    }
                }
                if (!drop) for (int k = 0; k < len; k++) keep.Add(w[at + k]);
                return true;
            });
            var bytes = new byte[keep.Count * 4];
            Buffer.BlockCopy(keep.ToArray(), 0, bytes, 0, bytes.Length);
            return bytes;
        }

        static string Normalize(string s)
        {
            s = s.ToUpperInvariant();
            return s.Length > 0 && char.IsDigit(s[^1]) ? s : s + "0";
        }

        static uint[] Words(byte[] spv)
        {
            if (spv.Length < 20 || spv.Length % 4 != 0) throw new ArgumentException("not a SPIR-V module");
            var w = new uint[spv.Length / 4];
            Buffer.BlockCopy(spv, 0, w, 0, spv.Length);
            if (w[0] != 0x07230203) throw new ArgumentException("not a SPIR-V module (magic)");
            return w;
        }

        static void Walk(uint[] w, Func<int, int, int, bool> visit)
        {
            for (int at = 5; at < w.Length;)
            {
                int len = (int)(w[at] >> 16), op = (int)(w[at] & 0xFFFF);
                if (len == 0 || at + len > w.Length) throw new ArgumentException("broken SPIR-V module");
                if (!visit(op, at, len)) return;
                at += len;
            }
        }

        static string ReadString(uint[] w, int at, int words)
        {
            var sb = new StringBuilder();
            for (int i = 0; i < words; i++)
                for (int b = 0; b < 4; b++)
                {
                    char c = (char)((w[at + i] >> (8 * b)) & 0xFF);
                    if (c == 0) return sb.ToString();
                    sb.Append(c);
                }
            return sb.ToString();
        }
    }
}
