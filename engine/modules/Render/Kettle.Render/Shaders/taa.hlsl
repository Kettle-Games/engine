// Temporal antialiasing: each frame is drawn a fraction of a pixel off (a Halton pattern), and this pass blends it
// into the history of earlier frames, found again where the camera has moved by reprojecting this frame's depth.
// The history is kept inside the range of colours round each pixel now, so moving things don't leave trails.

#include "fullscreen.hlsli"

FullscreenOut VSMain(uint id : SV_VertexID) { return Fullscreen(id); }

SDL_COMBINED Texture2D<float4> Current : register(t0, space2);
SDL_COMBINED SamplerState CurrentSampler : register(s0, space2);
SDL_COMBINED Texture2D<float> Depth : register(t1, space2);
SDL_COMBINED SamplerState DepthSampler : register(s1, space2);
SDL_COMBINED Texture2D<float4> History : register(t2, space2);
SDL_COMBINED SamplerState HistorySampler : register(s2, space2);

cbuffer Taa : register(b0, space3)
{
    row_major float4x4 Reproject;   // this frame's clip space (no jitter) → the last frame's
    float4 Params;                  // x how much of this frame (0.1), y history valid, z clamp width in deviations
    float4 Size;                    // width, height, 1/width, 1/height
};

float3 ToYCoCg(float3 c) { return float3(dot(c, float3(0.25, 0.5, 0.25)), dot(c, float3(0.5, 0, -0.5)), dot(c, float3(-0.25, 0.5, -0.25))); }
float3 FromYCoCg(float3 c) { return float3(c.x + c.y - c.z, c.x + c.z, c.x - c.y - c.z); }
// blend in a compressed range, so one bright pixel doesn't flicker
float3 Squash(float3 c) { return c / (1 + Luma(c)); }
float3 Unsquash(float3 c) { return c / max(1 - Luma(c), 1e-4); }

// the history with a Catmull-Rom filter from 9 bilinear taps: resampling it every frame with plain bilinear would
// soften the picture a little more each frame the camera moves
float3 HistoryAt(float2 uv)
{
    float2 pos = uv * Size.xy;
    float2 c = floor(pos - 0.5) + 0.5;
    float2 f = pos - c;
    float2 w0 = f * (-0.5 + f * (1.0 - 0.5 * f));
    float2 w1 = 1.0 + f * f * (-2.5 + 1.5 * f);
    float2 w2 = f * (0.5 + f * (2.0 - 1.5 * f));
    float2 w3 = f * f * (-0.5 + 0.5 * f);
    float2 w12 = w1 + w2;
    float2 t0 = (c - 1) * Size.zw, t3 = (c + 2) * Size.zw, t12 = (c + w2 / w12) * Size.zw;
    float3 r = 0;
    r += History.SampleLevel(HistorySampler, float2(t0.x, t0.y), 0).rgb * w0.x * w0.y;
    r += History.SampleLevel(HistorySampler, float2(t12.x, t0.y), 0).rgb * w12.x * w0.y;
    r += History.SampleLevel(HistorySampler, float2(t3.x, t0.y), 0).rgb * w3.x * w0.y;
    r += History.SampleLevel(HistorySampler, float2(t0.x, t12.y), 0).rgb * w0.x * w12.y;
    r += History.SampleLevel(HistorySampler, float2(t12.x, t12.y), 0).rgb * w12.x * w12.y;
    r += History.SampleLevel(HistorySampler, float2(t3.x, t12.y), 0).rgb * w3.x * w12.y;
    r += History.SampleLevel(HistorySampler, float2(t0.x, t3.y), 0).rgb * w0.x * w3.y;
    r += History.SampleLevel(HistorySampler, float2(t12.x, t3.y), 0).rgb * w12.x * w3.y;
    r += History.SampleLevel(HistorySampler, float2(t3.x, t3.y), 0).rgb * w3.x * w3.y;
    return max(r, 0);
}

float4 PSMain(FullscreenOut i) : SV_Target0
{
    int2 p = int2(i.position.xy);
    int2 last = int2(Size.xy) - 1;
    float3 centre = 0, m1 = 0, m2 = 0, cmin = 1e9, cmax = -1e9;
    float closest = 1;
    int2 closestAt = p;
    [unroll] for (int y = -1; y <= 1; y++)
        [unroll] for (int x = -1; x <= 1; x++)
        {
            int2 q = clamp(p + int2(x, y), 0, last);
            float3 c = ToYCoCg(Squash(Current.Load(int3(q, 0)).rgb));
            if (x == 0 && y == 0) centre = c;
            m1 += c; m2 += c * c;
            cmin = min(cmin, c); cmax = max(cmax, c);
            float d = Depth.Load(int3(q, 0));
            if (d < closest) { closest = d; closestAt = q; }
        }
    // the nearest surface round the pixel moves it: edges of near things carry their history with them
    float2 uv = (float2(p) + 0.5) * Size.zw;
    float2 at = (float2(closestAt) + 0.5) * Size.zw;
    float4 clip = float4(at.x * 2 - 1, 1 - at.y * 2, closest, 1);
    float4 prev = mul(clip, Reproject);
    float2 prevAt = float2(prev.x / prev.w * 0.5 + 0.5, 0.5 - prev.y / prev.w * 0.5);
    float2 prevUv = uv + (prevAt - at);

    if (Params.y < 0.5 || any(prevUv < 0) || any(prevUv > 1)) return float4(Unsquash(FromYCoCg(centre)), 1);

    // the colours round the pixel now: a box of their mean ± spread
    float3 mean = m1 / 9, sigma = sqrt(max(m2 / 9 - mean * mean, 0));
    float3 lo = max(mean - sigma * Params.z, cmin), hi = min(mean + sigma * Params.z, cmax);
    float3 h = ToYCoCg(Squash(HistoryAt(prevUv)));
    // pull the history to the box along the line towards its middle
    float3 toward = h - mean;
    float3 extent = max(hi - lo, 1e-5) * 0.5;
    float3 rel = abs(toward / extent);
    float k = max(rel.x, max(rel.y, rel.z));
    if (k > 1) h = mean + toward / k;
    float3 result = lerp(h, centre, Params.x);
    return float4(max(Unsquash(FromYCoCg(result)), 0), 1);
}
