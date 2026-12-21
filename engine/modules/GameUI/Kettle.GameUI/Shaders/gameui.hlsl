// Kettle game UI (carried over from main's Ui.hlsl): every shape is an instance (one quad) evaluated as a signed distance in pixels, anti-aliased
// analytically. Written for Kettle; formulas: rounded-box and pie distances (standard SDF geometry), the
// rounded-rectangle shadow integrates a Gaussian in closed form along x (erf) and numerically along y.
// SDL DXIL bindings: vertex storage buffers t space0, vertex uniforms b0 space1; fragment textures/samplers
// t/s space2 followed by storage buffers, fragment uniforms b0 space3.
// Mesh instances (kind 7) are a triangle, or a parallelogram completed from it, with per-vertex uv and colour: what
// a uGUI/TextMeshPro mesh is made of.
// Glass (kind 6) samples backdropTex, the renderer's blurred picture (a plain grey without one), under the canvas' glass
// underlay. In TMP-SDF mode their texture is a TextMeshPro atlas evaluated with the font
// material's face, outline and underlay (an SdfStyle); the effect parameters are TextMeshPro's documented ones.

struct Shape
{
    float4 rect;   // quad, canvas px (x0, y0, x1, y1)
    float4 a;      // kind-specific geometry
    float4 b;
    float4 c;      // gradient / uv / glass params
    uint col0; uint col1; uint colB; uint kind;
    float border; uint clip; float soft; uint extra;
};

struct Clip
{
    float4 rect;     // centre, half size
    float4 radii;    // tl tr br bl
    float4 feather;  // l t r b
    uint parent; float soft; uint2 pad;   // soft: edge ramp width in canvas px (0 = one pixel, anti-aliased)
};

struct SdfStyle
{
    uint face; uint outline; uint underlay; uint flags;          // flags: 1 outline, 2 underlay
    float gradientScale; float sharpness; float weightNormal; float weightBold;
    float outlineWidth; float outlineSoftness; float underlayDilate; float underlaySoftness;
    float2 underlayOffset; float2 pad;                            // offset in atlas texels
};

StructuredBuffer<Shape> vshapes : register(t0, space0);
cbuffer VU : register(b0, space1) { float4x4 viewProj; uint baseInstance; uint3 vpad; };

struct VOut
{
    float4 pos : SV_Position;
    float2 p : TEXCOORD0;
    nointerpolation uint id : TEXCOORD1;
    float2 st : TEXCOORD2;   // mesh: position in the triangle's frame (p0 + s (p1 - p0) + t (p2 - p0))
};

VOut VSMain(uint vid : SV_VertexID, uint iid : SV_InstanceID)
{
    VOut o;
    uint id = baseInstance + iid;
    Shape s = vshapes[id];
    float2 c = float2((vid == 1 || vid == 2 || vid == 4) ? 1.0 : 0.0, (vid == 2 || vid == 4 || vid == 5) ? 1.0 : 0.0);
    float2 p = lerp(s.rect.xy, s.rect.zw, c);
    o.st = 0;
    float slant = asfloat(s.extra);
    if ((s.kind & 255u) == 4u && slant != 0)
    {
        // an italic glyph: its own box (a), sheared right above its baseline (b.w); st keeps the unsheared point for its uv
        float2 q = lerp(s.a.xy, s.a.zw, c);
        p = q + float2(slant * (s.b.w - q.y), 0);
        o.st = q;
    }
    else if ((s.kind & 255u) == 7u)
    {
        // first triangle: p0 p1 p2; second: p1 (p1 + p2 - p0) p2 when a parallelogram, else nothing
        float2 st = vid == 1 || vid == 3 ? float2(1, 0) : vid == 2 || vid == 5 ? float2(0, 1) : vid == 4 ? float2(1, 1) : float2(0, 0);
        if (vid >= 3 && (s.kind & (1u << 13)) == 0) st = 0;
        p = s.a.xy + st.x * (s.a.zw - s.a.xy) + st.y * (s.b.xy - s.a.xy);
        o.st = st;
    }
    o.pos = mul(viewProj, float4(p, 0, 1));
    o.p = p;
    o.id = id;
    return o;
}

// SDL's Vulkan back end binds each texture with its sampler (a combined image sampler at one binding)
#ifdef __spirv__
#define SDL_COMBINED [[vk::combinedImageSampler]]
#else
#define SDL_COMBINED
#endif

