// AMD FidelityFX Super Resolution 1, EASU (edge-adaptive spatial upsampling): ported from ffx_fsr1.h v1.20210629
// (the 32-bit path) to plain HLSL for SDL's bindings. Reads the picture at render size in sRGB-encoded values and
// writes it at output size.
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

cbuffer Easu : register(b0, space3)
{
    float4 Con0, Con1, Con2, Con3;   // FsrEasuCon's constants, as floats
};

float4 EasuR(float2 p) { return Source.GatherRed(SourceSampler, p); }
float4 EasuG(float2 p) { return Source.GatherGreen(SourceSampler, p); }
float4 EasuB(float2 p) { return Source.GatherBlue(SourceSampler, p); }

void EasuTap(inout float3 aC, inout float aW, float2 off, float2 dir, float2 len, float lob, float clp, float3 c)
{
    float2 v;
    v.x = off.x * dir.x + off.y * dir.y;
    v.y = off.x * -dir.y + off.y * dir.x;
    v *= len;
    float d2 = min(v.x * v.x + v.y * v.y, clp);
    float wB = 2.0 / 5.0 * d2 - 1.0;
    float wA = lob * d2 - 1.0;
    wB *= wB;
    wA *= wA;
    wB = 25.0 / 16.0 * wB - (25.0 / 16.0 - 1.0);
    float w = wB * wA;
    aC += c * w;
    aW += w;
}

void EasuSet(inout float2 dir, inout float len, float2 pp, bool biS, bool biT, bool biU, bool biV,
             float lA, float lB, float lC, float lD, float lE)
{
    float w = 0;
    if (biS) w = (1 - pp.x) * (1 - pp.y);
    if (biT) w = pp.x * (1 - pp.y);
    if (biU) w = (1 - pp.x) * pp.y;
    if (biV) w = pp.x * pp.y;
    float dc = lD - lC, cb = lC - lB;
    float lenX = rcp(max(max(abs(dc), abs(cb)), 1e-8));
    float dirX = lD - lB;
    dir.x += dirX * w;
    lenX = saturate(abs(dirX) * lenX);
    lenX *= lenX;
    len += lenX * w;
    float ec = lE - lC, ca = lC - lA;
    float lenY = rcp(max(max(abs(ec), abs(ca)), 1e-8));
    float dirY = lE - lA;
    dir.y += dirY * w;
    lenY = saturate(abs(dirY) * lenY);
    lenY *= lenY;
    len += lenY * w;
}

float3 Min3(float3 a, float3 b, float3 c) { return min(a, min(b, c)); }
float3 Max3(float3 a, float3 b, float3 c) { return max(a, max(b, c)); }

