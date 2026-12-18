// Kettle UI backdrop blur: dual-filter (downsample 5 taps, upsample 8 taps), the well-known Kawase/"dual filter"
// scheme from Marius Bjørge's SIGGRAPH 2015 talk. Written for Kettle.

struct VOut { float4 pos : SV_Position; float2 uv : TEXCOORD0; };
VOut vs(uint id : SV_VertexID)
{
    VOut o;
    float2 p = float2((id << 1) & 2, id & 2);
    o.pos = float4(p * float2(2, -2) + float2(-1, 1), 0, 1);
    o.uv = p;
    return o;
}

Texture2D src : register(t0, space2);
SamplerState smp : register(s0, space2);
cbuffer U : register(b0, space3) { float2 texel; float offset; float pad; };   // texel = 1 / source size

float4 down(VOut i) : SV_Target
{
    float2 h = texel * offset;
    float4 s = src.SampleLevel(smp, i.uv, 0) * 4.0;
    s += src.SampleLevel(smp, i.uv - h, 0);
    s += src.SampleLevel(smp, i.uv + h, 0);
    s += src.SampleLevel(smp, i.uv + float2(h.x, -h.y), 0);
    s += src.SampleLevel(smp, i.uv - float2(h.x, -h.y), 0);
    return float4(s.rgb / 8.0, 1);
}

float4 up(VOut i) : SV_Target
{
    float2 h = texel * offset;
    float4 s = src.SampleLevel(smp, i.uv + float2(-h.x * 2.0, 0.0), 0);
    s += src.SampleLevel(smp, i.uv + float2(-h.x, h.y), 0) * 2.0;
    s += src.SampleLevel(smp, i.uv + float2(0.0, h.y * 2.0), 0);
    s += src.SampleLevel(smp, i.uv + float2(h.x, h.y), 0) * 2.0;
    s += src.SampleLevel(smp, i.uv + float2(h.x * 2.0, 0.0), 0);
    s += src.SampleLevel(smp, i.uv + float2(h.x, -h.y), 0) * 2.0;
    s += src.SampleLevel(smp, i.uv + float2(0.0, -h.y * 2.0), 0);
    s += src.SampleLevel(smp, i.uv + float2(-h.x, -h.y), 0) * 2.0;
    return float4(s.rgb / 12.0, 1);
}