SDL_COMBINED Texture2D atlasTex : register(t0, space2);
SDL_COMBINED Texture2D backdropTex : register(t1, space2);
SDL_COMBINED Texture2D imageTex : register(t2, space2);
SDL_COMBINED SamplerState atlasSmp : register(s0, space2);
SDL_COMBINED SamplerState backdropSmp : register(s1, space2);
SDL_COMBINED SamplerState imageSmp : register(s2, space2);
StructuredBuffer<Shape> shapes : register(t3, space2);
StructuredBuffer<Clip> clips : register(t4, space2);
StructuredBuffer<SdfStyle> sdfStyles : register(t5, space2);
cbuffer PU : register(b0, space3) { float2 targetSize; float2 atlasSize; float4 glassUnder; };

static const float PI = 3.14159265;

float3 ToLinear(float3 c) { return select(c <= 0.04045, c / 12.92, pow(max((c + 0.055) / 1.055, 0), 2.4)); }
float4 Unpack(uint c)
{
    float4 v = float4(c & 255u, (c >> 8) & 255u, (c >> 16) & 255u, c >> 24) / 255.0;
    return float4(ToLinear(v.rgb), v.a);
}
float4 Premul(float4 c) { return float4(c.rgb * c.a, c.a); }

float sdRoundRect(float2 p, float2 h, float4 r)
{
    float rr = p.x > 0 ? (p.y > 0 ? r.z : r.y) : (p.y > 0 ? r.w : r.x);
    float2 q = abs(p) - h + rr;
    return min(max(q.x, q.y), 0.0) + length(max(q, 0.0)) - rr;
}

// Ring sector: inner/outer radius, angles from up clockwise (screen y down), half gap along the straight sides,
// corner rounding.
float sdArc(float2 p, float ri, float ro, float a0, float a1, float halfGap, float corner)
{
    float l = length(p);
    float rOut = ro - corner;
    float d;
    if (ri > 0)
    {
        float rIn = ri + corner;
        d = abs(l - (rIn + rOut) * 0.5) - (rOut - rIn) * 0.5;
    }
    else d = l - rOut;
    float span = a1 - a0;
    if (span < 2 * PI - 1e-4)
    {
        float am = (a0 + a1) * 0.5;
        float2 bis = float2(sin(am), -cos(am));
        float2 tan = float2(cos(am), sin(am));
        float2 q = float2(abs(dot(p, tan)), dot(p, bis));
        float ha = span * 0.5;
        float2 e = float2(sin(ha), cos(ha));                 // the side ray, local frame
        float m = length(q - e * max(dot(q, e), 0.0));       // distance to the ray
        float side = m * sign(e.y * q.x - e.x * q.y);        // + outside the wedge
        d = max(d, side + halfGap + corner);
    }
    return d - corner;
}

// A stroke along a circular arc with round caps: centre angle `mid`, half aperture `half` (0 = a dot), radius r,
// half width hw. Angles from up, clockwise.
float sdArcStroke(float2 p, float mid, float ha, float r, float hw)
{
    float2 dir = float2(sin(mid), -cos(mid));
    float2 tng = float2(cos(mid), sin(mid));
    float2 q = float2(abs(dot(p, tng)), dot(p, dir));          // folded about the middle: the arc's end is at +x
    float2 e = float2(sin(ha), cos(ha));
    float d = (e.y * q.x > e.x * q.y) ? length(q - e * r) : abs(length(q) - r);
    return d - hw;
}

float2 Erf2(float2 x)
{
    float2 s = sign(x), a = abs(x);
    x = 1.0 + (0.278393 + (0.230389 + 0.078108 * (a * a)) * a) * a;
    x *= x;
    return s - s / (x * x);
}
float Gauss(float x, float sigma) { return exp(-(x * x) / (2.0 * sigma * sigma)) / (2.5066283 * sigma); }

// coverage of a horizontal slice of the rounded box at height y, blurred along x
float ShadowX(float x, float y, float sigma, float corner, float2 h)
{
    float delta = min(h.y - corner - abs(y), 0.0);
    float curved = h.x - corner + sqrt(max(0.0, corner * corner - delta * delta));
    float2 integral = 0.5 + 0.5 * Erf2((x + float2(-curved, curved)) * (0.70710678 / sigma));
    return integral.y - integral.x;
}
float ShadowRoundRect(float2 p, float2 h, float corner, float sigma)
{
    float low = p.y - h.y, high = p.y + h.y;
    float start = clamp(-3.0 * sigma, low, high), end = clamp(3.0 * sigma, low, high);
    float step = (end - start) / 6.0;
    float y = start + step * 0.5, v = 0;
    [unroll] for (int i = 0; i < 6; i++) { v += ShadowX(p.x, p.y - y, sigma, corner, h) * Gauss(y, sigma) * step; y += step; }
    return v;
}

