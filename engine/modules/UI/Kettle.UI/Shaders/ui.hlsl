// The UI overlay: pixel-space quads with a colour and a coverage texture (the font atlas; a white block for solid
// fills). Colours arrive as sRGB values and are written linear to the sRGB target, so they come out as written.
// Pictures (the editor's thumbnails) are colour: a quad whose u is 2 or more samples the pictures atlas at uv - 2,
// tinted by its colour.
// Glass (a Frost panel) has u of -1 or less: the backdrop seam. u = -(1 + x / width) - 2q, v = -(1 + y / height),
// where q (0..63) is the panel's own alpha in 64ths and x, y where the point is on the canvas. With the renderer's
// blurred picture bound (Size.z = 1), the panel is that blur at its point with the tint laid over it by q/63, and its
// colour's alpha (q/63 inside, fading to 0 at the rounded edges) gives how much of the panel covers the pixel.
// Without it, a plain fill: the atlas sampler clamps to its white corner.

struct VSIn
{
    [[vk::location(0)]] float2 position : TEXCOORD0;   // SDL's D3D12 back end names every input TEXCOORDn
    [[vk::location(1)]] float2 uv : TEXCOORD1;
    [[vk::location(2)]] float4 color : TEXCOORD2;
};

struct VSOut
{
    float4 position : SV_Position;
    float2 uv : TEXCOORD0;
    float4 color : COLOR0;
    float backdrop : TEXCOORD1;
};

cbuffer Screen : register(b0, space1)
{
    float4 Size;   // xy target size in pixels; z 1 when the blurred backdrop is bound
};

VSOut VSMain(VSIn i)
{
    VSOut o;
    float2 ndc = i.position / Size.xy * float2(2, -2) + float2(-1, 1);
    o.position = float4(ndc, 0, 1);
    o.uv = i.uv;
    o.color = i.color;
    o.backdrop = Size.z;
    return o;
}

#ifdef __spirv__
[[vk::combinedImageSampler]]
#endif
Texture2D<float4> Atlas : register(t0, space2);
#ifdef __spirv__
[[vk::combinedImageSampler]]
#endif
SamplerState AtlasSampler : register(s0, space2);
#ifdef __spirv__
[[vk::combinedImageSampler]]
#endif
Texture2D<float4> Pictures : register(t1, space2);
#ifdef __spirv__
[[vk::combinedImageSampler]]
#endif
SamplerState PicturesSampler : register(s1, space2);
#ifdef __spirv__
[[vk::combinedImageSampler]]
#endif
Texture2D<float4> Backdrop : register(t2, space2);
#ifdef __spirv__
[[vk::combinedImageSampler]]
#endif
SamplerState BackdropSampler : register(s2, space2);

float3 ToLinear(float3 s)
{
    return select(s <= 0.04045, s / 12.92, pow((s + 0.055) / 1.055, 2.4));
}

// Glass you can always read: the tint follows the light behind it. A dark panel (light words on it) keeps its
// mix at or under luminance 0.14, so white text stays above 5:1 however bright the scene; a light panel (dark
// words) keeps it at or over 0.26. The blur is wide and smooth, so the tint changes gently across a panel. Over
// a scene that already reads, or with a mid-grey tint, the panel's own tint stands; the most it rises to is 0.9.
float Luma(float3 c) { return dot(c, float3(0.2126, 0.7152, 0.0722)); }

float Readable(float3 behind, float3 panel, float tint)
{
    float lb = Luma(behind), lp = Luma(panel);
    float need = lp < 0.12
        ? (lb > 0.14 ? (lb - 0.14) / (lb - lp) : 0)
        : lp > 0.3 ? (lb < 0.26 ? (0.26 - lb) / (lp - lb) : 0) : 0;   // a mid-grey tint has no side to keep to
    return tint > 0 ? max(tint, min(need, 0.9)) : 0;
}

float3 ToSrgb(float3 l)
{
    l = max(l, 0);
    return select(l <= 0.0031308, l * 12.92, 1.055 * pow(l, 1 / 2.4) - 0.055);
}

// Frost glass as the boards draw it (docs/EditorSpec.md §2): the blur saturated ×1.4, then the tint laid over it in
// sRGB (as CSS blends, not in linear light, which reads much paler), its alpha rising from the panel's own (.50)
// over a dark or mid scene to .74 over a bright one, where the blur is also dimmed ×.8. A light panel (dark words)
// keeps Readable's rule.
float3 Glass(float3 behind, float3 panel, float tint)
{
    if (tint <= 0) return behind;
    if (Luma(panel) > 0.3) return lerp(behind, panel, Readable(behind, panel, tint));
    float3 b = ToSrgb(behind), p = ToSrgb(panel);
    float l = Luma(b);
    b = saturate(lerp(l.xxx, b, 1.4));
    float bright = smoothstep(0.45, 0.8, l);
    float a = lerp(tint, max(tint, 0.74), bright);
    return ToLinear(lerp(b * lerp(1, 0.8, bright), p, a));
}

// The target is sRGB, so the GPU blends in linear light, where a see-through white reads about twice as strong as
// the boards' CSS (which blends the sRGB values): rgba(255,255,255,.14) over a Frost panel comes out ~118 grey
// instead of ~84. A fill's alpha is remapped so that over a Frost panel's colour (sRGB ~.22, what controls sit on)
// the result matches the sRGB blend. Coverage (text edges) is left as it is.
float SrgbAlpha(float3 c, float a)
{
    const float d = 0.22;
    float lc = Luma(c);
    if (a >= 0.999 || abs(lc - d) < 0.04) return a;
    float want = lerp(d, lc, a);
    float dl = ToLinear(d.xxx).x;
    return saturate((ToLinear(want.xxx).x - dl) / (ToLinear(lc.xxx).x - dl));
}

float4 PSMain(VSOut i) : SV_Target0
{
    if (i.uv.x >= 2)
    {
        float4 p = Pictures.SampleLevel(PicturesSampler, i.uv - float2(2, 0), 0);   // an sRGB texture: already linear
        return float4(p.rgb * ToLinear(i.color.rgb), p.a * i.color.a);
    }
    if (i.uv.x <= -1 && i.backdrop > 0.5)
    {
        float t = -i.uv.x - 1;
        float q = floor(t * 0.5);
        float2 at = float2(t - 2 * q, -i.uv.y - 1);
        float tint = q / 63;
        float3 behind = Backdrop.SampleLevel(BackdropSampler, at, 0).rgb;   // linear already
        float cover = tint > 0 ? saturate(i.color.a / tint) : step(0.001, i.color.a);
        float3 panel = ToLinear(i.color.rgb);
        return float4(Glass(behind, panel, tint), cover);
    }
    float coverage = Atlas.Sample(AtlasSampler, i.uv).r;
    return float4(ToLinear(i.color.rgb), SrgbAlpha(i.color.rgb, i.color.a) * coverage);
}
