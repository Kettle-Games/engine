using System;
using System.Collections.Generic;
using Vortice.Dxc;

namespace Kettle.Render
{
    /// <summary>Small engine-owned HLSL programs (post-processing, blits, fallbacks), compiled once at startup with DXC.
    /// They follow SDL's DXIL binding rules directly (fragment textures t/s space2, uniforms b space3).</summary>
    public static class BuiltinShaders
    {
        public const string FullscreenVS = @"
struct VOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };
VOut vs(uint id : SV_VertexID)
{
    VOut o;
    float2 p = float2((id << 1) & 2, id & 2);
    o.pos = float4(p * float2(2, -2) + float2(-1, 1), 0, 1);
    o.uv = p;
    return o;
}";

        public static byte[] Compile(string source, string entry, bool fragment, string name)
            => Kettle.Shaders.ShaderTarget.CompileBuiltin(source, entry, fragment, name);
    }
}
