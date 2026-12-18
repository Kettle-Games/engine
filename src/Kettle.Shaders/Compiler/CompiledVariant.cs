using System.Collections.Generic;
using System.IO;
using System.Text;

namespace Kettle.Shaders
{
    /// <summary>One pass compiled for one keyword set: DXIL for SDL3 GPU (D3D12) and what the
    /// renderer needs to bind it.</summary>
    public sealed class CompiledVariant
    {
        /// <summary>The stages' bytecode for the device: DXIL, or SPIR-V when <see cref="ShaderTarget.Current"/> says so
        /// (the names are older than the Vulkan backend).</summary>
        public byte[] VertexDxil, FragmentDxil;
        public StageReflection Vertex = new(), Fragment = new();
        /// <summary>Entry points inside the DXIL (the vertex one is our wrapper).</summary>
        public string VsEntry, PsEntry;
        /// <summary>The keywords that were defined (after picking per group), sorted.</summary>
        public string[] Keywords;
        /// <summary>Compiler warnings worth showing (and notes from the binding rewrite).</summary>
        public string Warnings;
        public bool FromCache;
        public double CompileMilliseconds;

        /// <summary>True when the vertex shader reads the per-instance stream (locations 8..11).</summary>
        public bool UsesInstanceStream => Vertex.VertexInputs.Exists(v => v.Location >= ShaderConventions.InstanceLocation0);

        internal void Write(BinaryWriter w)
        {
            w.Write(VsEntry); w.Write(PsEntry);
            w.Write(Keywords.Length); foreach (var k in Keywords) w.Write(k);
            w.Write(Warnings ?? "");
            w.Write(VertexDxil.Length); w.Write(VertexDxil);
            w.Write(FragmentDxil.Length); w.Write(FragmentDxil);
            Vertex.Write(w); Fragment.Write(w);
        }

        internal static CompiledVariant Read(BinaryReader r)
        {
            var v = new CompiledVariant { VsEntry = r.ReadString(), PsEntry = r.ReadString() };
            v.Keywords = new string[r.ReadInt32()];
            for (int i = 0; i < v.Keywords.Length; i++) v.Keywords[i] = r.ReadString();
            v.Warnings = r.ReadString();
            v.VertexDxil = r.ReadBytes(r.ReadInt32());
            v.FragmentDxil = r.ReadBytes(r.ReadInt32());
            v.Vertex = StageReflection.Read(r);
            v.Fragment = StageReflection.Read(r);
            return v;
        }
    }

    /// <summary>Bindings of one stage. Slots are contiguous from 0 unless <see cref="Gaps"/> says
    /// otherwise (then bind a dummy texture/sampler or an empty uniform buffer there).</summary>
    public sealed class StageReflection
    {
        public List<UniformBufferInfo> UniformBuffers = new();
        /// <summary>Sampled textures; texture slot N is always used with sampler slot N.</summary>
        public List<TextureBinding> Textures = new();
        public List<int> SamplerSlots = new();
        public List<VertexInputInfo> VertexInputs = new();
        /// <summary>Anything else DXC reported (storage buffers etc.: not expected).</summary>
        public List<string> OtherResources = new();
        /// <summary>Vertex outputs / fragment inputs as DXC packed them (filled when compiled, not cached: the stereo
        /// variants' linkage is checked from them).</summary>
        public List<SignatureElement> Varyings = new();

        /// <summary>For SDL_GPUShaderCreateInfo.num_samplers (= sampled textures = samplers).</summary>
        public int NumSamplers => MaxSlot(Textures) + 1;
        public int NumUniformBuffers
        {
            get { int m = -1; foreach (var b in UniformBuffers) if (b.Slot > m) m = b.Slot; return m + 1; }
        }
        public int NumStorageTextures => 0;
        public int NumStorageBuffers => 0;

