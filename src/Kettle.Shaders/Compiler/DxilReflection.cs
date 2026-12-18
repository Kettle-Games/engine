using System;
using System.Collections.Generic;
using System.Runtime.InteropServices;

namespace Kettle.Shaders
{
    /// <summary>Reads ID3D12ShaderReflection (made by DXC from the reflection blob) through its
    /// vtable — just the calls we need, from the public d3d12shader.h layout, so no D3D12 binding
    /// package is needed.</summary>
    static unsafe class DxilReflection
    {
        [StructLayout(LayoutKind.Sequential)]
        struct ShaderDesc
        {
            public uint Version; public IntPtr Creator; public uint Flags;
            public uint ConstantBuffers, BoundResources, InputParameters, OutputParameters;
            public fixed uint Rest[40];
        }

        [StructLayout(LayoutKind.Sequential)]
        struct InputBindDesc
        {
            public IntPtr Name; public uint Type, BindPoint, BindCount, Flags, ReturnType, Dimension, NumSamples, Space, ID;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct BufferDesc { public IntPtr Name; public uint Type, Variables, Size, Flags; }

        [StructLayout(LayoutKind.Sequential)]
        struct VariableDesc
        {
            public IntPtr Name; public uint StartOffset, Size, Flags; public IntPtr DefaultValue;
            public uint StartTexture, TextureSize, StartSampler, SamplerSize;
        }

        [StructLayout(LayoutKind.Sequential)]
        struct TypeDesc { public uint Class, Type, Rows, Columns, Elements, Members, Offset; public IntPtr Name; }

        [StructLayout(LayoutKind.Sequential)]
        struct SignatureParameterDesc
        {
            public IntPtr SemanticName; public uint SemanticIndex, Register, SystemValueType, ComponentType;
            public byte Mask, ReadWriteMask; public uint Stream, MinPrecision;
        }

        static IntPtr* VTable(IntPtr obj) => *(IntPtr**)obj;

        /// <summary>Fills <paramref name="stage"/> from an ID3D12ShaderReflection.</summary>
        /// <summary>Anything that breaks SDL's binding rules goes to <paramref name="problems"/>.</summary>
        public static void Read(IntPtr refl, StageReflection stage, bool vertexStage, List<string> problems)
        {
            uint texSpace = vertexStage ? 0u : 2u, cbSpace = vertexStage ? 1u : 3u;
            {
                var vt = VTable(refl);
                ShaderDesc desc;
                ((delegate* unmanaged[Stdcall]<IntPtr, ShaderDesc*, int>)vt[3])(refl, &desc);

                for (uint i = 0; i < desc.BoundResources; i++)
                {
                    InputBindDesc b;
                    ((delegate* unmanaged[Stdcall]<IntPtr, uint, InputBindDesc*, int>)vt[6])(refl, i, &b);
                    string name = Marshal.PtrToStringUTF8(b.Name);
                    uint wantSpace = b.Type == 0 ? cbSpace : texSpace;
                    if (b.Space != wantSpace) problems.Add($"'{name}' is bound in space{b.Space}, SDL needs space{wantSpace}");
                    switch (b.Type)
                    {
                        case 0: // CBUFFER
                        {
                            var cb = new UniformBufferInfo { Name = name, Slot = (int)b.BindPoint };
                            IntPtr cbPtr = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, IntPtr>)vt[5])(refl, b.Name);
                            ReadBuffer(cbPtr, cb);
                            stage.UniformBuffers.Add(cb);
                            break;
                        }
                        case 2: // TEXTURE
                            stage.Textures.Add(new TextureBinding { Name = name, Slot = (int)b.BindPoint, Dimension = Dim(b.Dimension) });
                            break;
                        case 3: // SAMPLER
                            stage.SamplerSlots.Add((int)b.BindPoint);
                            break;
                        default:
                            stage.OtherResources.Add($"{name} (type {b.Type}, register {b.BindPoint})");
                            break;
                    }
                }

                // the varyings: vertex outputs / fragment inputs (for the stereo linkage check)
                uint nSig = vertexStage ? desc.OutputParameters : desc.InputParameters;
                for (uint i = 0; i < nSig; i++)
                {
                    SignatureParameterDesc p;
                    ((delegate* unmanaged[Stdcall]<IntPtr, uint, SignatureParameterDesc*, int>)vt[vertexStage ? 8 : 7])(refl, i, &p);
                    stage.Varyings.Add(new SignatureElement
                    {
                        Semantic = Marshal.PtrToStringUTF8(p.SemanticName), Index = (int)p.SemanticIndex, Register = (int)p.Register,
                        Mask = p.Mask, SystemValue = (int)p.SystemValueType,
                    });
                }

                if (vertexStage)
                {
                    for (uint i = 0; i < desc.InputParameters; i++)
                    {
                        SignatureParameterDesc p;
                        ((delegate* unmanaged[Stdcall]<IntPtr, uint, SignatureParameterDesc*, int>)vt[7])(refl, i, &p);
                        string sem = Marshal.PtrToStringUTF8(p.SemanticName);
                        if (p.SystemValueType != 0) continue; // SV_VertexID / SV_InstanceID
                        if (!string.Equals(sem, "TEXCOORD", StringComparison.OrdinalIgnoreCase))
                        {
                            problems.Add($"vertex input {sem}{p.SemanticIndex} is not a TEXCOORD semantic");
                            continue;
                        }
                        stage.VertexInputs.Add(new VertexInputInfo
                        {
                            Location = (int)p.SemanticIndex,
                            Components = Popcount(p.Mask),
                            Used = p.ReadWriteMask != 0,
                        });
                    }
                    stage.VertexInputs.Sort((a, b) => a.Location.CompareTo(b.Location));
                }
            }
        }

        static void ReadBuffer(IntPtr cb, UniformBufferInfo info)
        {
            var vt = VTable(cb);
            BufferDesc bd;
            ((delegate* unmanaged[Stdcall]<IntPtr, BufferDesc*, int>)vt[0])(cb, &bd);
            info.Size = (int)bd.Size;
            for (uint v = 0; v < bd.Variables; v++)
            {
                IntPtr var = ((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr>)vt[1])(cb, v);
                var vvt = VTable(var);
                VariableDesc vd;
                ((delegate* unmanaged[Stdcall]<IntPtr, VariableDesc*, int>)vvt[0])(var, &vd);
                IntPtr type = ((delegate* unmanaged[Stdcall]<IntPtr, IntPtr>)vvt[1])(var);
                TypeDesc td;
                ((delegate* unmanaged[Stdcall]<IntPtr, TypeDesc*, int>)VTable(type)[0])(type, &td);
                info.Variables.Add(new UniformVariable
                {
                    Name = Marshal.PtrToStringUTF8(vd.Name),
                    Offset = (int)vd.StartOffset,
                    Size = (int)vd.Size,
                    Class = (UniformClass)td.Class,
                    Type = (UniformType)td.Type,
                    Rows = (int)td.Rows,
                    Columns = (int)td.Columns,
                    Elements = (int)td.Elements,
                });
            }
        }

        static int Popcount(byte m) => System.Numerics.BitOperations.PopCount(m);

        static TextureDimension Dim(uint d) => d switch
        {
            4 => TextureDimension.Tex2D,
            5 => TextureDimension.Tex2DArray,
            8 => TextureDimension.Tex3D,
            9 => TextureDimension.Cube,
            10 => TextureDimension.CubeArray,
            _ => TextureDimension.Unknown,
        };
    }
}
