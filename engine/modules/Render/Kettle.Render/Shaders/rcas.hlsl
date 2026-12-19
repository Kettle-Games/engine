// AMD FidelityFX Super Resolution 1, RCAS (robust contrast-adaptive sharpening): ported from ffx_fsr1.h
// v1.20210629 (the 32-bit path) to plain HLSL. Sharpens EASU's output (sRGB-encoded values), adds the dither and
// writes linear colour to the sRGB output, which encodes it again.
//
// Copyright (c) 2021 Advanced Micro Devices, Inc. All rights reserved.
// Permission is hereby granted, free of charge, to any person obtaining a copy of this software and associated
// documentation files (the "Software"), to deal in the Software without restriction, including without limitation the
// rights to use, copy, modify, merge, publish, distribute, sublicense, and/or sell copies of the Software, and to
// permit persons to whom the Software is furnished to do so, subject to the following conditions: The above copyright
// notice and this permission notice shall be included in all copies or substantial portions of the Software.
// THE SOFTWARE IS PROVIDED "AS IS", WITHOUT WARRANTY OF ANY KIND, EXPRESS OR IMPLIED, INCLUDING BUT NOT LIMITED TO THE
// WARRANTIES OF MERCHANTABILITY, FITNESS FOR A PARTICULAR PURPOSE AND NONINFRINGEMENT. IN NO EVENT SHALL THE AUTHORS OR
// COPYRIGHT HOLDERS BE LIABLE FOR ANY CLAIM, DAMAGES OR OTHER LIABILITY, WHETHER IN AN ACTION OF CONTRACT, TORT OR
// OTHERWISE, ARISING FROM, OUT OF OR IN CONNECTION WITH THE SOFTWARE OR THE USE OR OTHER DEALINGS IN THE SOFTWARE.

#include "fullscreen.hlsli"

FullscreenOut VSMain(uint id : SV_VertexID) { return Fullscreen(id); }

SDL_COMBINED Texture2D<float4> Source : register(t0, space2);
SDL_COMBINED SamplerState SourceSampler : register(s0, space2);

cbuffer Rcas : register(b0, space3)
{
    float4 Con;   // x sharpness (2^-stops), zw last pixel
};

#define FSR_RCAS_LIMIT (0.25 - (1.0 / 16.0))

float3 Load(int2 p) { return Source.Load(int3(clamp(p, int2(0, 0), int2(Con.zw)), 0)).rgb; }
float Min3(float a, float b, float c) { return min(a, min(b, c)); }
float Max3(float a, float b, float c) { return max(a, max(b, c)); }
float ToLinear(float x) { return x <= 0.04045 ? x / 12.92 : pow((x + 0.055) / 1.055, 2.4); }

float4 PSMain(FullscreenOut i) : SV_Target0
{
    int2 sp = int2(i.position.xy);
    float3 b = Load(sp + int2(0, -1));
    float3 d = Load(sp + int2(-1, 0));
    float3 e = Load(sp);
    float3 f = Load(sp + int2(1, 0));
    float3 h = Load(sp + int2(0, 1));
    float3 mn4 = min(min(b, d), min(f, h));
    float3 mx4 = max(max(b, d), max(f, h));
    float2 peakC = float2(1.0, -4.0);
    float3 hitMin = min(mn4, e) * rcp(4.0 * mx4 + 1e-8);
    float3 hitMax = (peakC.x - max(mx4, e)) * rcp(4.0 * mn4 + peakC.y);
    float3 lobeRGB = max(-hitMin, hitMax);
    float lobe = max(-FSR_RCAS_LIMIT, min(Max3(lobeRGB.r, lobeRGB.g, lobeRGB.b), 0.0)) * Con.x;
    float rcpL = rcp(4.0 * lobe + 1.0);
    float3 c = (lobe * b + lobe * d + lobe * h + lobe * f + e) * rcpL;

    // triangular noise of one 8-bit step, then back to linear for the sRGB target
    float2 p = i.position.xy;
    float n1 = frac(sin(dot(p, float2(12.9898, 78.233))) * 43758.5453);
    float n2 = frac(sin(dot(p, float2(39.3468, 11.1353))) * 24634.6345);
    c = saturate(c + (n1 + n2 - 1) / 255.0);
    return float4(ToLinear(c.r), ToLinear(c.g), ToLinear(c.b), 1);
}
