// Gaussian depth of field (far blur), at half size. Params.w 0: weight the picture by each pixel's circle of
// confusion (from depth); 1 and 2: blur across, then down, with 9 taps spaced by the radius.

#include "fullscreen.hlsli"

FullscreenOut VSMain(uint id : SV_VertexID) { return Fullscreen(id); }

SDL_COMBINED Texture2D<float4> Source : register(t0, space2);
SDL_COMBINED SamplerState SourceSampler : register(s0, space2);
SDL_COMBINED Texture2D<float> Depth : register(t1, space2);
SDL_COMBINED SamplerState DepthSampler : register(s1, space2);

cbuffer Dof : register(b0, space3)
{
    float4 Params;   // x start, y end (metres), z radius, w mode
    float4 Clip;     // x near, y far
    float4 Texel;    // xy one source texel in uv
};

float Coc(float2 uv)
{
    float d = Depth.SampleLevel(DepthSampler, uv, 0);
    float z = Clip.x * Clip.y / (Clip.y - d * (Clip.y - Clip.x));
    return saturate((z - Params.x) / max(Params.y - Params.x, 1e-3));
}

float4 PSMain(FullscreenOut i) : SV_Target0
{
    if (Params.w < 0.5)
    {
        float2 t = Texel.xy * 0.5;
        float4 sum = 0;
        [unroll] for (int k = 0; k < 4; k++)
        {
            float2 uv = i.uv + t * float2((k & 1) ? 1 : -1, (k & 2) ? 1 : -1);
            float coc = Coc(uv);
            sum += float4(min(Source.SampleLevel(SourceSampler, uv, 0).rgb, 64) * coc, coc);
        }
        return sum * 0.25;
    }
    float2 dir = (Params.w < 1.5 ? float2(Texel.x, 0) : float2(0, Texel.y)) * Params.z * 1.5;
    const float w[5] = { 0.2270270, 0.1945946, 0.1216216, 0.0540540, 0.0162162 };
    float4 c = Source.SampleLevel(SourceSampler, i.uv, 0) * w[0];
    [unroll] for (int k = 1; k < 5; k++)
        c += (Source.SampleLevel(SourceSampler, i.uv + dir * k, 0) + Source.SampleLevel(SourceSampler, i.uv - dir * k, 0)) * w[k];
    return c;
}