        /// <summary>Slots below the count that nothing uses, e.g. "t1", "b2". Empty when contiguous.</summary>
        public List<string> Gaps
        {
            get
            {
                var gaps = new List<string>();
                for (int s = 0; s < NumSamplers; s++) if (!Textures.Exists(t => t.Slot == s)) gaps.Add("t" + s);
                for (int s = 0; s < NumUniformBuffers; s++) if (!UniformBuffers.Exists(b => b.Slot == s)) gaps.Add("b" + s);
                return gaps;
            }
        }

        public UniformBufferInfo FindBuffer(string name) => UniformBuffers.Find(b => b.Name == name);
        public TextureBinding FindTexture(string name) => Textures.Find(t => t.Name == name);

        static int MaxSlot(List<TextureBinding> list) { int m = -1; foreach (var t in list) if (t.Slot > m) m = t.Slot; return m; }

        public string Summary()
        {
            var sb = new StringBuilder();
            foreach (var b in UniformBuffers) sb.Append($"b{b.Slot}:{b.Name}({b.Size}B,{b.Variables.Count}v) ");
            foreach (var t in Textures) sb.Append($"t{t.Slot}:{t.Name}{(t.IsShadow ? "[cmp]" : "")}{(t.SamplerName != null ? "{" + t.SamplerName + "}" : "")} ");
            if (VertexInputs.Count > 0)
            {
                sb.Append("in:");
                foreach (var v in VertexInputs) sb.Append(v.Location).Append(v.Used ? "" : "?").Append(',');
                sb.Length--;
            }
            var gaps = Gaps;
            if (gaps.Count > 0) sb.Append(" GAPS:" + string.Join(",", gaps));
            return sb.ToString().Trim();
        }

        internal void Write(BinaryWriter w)
        {
            w.Write(UniformBuffers.Count);
            foreach (var b in UniformBuffers)
            {
                w.Write(b.Name); w.Write(b.Slot); w.Write(b.Size); w.Write(b.Variables.Count);
                foreach (var v in b.Variables)
                {
                    w.Write(v.Name); w.Write(v.Offset); w.Write(v.Size); w.Write((int)v.Class); w.Write((int)v.Type);
                    w.Write(v.Rows); w.Write(v.Columns); w.Write(v.Elements);
                }
            }
            w.Write(Textures.Count);
            foreach (var t in Textures)
            {
                w.Write(t.Name); w.Write(t.Slot); w.Write((int)t.Dimension); w.Write(t.IsShadow); w.Write(t.IsDummy);
                w.Write(t.SamplerName ?? ""); w.Write((int)t.Filter); w.Write((int)t.Wrap);
            }
            w.Write(SamplerSlots.Count); foreach (var s in SamplerSlots) w.Write(s);
            w.Write(VertexInputs.Count);
            foreach (var v in VertexInputs) { w.Write(v.Location); w.Write(v.Components); w.Write(v.Used); }
            w.Write(OtherResources.Count); foreach (var o in OtherResources) w.Write(o);
        }

