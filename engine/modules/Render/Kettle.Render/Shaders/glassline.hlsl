// Bards' radial wheels as frosted glass ("Kettle/Frosted Line", reimplemented from its behaviour): each wedge is an arc
// with round ends, a distance field in the segment's own space (centre angle, half aperture, radius, half thickness),
// showing the blurred picture behind it (the renderer's backdrop) with the frost's saturation, brightness, edge bend
// and grain, tinted by the line's colour (its alpha: how much the tint covers). Drawn over the finished picture,
// before the game UI, with no depth test (Bards draws them in front of everything). One quad per wedge, round the
// whole circle in the segment's plane; the field cuts the wedge out of it.
// SDL3 GPU bindings: vertex uniforms b0 space1; fragment texture t0/s0 space2, uniforms b0 space3.

#ifdef __spirv__
#define SDL_COMBINED [[vk::combinedImageSampler]]
#else
#define SDL_COMBINED
#endif

cbuffer GlassVertex : register(b0, space1)
{
    row_major float4x4 ArcToClip;   // the segment's space → clip
    float4 Extent;                  // x half the quad's side (the arc's radius + its half thickness + a margin)
};

SDL_COMBINED Texture2D Backdrop : register(t0, space2);
SDL_COMBINED SamplerState BackdropSampler : register(s0, space2);

cbuffer GlassPixel : register(b0, space3)
{
    float4 Arc;      // centre angle, half aperture (radians), radius, half thickness
    float4 Tint;     // linear rgb, a how much it covers the backdrop
    float4 Look;     // saturation, brightness, grain, opacity
    float4 Rim;      // strength, shadow, light direction x, y (screen, y up)
    float4 Shape;    // corner radius, rim width, refraction (screen heights), refraction width
    float4 Line;     // x the rim's share of the half thickness
    float4 Under;    // what lies between the world and the glass: linear rgb, a
    float4 Params;   // x 1 frosted (a backdrop), 0 the plain tint; y 1 encode sRGB (a UNORM target); z, w 1 / the target's size
};

struct GlassOut
{
    float4 position : SV_Position;
    float2 local : TEXCOORD0;
};

GlassOut VSMain(uint id : SV_VertexID)
{
    // two triangles: (-1,-1) (1,-1) (-1,1), (-1,1) (1,-1) (1,1)
    static const float2 corners[6] = { float2(-1, -1), float2(1, -1), float2(-1, 1), float2(-1, 1), float2(1, -1), float2(1, 1) };
    GlassOut o;
    float2 c = corners[id] * Extent.x;
    o.local = c;
    o.position = mul(float4(c, 0, 1), ArcToClip);
    return o;
}

// distance to an arc of radius ra and half aperture a, centred on angle c, with round ends, thickness rb
float ArcDistance(float2 p, float c, float a, float ra, float rb)
{
    float t = 1.5707963 - c;   // the arc's middle onto +y
    float s = sin(t), k = cos(t);
    p = float2(k * p.x - s * p.y, s * p.x + k * p.y);
    p.x = abs(p.x);
    float2 sc = float2(sin(a), cos(a));
    float d = (sc.y * p.x > sc.x * p.y) ? length(p - sc * ra) : abs(length(p) - ra);
    return d - rb;
}

float3 ToSrgb(float3 c)
{
    c = max(c, 0);
    return select(c <= 0.0031308, c * 12.92, 1.055 * pow(c, 1.0 / 2.4) - 0.055);
}

float4 PSMain(GlassOut i) : SV_Target0
{
    float hw = Arc.w;
    float sdf = ArcDistance(i.local, Arc.x, Arc.y, Arc.z, hw);
    float2 suv = i.position.xy * Params.zw;   // the target's uv, y down
    float aa = max(fwidth(sdf), 1e-5);
    float coverage = saturate(0.5 - sdf / aa);
    // the outward direction on screen, from the field's derivatives (taken before any branch)
    float2 g = float2(ddx(sdf), ddy(sdf));
    float2 duv = float2(ddx(suv.x), ddy(suv.y));
    g = float2(g.x / (abs(duv.x) > 1e-7 ? duv.x : 1e-7), g.y / (abs(duv.y) > 1e-7 ? duv.y : 1e-7));
    float glen = length(g);
    float2 outward = glen > 1e-6 ? g / glen : float2(0, -1);
    if (coverage <= 0) discard;

    float4 result;
    if (Params.x < 0.5) result = float4(Tint.rgb, Tint.a * coverage);
    else
    {
        float inside = saturate(-sdf / max(hw, 1e-5));   // 0 on the edge .. 1 a bend width in
        float bend = (1 - inside) * (1 - inside);
        float2 offset = -outward * bend * Shape.z;
        offset.x *= Params.z / Params.w;                 // refraction measured in screen heights (aspect: h / w)
        float3 back = Backdrop.SampleLevel(BackdropSampler, suv + offset, 0).rgb;
        back = lerp(back, Under.rgb, saturate(Under.a));
        float luma = dot(back, float3(0.2126, 0.7152, 0.0722));
        back = lerp(luma.xxx, back, Look.x) * Look.y;
        float3 col = lerp(back, Tint.rgb, saturate(Tint.a));
        float rimWidth = hw * Line.x;
        float edge = 1 - saturate(-sdf / max(rimWidth, 1e-5));
        edge *= edge;
        float lit = dot(float2(outward.x, -outward.y), Rim.zw);
        col += edge * saturate(0.35 + 0.65 * lit) * Rim.x;
        col *= 1 - edge * saturate(-lit) * Rim.y;
        col += (frac(52.9829189 * frac(dot(i.position.xy, float2(0.06711056, 0.00583715)))) - 0.5) * Look.z;
        result = float4(col, coverage * Look.w);
    }
    if (Params.y > 0.5) result.rgb = ToSrgb(result.rgb);
    return result;
}
