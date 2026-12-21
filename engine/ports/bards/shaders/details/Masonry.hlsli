// Bards' masonry on "Kettle/Flat Lit" (a surface detail: engine/docs/Shaders.md), reimplemented from what
// Bards' BardsFlatLit.shader does: stone courses in an irregular bond, each block its own tone, depth, tilt, rolled
// edges and hewn face, in recessed joints the sun's shadow falls into, with two steps of parallax; all of it fades to
// the flat average where a block is only a few pixels. Masonry.json says what fills the values.
#define Block       DetailValue[0]   // x, y the block's size (along, course), z the joint's width, w the tone variation
#define MortarColor DetailValue[1]   // linear rgb
#define BlockTint   DetailValue[2]   // linear rgb: what some blocks lean toward, w how far
#define BlockShape  DetailValue[3]   // x bevel, y depth (proud or back), z the joint's depth, w tilt
#define BlockFace   DetailValue[4]   // x chip, y grain, z normal strength, w parallax
#define BlockShade  DetailValue[5]   // x the joints' sun shadow, y the edges' shade

#define PARALLAX_PIXELS 14.0

float StoneHash(float a, float b) { return frac(sin(a * 127.1 + b * 311.7) * 43758.5453); }

struct Stone
{
    float row, col, px, py, hash, height, joint, roll;
    float2 slope;
};

Stone StoneAt(float2 uv, float aa)
{
    Stone o;
    float bw = max(Block.x, 0.01), bh = max(Block.y, 0.01);
    o.row = floor(uv.y / bh);
    float u = uv.x + StoneHash(o.row, 7.31) * bw;
    o.col = floor(u / bw);
    o.px = u - o.col * bw - bw * 0.5;
    o.py = uv.y - o.row * bh - bh * 0.5;
    float h1 = StoneHash(o.col, o.row);
    o.hash = h1;
    float hd = frac(h1 * 13.71 + 0.31), hc = frac(h1 * 91.13 + 0.57);
    float2 hxy = float2(frac(h1 * 31.17 + 0.73), frac(h1 * 57.31 + 0.11)) - 0.5;

    // a rounded box (its corners chipped block by block) inside its joint
    float2 halfSize = max(float2(bw, bh) * 0.5 - Block.z * 0.5, 1e-4);
    float r = min(BlockShape.x + BlockFace.x * hc, min(halfSize.x, halfSize.y));
    float2 p = float2(o.px, o.py);
    float2 q = abs(p) - (halfSize - r);
    float2 qo = max(q, 0.0);
    float ol = length(qo);
    float inside = r - ol - min(max(q.x, q.y), 0.0);
    float2 s = float2(p.x < 0.0 ? -1.0 : 1.0, p.y < 0.0 ? -1.0 : 1.0);
    float2 outward = ol > 1e-6 ? qo / ol * s : (q.x > q.y ? float2(s.x, 0.0) : float2(0.0, s.y));

    o.joint = 1.0 - smoothstep(-aa, aa, inside);
    float e = max(BlockShape.x * (0.6 + 0.8 * frac(h1 * 23.71 + 0.91)), 1e-4);   // worn or crisp, block by block
    float t = saturate(inside / e);
    o.roll = t;
    float2 faceSlope = hxy * 2.0 * BlockShape.w;
    float face = (hd - 0.5) * 2.0 * BlockShape.y + dot(faceSlope, p);
    float stoneH = face - BlockShape.z * (1.0 - t) * (1.0 - t);
    float2 stoneSlope = faceSlope - outward * (2.0 * BlockShape.z * (1.0 - t) / e);
    o.height = lerp(stoneH, -BlockShape.z, o.joint);
    o.slope = stoneSlope * (1.0 - o.joint);
    return o;
}

// viewTS, lightTS: toward the eye and the sun in the uv's tangent space. Returns the albedo, with the relief's
// tangent-space normal and how much sun reaches the pixel.
float3 Masonry(float3 albedo, float2 uv, float3 viewTS, float3 lightTS, out float3 normalTS, out float sun)
{
    float bw = max(Block.x, 0.01), bh = max(Block.y, 0.01);
    float mpp = max(length(fwidth(uv)), 1e-6);
    float aa = max(mpp, 0.004);
    float pixels = min(bw, bh) / mpp;
    float detail = saturate((pixels - 2.5) / 5.0);
    float nearAmount = saturate((pixels - PARALLAX_PIXELS) / PARALLAX_PIXELS);

    [branch] if (nearAmount > 0.0 && BlockFace.w > 0.0)
    {
        float2 off = viewTS.xy * (BlockFace.w * nearAmount / max(viewTS.z, 0.35));
        float2 uv1 = uv + off * StoneAt(uv, aa).height;
        uv = uv + off * StoneAt(uv1, aa).height;
    }
    Stone c = StoneAt(uv, aa);

    float sunHere = 1.0;
    float lxy = length(lightTS.xy);
    [branch] if (nearAmount > 0.0 && BlockShade.x > 0.0 && lightTS.z > 0.05 && lxy > 1e-4 && BlockShape.z > 0.0)
    {
        float run = min(BlockShape.z * lxy / lightTS.z, max(BlockShape.x, Block.z) * 2.0);
        float2 towardSun = uv + lightTS.xy * (run / lxy);
        float ray = c.height + run * lightTS.z / lxy;
        float above = StoneAt(towardSun, aa).height - ray;
        sunHere = 1.0 - BlockShade.x * nearAmount * saturate(above / (BlockShape.z * 0.5));
    }

    float h2 = StoneHash(c.col + 17.3, c.row - 4.1);
    float tone = 1.0 + (c.hash - 0.5) * 2.0 * Block.w;
    float3 lean = lerp(float3(1, 1, 1), BlockTint.rgb, h2 * BlockTint.w);
    float occlusion = 1.0 - BlockShade.y * (1.0 - c.roll);
    float3 stone = albedo * tone * lean * occlusion;
    float3 nearColour = lerp(stone, MortarColor.rgb, c.joint);
    float3 farColour = lerp(albedo, MortarColor.rgb, saturate(Block.z / bh * 1.6));

    // the hewn face: a swell or two across the block (its own frequencies and phase), slope only
    float2 g = float2((1.2 + c.hash * 1.6) * PI / bw, (1.4 + frac(c.hash * 7.13) * 1.6) * PI / bh);
    float2 a = float2(c.px * g.x + c.hash * 6.2831, c.py * g.y + c.hash * 3.71);
    float2 sa = sin(a), ca = cos(a);
    float grain = BlockFace.y * (1.0 - c.joint);
    float2 slope = c.slope + grain * g * float2(ca.x * sa.y, sa.x * ca.y);
    float strength = BlockFace.z * detail;
    normalTS = normalize(float3(-slope * strength, 1.0));
    sun = lerp(1.0, sunHere, detail);
    return lerp(farColour, nearColour, detail);
}

void Detail(inout DetailSurface s)
{
    float3 t = s.tangent, b = s.bitangent, n = s.normal;
    float3 normalTS;
    float sun;
    s.albedo = Masonry(s.albedo, s.uv, float3(dot(s.view, t), dot(s.view, b), dot(s.view, n)),
        float3(dot(s.light, t), dot(s.light, b), dot(s.light, n)), normalTS, sun);
    s.normal = normalize(t * normalTS.x + b * normalTS.y + n * normalTS.z);
    s.sun = sun;
}