        internal static StageReflection Read(BinaryReader r)
        {
            var s = new StageReflection();
            int n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                var b = new UniformBufferInfo { Name = r.ReadString(), Slot = r.ReadInt32(), Size = r.ReadInt32() };
                int vars = r.ReadInt32();
                for (int j = 0; j < vars; j++)
                    b.Variables.Add(new UniformVariable
                    {
                        Name = r.ReadString(), Offset = r.ReadInt32(), Size = r.ReadInt32(), Class = (UniformClass)r.ReadInt32(),
                        Type = (UniformType)r.ReadInt32(), Rows = r.ReadInt32(), Columns = r.ReadInt32(), Elements = r.ReadInt32(),
                    });
                s.UniformBuffers.Add(b);
            }
            n = r.ReadInt32();
            for (int i = 0; i < n; i++)
            {
                var t = new TextureBinding
                {
                    Name = r.ReadString(), Slot = r.ReadInt32(), Dimension = (TextureDimension)r.ReadInt32(), IsShadow = r.ReadBoolean(),
                    IsDummy = r.ReadBoolean(), SamplerName = r.ReadString(), Filter = (SamplerFilter)r.ReadInt32(), Wrap = (SamplerWrap)r.ReadInt32(),
                };
                if (t.SamplerName.Length == 0) t.SamplerName = null;
                s.Textures.Add(t);
            }
            n = r.ReadInt32(); for (int i = 0; i < n; i++) s.SamplerSlots.Add(r.ReadInt32());
            n = r.ReadInt32();
            for (int i = 0; i < n; i++) s.VertexInputs.Add(new VertexInputInfo { Location = r.ReadInt32(), Components = r.ReadInt32(), Used = r.ReadBoolean() });
            n = r.ReadInt32(); for (int i = 0; i < n; i++) s.OtherResources.Add(r.ReadString());
            return s;
        }
    }

    public sealed class UniformBufferInfo
    {
        public string Name;
        public int Slot, Size;
        public List<UniformVariable> Variables = new();
        public UniformVariable Find(string name) => Variables.Find(v => v.Name == name);
        public override string ToString() => $"b{Slot} {Name} ({Size} bytes)";
    }

    // Values are D3D_SHADER_VARIABLE_CLASS / D3D_SHADER_VARIABLE_TYPE.
    public enum UniformClass { Scalar = 0, Vector = 1, MatrixRows = 2, MatrixColumns = 3, Object = 4, Struct = 5 }
    public enum UniformType { Void = 0, Bool = 1, Int = 2, Float = 3, UInt = 19, Min16Float = 50, Half = 54 }

    public sealed class UniformVariable
    {
        public string Name;
        /// <summary>Byte offset in the buffer and size in bytes (arrays: every element, 16-byte strided).</summary>
        public int Offset, Size;
        public UniformClass Class;
        public UniformType Type;
        public int Rows, Columns;
        /// <summary>Array length (0 = not an array).</summary>
        public int Elements;
        public override string ToString() => $"{Name} @{Offset} ({Size}B {Type}{Rows}x{Columns}{(Elements > 0 ? "[" + Elements + "]" : "")})";
    }

    public enum SamplerFilter { FromTexture = 0, Point, Linear, Trilinear }
    public enum SamplerWrap { FromTexture = 0, Repeat, Clamp, Mirror, MirrorOnce }

    public sealed class TextureBinding
    {
        public string Name;
        public int Slot;
        public TextureDimension Dimension;
        /// <summary>Sampled with a comparison sampler (shadow map: SampleCmp, LessEqual on the stored depth).</summary>
        public bool IsShadow;
        /// <summary>A placeholder so an unpaired sampler has a slot: bind any texture here.</summary>
        public bool IsDummy;
        /// <summary>The inline sampler the shader named for it (e.g. "sampler_LinearClamp"), when it
        /// overrides the texture's own filter/wrap (Unity's inline sampler states); null otherwise.</summary>
        public string SamplerName;
        public SamplerFilter Filter;
        public SamplerWrap Wrap;
        public override string ToString() => $"t{Slot} {Name} {Dimension}{(IsShadow ? " shadow" : "")}{(SamplerName != null ? " " + SamplerName : "")}";
    }

    /// <summary>One element of a stage's varying signature (register = the row DXC packed it into).</summary>
    public sealed class SignatureElement
    {
        public string Semantic; public int Index, Register, SystemValue; public byte Mask;
        public override string ToString() => $"{Semantic}{Index} v{Register}.{Mask:x}";
    }

    public sealed class VertexInputInfo
    {
        /// <summary>SDL vertex attribute location (TEXCOORD index): see <see cref="ShaderConventions"/>.</summary>
        public int Location;
        public int Components;
        /// <summary>False when declared but never read (still must be supplied).</summary>
        public bool Used;
    }
}