float Hash(float2 p)
{
    float3 p3 = frac(float3(p.xyx) * 0.1031);
    p3 += dot(p3, p3.yzx + 33.33);
    return frac((p3.x + p3.y) * p3.z);
}

// glass geometry: a rounded rectangle (a = centre, half size; b = radii) or, with the arc-stroke flag, an arc stroke
// (a = centre, radius, half width; b = mid angle, half aperture)
float GlassSd(Shape s, float2 lp)
{
    if ((s.kind & (1u << 15)) != 0) return sdArcStroke(lp, s.b.x, s.b.y, s.a.z, s.a.w);
    return sdRoundRect(lp, s.a.zw, s.b);
}

// TextMeshPro's distance-field look from its material values (TMP_SDF / Mobile): the atlas alpha c is 0.5 on the
// glyph's edge and changes by 1 / (2 gradientScale) per texel. `scale` is screen pixels per unit of c over 2, so the
// edge ramp is TMP's (about two screen pixels with sharpness 0). Weight (bold, face dilate) moves the edge; the
// outline is centred on it and drawn under the face colour's alpha; the underlay is a dilated, softened copy (offset
// in texels) under everything.
float4 TmpSdf(SdfStyle st, float2 uv, float4 vc, bool bold, float texelsPerPixel, float2 texSize)
{
    // TextMeshPro's scale: its vertex shader takes rsqrt(dot(pixelSize, pixelSize)) of a clip-space half-pixel, which
    // for an upright quad is sqrt(2) x the screen pixels per atlas texel; matched so the ramp is as sharp as TMP's
    float scale = 1.41421356 * st.gradientScale * (1.0 + st.sharpness) / max(texelsPerPixel, 1e-4);
    float weight = bold ? st.weightBold : st.weightNormal;
    float c = imageTex.SampleLevel(imageSmp, uv, 0).a;
    float sd = (0.5 - weight - c) * scale + 0.5;                 // + outside, in ramp units
    bool hasOutline = (st.flags & 1u) != 0;
    float ow = hasOutline ? st.outlineWidth * scale : 0, os = hasOutline ? st.outlineSoftness * scale : 0;
    float4 face = Unpack(st.face) * vc;
    float4 outl = Unpack(st.outline); outl.a *= vc.a;
    float faceA = 1.0 - saturate((sd - ow * 0.5 + os * 0.5) / (1.0 + os));
    float outlineMix = saturate(sd + ow * 0.5) * sqrt(min(1.0, ow));
    float4 col = lerp(Premul(face), Premul(outl), outlineMix) * faceA;
    if ((st.flags & 2u) != 0)
    {
        float us = scale / (1.0 + st.underlaySoftness * scale);
        float ub = (0.5 - weight) * us - 0.5 - st.underlayDilate * 0.5 * us;
        float cu = imageTex.SampleLevel(imageSmp, uv - st.underlayOffset / texSize, 0).a;
        float4 u = Unpack(st.underlay); u.a *= vc.a;
        col += Premul(u) * saturate(cu * us - ub) * (1.0 - col.a);
    }
    return col;
}

float ClipAlpha(uint ci, float2 p, float px)
{
    float a = 1;
    [loop] for (int n = 0; n < 8 && ci != 0xFFFFFFFF; n++)
    {
        Clip c = clips[ci];
        float2 q = p - c.rect.xy;
        a *= saturate(0.5 - sdRoundRect(q, c.rect.zw, c.radii) / max(px, c.soft));
        float4 f = c.feather;
        if (f.x > 0) a *= saturate((q.x + c.rect.z) / f.x);
        if (f.y > 0) a *= saturate((q.y + c.rect.w) / f.y);
        if (f.z > 0) a *= saturate((c.rect.z - q.x) / f.z);
        if (f.w > 0) a *= saturate((c.rect.w - q.y) / f.w);
        ci = c.parent;
    }
    return a;
}

float4 GradientFill(Shape s, float2 p)
{
    uint g = (s.kind >> 8) & 3u;
    float4 c0 = Premul(Unpack(s.col0));
    if (g == 0) return c0;
    float4 c1 = Premul(Unpack(s.col1));
    float t;
    if (g == 1)
    {
        float2 d = s.c.zw - s.c.xy;
        t = saturate(dot(p - s.c.xy, d) / max(dot(d, d), 1e-5));
    }
    else if (g == 2) t = saturate(length(p - s.c.xy) / max(s.c.z, 1e-5));
    else
    {
        float2 v = p - s.c.xy;
        float a = atan2(v.x, -v.y) - s.c.z;
        t = frac(a / (2 * PI));
    }
    return lerp(c0, c1, t);
}