float4 PSMain(FullscreenOut i) : SV_Target0
{
    float2 ip = floor(i.position.xy);
    float2 pp = ip * Con0.xy + Con0.zw;
    float2 fp = floor(pp);
    pp -= fp;
    float2 p0 = fp * Con1.xy + Con1.zw;
    float2 p1 = p0 + Con2.xy;
    float2 p2 = p0 + Con2.zw;
    float2 p3 = p0 + Con3.xy;
    float4 bczzR = EasuR(p0), bczzG = EasuG(p0), bczzB = EasuB(p0);
    float4 ijfeR = EasuR(p1), ijfeG = EasuG(p1), ijfeB = EasuB(p1);
    float4 klhgR = EasuR(p2), klhgG = EasuG(p2), klhgB = EasuB(p2);
    float4 zzonR = EasuR(p3), zzonG = EasuG(p3), zzonB = EasuB(p3);
    float4 bczzL = bczzB * 0.5 + (bczzR * 0.5 + bczzG);
    float4 ijfeL = ijfeB * 0.5 + (ijfeR * 0.5 + ijfeG);
    float4 klhgL = klhgB * 0.5 + (klhgR * 0.5 + klhgG);
    float4 zzonL = zzonB * 0.5 + (zzonR * 0.5 + zzonG);
    float bL = bczzL.x, cL = bczzL.y, iL = ijfeL.x, jL = ijfeL.y, fL = ijfeL.z, eL = ijfeL.w;
    float kL = klhgL.x, lL = klhgL.y, hL = klhgL.z, gL = klhgL.w, oL = zzonL.z, nL = zzonL.w;
    float2 dir = 0;
    float len = 0;
    EasuSet(dir, len, pp, true, false, false, false, bL, eL, fL, gL, jL);
    EasuSet(dir, len, pp, false, true, false, false, cL, fL, gL, hL, kL);
    EasuSet(dir, len, pp, false, false, true, false, fL, iL, jL, kL, nL);
    EasuSet(dir, len, pp, false, false, false, true, gL, jL, kL, lL, oL);
    float2 dir2 = dir * dir;
    float dirR = dir2.x + dir2.y;
    bool zro = dirR < 1.0 / 32768.0;
    dirR = rsqrt(max(dirR, 1e-12));
    dirR = zro ? 1 : dirR;
    dir.x = zro ? 1 : dir.x;
    dir *= dirR;
    len = len * 0.5;
    len *= len;
    float stretch = (dir.x * dir.x + dir.y * dir.y) * rcp(max(abs(dir.x), abs(dir.y)));
    float2 len2 = float2(1 + (stretch - 1) * len, 1 - 0.5 * len);
    float lob = 0.5 + ((1.0 / 4.0 - 0.04) - 0.5) * len;
    float clp = rcp(lob);
    float3 min4 = min(Min3(float3(ijfeR.z, ijfeG.z, ijfeB.z), float3(klhgR.w, klhgG.w, klhgB.w), float3(ijfeR.y, ijfeG.y, ijfeB.y)), float3(klhgR.x, klhgG.x, klhgB.x));
    float3 max4 = max(Max3(float3(ijfeR.z, ijfeG.z, ijfeB.z), float3(klhgR.w, klhgG.w, klhgB.w), float3(ijfeR.y, ijfeG.y, ijfeB.y)), float3(klhgR.x, klhgG.x, klhgB.x));
    float3 aC = 0;
    float aW = 0;
    EasuTap(aC, aW, float2(0, -1) - pp, dir, len2, lob, clp, float3(bczzR.x, bczzG.x, bczzB.x));
    EasuTap(aC, aW, float2(1, -1) - pp, dir, len2, lob, clp, float3(bczzR.y, bczzG.y, bczzB.y));
    EasuTap(aC, aW, float2(-1, 1) - pp, dir, len2, lob, clp, float3(ijfeR.x, ijfeG.x, ijfeB.x));
    EasuTap(aC, aW, float2(0, 1) - pp, dir, len2, lob, clp, float3(ijfeR.y, ijfeG.y, ijfeB.y));
    EasuTap(aC, aW, float2(0, 0) - pp, dir, len2, lob, clp, float3(ijfeR.z, ijfeG.z, ijfeB.z));
    EasuTap(aC, aW, float2(-1, 0) - pp, dir, len2, lob, clp, float3(ijfeR.w, ijfeG.w, ijfeB.w));
    EasuTap(aC, aW, float2(1, 1) - pp, dir, len2, lob, clp, float3(klhgR.x, klhgG.x, klhgB.x));
    EasuTap(aC, aW, float2(2, 1) - pp, dir, len2, lob, clp, float3(klhgR.y, klhgG.y, klhgB.y));
    EasuTap(aC, aW, float2(2, 0) - pp, dir, len2, lob, clp, float3(klhgR.z, klhgG.z, klhgB.z));
    EasuTap(aC, aW, float2(1, 0) - pp, dir, len2, lob, clp, float3(klhgR.w, klhgG.w, klhgB.w));
    EasuTap(aC, aW, float2(1, 2) - pp, dir, len2, lob, clp, float3(zzonR.z, zzonG.z, zzonB.z));
    EasuTap(aC, aW, float2(0, 2) - pp, dir, len2, lob, clp, float3(zzonR.w, zzonG.w, zzonB.w));
    return float4(min(max4, max(min4, aC * rcp(aW))), 1);
}