// fill inside, border band of width `border` inside the edge, edge ramp of width aaw
float4 FillBorder(float d, float4 fill, Shape s, float aaw)
{
    float cov = saturate(0.5 - d / aaw);
    float4 col = fill;
    if (s.border > 0)
    {
        float inner = saturate(0.5 - (d + s.border) / aaw);
        col = lerp(Premul(Unpack(s.colB)), fill, inner);
    }
    return col * cov;
}

float4 PSMain(VOut i) : SV_Target
{
    Shape s = shapes[i.id];
    float2 p = i.p;
    float2 fw = fwidth(p);
    float px = max(length(fw) * 0.70710678, 1e-4);   // canvas px per screen pixel
    uint kind = s.kind & 255u;
    float aaw = max(px, s.soft);
    float4 col = 0;

    // glyph uv (derivatives taken before any branch); a slanted glyph's from its unsheared point
    float2 gp = kind == 4u && s.extra != 0u ? i.st : p;
    float2 gl = (gp - s.a.xy) / max(s.a.zw - s.a.xy, 1e-4);
    float2 guv = lerp(s.c.xy, s.c.zw, gl);
    float2 gtex = guv * atlasSize;
    float tpp = max(length(fwidth(gtex)) * 0.70710678, 1e-4);   // atlas texels per screen pixel
    // mesh uv (and its texel rate, for TMP distance fields)
    float2 muv = s.b.zw + i.st.x * (s.c.xy - s.b.zw) + i.st.y * (s.c.zw - s.b.zw);
    float2 imgSize;
    imageTex.GetDimensions(imgSize.x, imgSize.y);
    float mtpp = max(length(fwidth(muv * imgSize)) * 0.70710678, 1e-4);

    if (kind == 0u)   // rounded rectangle
    {
        float d = sdRoundRect(p - s.a.xy, s.a.zw, s.b);
        col = FillBorder(d, GradientFill(s, p), s, aaw);
    }
    else if (kind == 1u)   // arc
    {
        float d = (s.kind & (1u << 15)) != 0 ? sdArcStroke(p - s.a.xy, s.b.x, s.b.y, s.a.z, s.a.w)
                                             : sdArc(p - s.a.xy, s.a.z, s.a.w, s.b.x, s.b.y, s.b.z, s.b.w);
        col = FillBorder(d, GradientFill(s, p), s, aaw);
    }
    else if (kind == 2u)   // line
    {
        float2 a = s.a.xy, ba = s.a.zw - s.a.xy, pa = p - a;
        float ht = s.b.x;
        float fade = 1;
        if (ht * 2 < px) { fade = ht * 2 / px; ht = px * 0.5; }
        float d;
        if (s.b.y > 1.5)   // round
        {
            float h = saturate(dot(pa, ba) / max(dot(ba, ba), 1e-6));
            d = length(pa - ba * h) - ht;
        }
        else
        {
            float len = length(ba);
            float2 dir = len > 1e-6 ? ba / len : float2(1, 0);
            float ext = s.b.y > 0.5 ? ht : 0;
            float2 lp = float2(dot(pa, dir) - len * 0.5, dot(pa, float2(-dir.y, dir.x)));
            float2 q = abs(lp) - float2(len * 0.5 + ext, ht);
            d = length(max(q, 0.0)) + min(max(q.x, q.y), 0.0);
        }
        col = GradientFill(s, p) * saturate(0.5 - d / aaw) * fade;
    }
    else if (kind == 3u)   // shadow
    {
        float v = ShadowRoundRect(p - s.a.xy, s.a.zw, s.b.x, s.b.y);
        col = Premul(Unpack(s.col0)) * saturate(v);
    }
    else if (kind == 4u)   // glyph
    {
        float4 t = atlasTex.SampleLevel(atlasSmp, guv, 0);
        float4 fill = Premul(Unpack(s.col0));
        if ((s.kind & (1u << 11)) == 0)
        {
            float v = t.r;
            // coverage contrast: blending in linear light makes light text heavier and dark text thinner than
            // the sRGB blending fonts are designed for; b.x is the strength
            float lum = sqrt(dot(fill.rgb / max(fill.a, 1e-4), float3(0.2126, 0.7152, 0.0722)));
            col = fill * pow(v, lerp(1.0 / s.b.x, s.b.x, lum));
        }
        else
        {
            // MTSDF: the median of RGB is the edge with its corners kept sharp, A the true distance (corners rounded,
            // longer range) for outlines' outer edge and soft shadows / glows. Value 0.5 = the edge; b.x / b.y = atlas
            // texels per unit of value (RGB / A); b.z = 1: A only (single-channel comparison).
            float med = max(min(t.r, t.g), min(max(t.r, t.g), t.b));
            float dt = -(t.a - 0.5) * s.b.y / tpp;                // screen px, + outside
            float d = (s.b.z > 0.5 || s.soft > 0) ? dt : -(med - 0.5) * s.b.x / tpp;
            float gw = max(1.0, s.soft);
            if (s.border > 0)
            {
                // the outline's outer edge is the true distance offset (round at corners, like a real offset curve)
                float outer = saturate(0.5 - min(dt - s.border, d) / gw);
                float inner = saturate(0.5 - d / gw);
                col = lerp(Premul(Unpack(s.colB)), fill, inner) * outer;
            }
            else col = fill * saturate(0.5 - d / gw);
        }
    }
    else if (kind == 5u)   // image
    {
        float2 h = s.a.zw;
        float2 lp = p - s.a.xy;
        float d = sdRoundRect(lp, h, s.b);
        float2 uv = lerp(s.c.xy, s.c.zw, (lp + h) / max(2 * h, 1e-4));
        float4 t = imageTex.Sample(imageSmp, uv);
        float4 tint = Unpack(s.col0);
        float4 fill;
        if ((s.kind & (1u << 12)) != 0) fill = t * float4(tint.rgb * tint.a, tint.a);   // premultiplied (a canvas rendered offscreen)
        else
        {
            if ((s.kind & (1u << 10)) != 0) t.rgb = ToLinear(t.rgb);
            fill = Premul(t * tint);
        }
        col = FillBorder(d, fill, s, px);
    }
    else if (kind == 6u)   // glass
    {
        float2 lp = p - s.a.xy;
        float d = GlassSd(s, lp);
        // bend the view near the edge, as through a lens: sample further in
        float2 grad = float2(GlassSd(s, lp + float2(1, 0)) - GlassSd(s, lp - float2(1, 0)), GlassSd(s, lp + float2(0, 1)) - GlassSd(s, lp - float2(0, 1)));
        float2 n = grad / max(length(grad), 1e-4);
        float refr = s.c.w;
        float bendW = asfloat(s.extra) > 0 ? asfloat(s.extra) : refr * 3.0;
        float k = refr > 0 ? refr * pow(saturate(1.0 + d / max(bendW, 1e-4)), 2.0) : 0;
        float2 suv = (i.pos.xy - n * k / px) / targetSize;
        float3 bg = backdropTex.SampleLevel(backdropSmp, suv, 0).rgb;
        bg = lerp(bg, glassUnder.rgb, saturate(glassUnder.a));
        float lum = dot(bg, float3(0.2126, 0.7152, 0.0722));
        bg = max(lerp(lum.xxx, bg, s.c.x), 0) * s.c.y;
        float4 tint = Unpack(s.col0);
        bg = lerp(bg, tint.rgb, tint.a);
        // grain in a perceptual space (added linearly it would swamp dark backdrops)
        float3 g = sqrt(max(bg, 0)) + (Hash(floor(i.pos.xy) + frac(s.soft) * 97.0) - 0.5) * s.c.z;
        bg = g * g;
        float4 fill = float4(max(bg, 0), 1);
        float opacity = (s.col1 & 255u) / 255.0;
        Shape sb = s; sb.soft = 0;
        col = FillBorder(d, fill, sb, px) * opacity;
    }

    else if (kind == 7u)   // mesh: textured triangle / parallelogram with vertex colours
    {
        float w0 = 1.0 - i.st.x - i.st.y;
        float4 vc = Unpack(s.col0) * w0 + Unpack(s.col1) * i.st.x + Unpack(s.colB) * i.st.y;
        if ((s.kind & (1u << 17)) != 0) col = TmpSdf(sdfStyles[s.extra], muv, vc, (s.kind & (1u << 14)) != 0, mtpp, imgSize);
        else
        {
            float4 t = (s.kind & (1u << 16)) != 0 ? 1.0 : imageTex.Sample(imageSmp, muv);   // 1<<16: untextured
            if ((s.kind & (1u << 12)) != 0) col = t * float4(vc.rgb * vc.a, vc.a);
            else
            {
                if ((s.kind & (1u << 10)) != 0) t.rgb = ToLinear(t.rgb);
                col = Premul(t * vc);
            }
        }
    }

    if (s.clip != 0xFFFFFFFF) col *= ClipAlpha(s.clip, p, px);
    return col;
}
