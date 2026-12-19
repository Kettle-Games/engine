// Bards' foliage ("Bards/Foliage": the trees, plants, logs and rocks ScatterField draws with
// Graphics.RenderMeshInstanced), where each vertex goes: shared by foliage.hlsl (the colour pass) and
// foliage-shadow.hlsl (the shadow pass), so a tree's shadow sways with it. Kettle's take on Bards' shader, in two modes:
// leaves (cards cut out of a dab atlas, turned part way to the view about their centres, fluttering, pushed by bodies
// walking through) and bark (trunks, stems, logs, rocks: rigid but for the wind). Both bend with Bards' wind
// (_BardsWind): the whole plant leans away from it, its top most, in gusts rolling across the world.
// A leaf card is marked by its UV channel 1 (xyz its centre in the mesh, w 1) and channel 2 (its corner across and up);
// the vertex colour shades it. Both come from the mesh's extras (one VertexExtra a vertex, read by SV_VertexID: draws
// use no vertex offset); a mesh without them is white and has no cards.
// SDL3 GPU bindings: vertex storage at space0 (t0 the instances, t1 the extras), uniforms at space1 (b1 the
// instancing, b2 the foliage's).

#include "instance.hlsli"

struct VertexExtra
{
    float4 color;   // as the mesh gives it (Unity passes vertex colours on unconverted)
    float4 uv1;     // a leaf card's centre (mesh space), w 1 for a card
    float4 uv2;     // xy the card corner's offset across and up the view
};

StructuredBuffer<VertexExtra> Extras : register(t1, space0);

cbuffer FoliageVertex : register(b2, space1)
{
    float4 Sway;            // wind sway (0: rigid), wind height (mesh space: where the full lean is), flutter (m), billboard 0..1
    float4 Wind;            // Bards' _BardsWind: xy direction × strength, z gust phase, w gust size
    float4 Push;            // Bards' _BardsFoliagePush: lean per metre up in a wake at full speed, reach (m), height curve
    float4 Wake;            // Bards' _BardsBenderWake: trail seconds, full speed (m/s), body height (m)
    float4 Motion;          // time (s), benders, 1 leaves / 0 bark
    float4 ViewRight;       // the view's right (world): the camera's, the sun's in the shadow pass
    float4 ViewUp;          // the view's up
    float4 LeafColors[4];   // linear
    float4 Leaf;            // colours used, tree variety
    float4 Benders[16];     // xyz feet, w push radius (m)
    float4 BenderMotion[16];// xy flat velocity (m/s)
};

VertexExtra ExtraAt(uint vertex)
{
    VertexExtra e;
    e.color = 1; e.uv1 = 0; e.uv2 = 0;
    if (InstanceParams.y != 0) e = Extras[vertex];   // y: the mesh has extras
    return e;
}

float3 InstanceOrigin(Instance at) { return float3(at.c0.w, at.c1.w, at.c2.w); }
float InstanceHeightScale(Instance at) { return length(float3(at.c0.y, at.c1.y, at.c2.y)); }

// a world direction in the mesh's space (by the inverse of the copy's 3×3), unit length
float3 InstanceLocalDirection(Instance m, float3 w)
{
    float3 a0 = float3(m.c0.x, m.c1.x, m.c2.x), a1 = float3(m.c0.y, m.c1.y, m.c2.y), a2 = float3(m.c0.z, m.c1.z, m.c2.z);
    float3 local = float3(dot(w, cross(a1, a2)), dot(w, cross(a2, a0)), dot(w, cross(a0, a1)));
    float det = dot(a0, cross(a1, a2));
    local *= det < 0 ? -1 : 1;
    float len = length(local);
    return len > 1e-6 ? local / len : float3(0, 0, 0);
}

// Bards' wind: the plant leans away from the wind by the square of the height up it (base planted), breathing with
// gusts rolling along the wind, with a quicker sway and a cross-wind wobble, each plant its own phase; per copy, so a
// shape bends whole.
float3 FoliageWind(Instance at, float3 world, float heightOS)
{
    float strength = length(Wind.xy);
    if (Sway.x <= 0 || strength < 1e-5 || heightOS <= 0) return world;
    float2 dir = Wind.xy / strength;
    float3 origin = InstanceOrigin(at);
    float scale = InstanceHeightScale(at);
    float up = heightOS / max(Sway.y, 1e-3);
    float amount = strength * Sway.x * up * up * scale;
    float t = Wind.z;
    float along = dot(origin.xz, dir) * Wind.w;
    float seed = frac(sin(dot(origin.xz, float2(12.9898, 78.233))) * 43758.5453) * 6.2831853;
    float gust = 0.55 + 0.45 * sin(t - along);
    float swing = 0.3 * sin(t * 2.3 - along * 1.7 + seed);
    float wobble = 0.2 * sin(t * 3.1 + seed * 1.3);
    float2 offset = dir * (amount * (gust + swing)) + float2(-dir.y, dir.x) * (amount * wobble);
    // bending keeps the length: what leans over comes down a little
    float drop = dot(offset, offset) / (2.0 * max(heightOS * scale, 0.25));
    return world + float3(offset.x, -drop, offset.y);
}

// How far bender i's wake is from p: the stretch from its feet back along the way it has been moving, flat, plus how
// far p is below its feet or above its head. dir its way of motion, amount its speed against the full speed (0..1).
float FoliageWake(int i, float3 p, out float2 dir, out float amount)
{
    float4 b = Benders[i];
    float2 v = BenderMotion[i].xy;
    float speed = length(v);
    dir = speed > 1e-3 ? v / speed : float2(0, 0);
    amount = saturate(speed / max(Wake.y, 1e-3));
    float2 tail = -v * Wake.x;
    float2 rel = p.xz - b.xz;
    float t = saturate(dot(rel, tail) / max(dot(tail, tail), 1e-5));
    float flat = length(rel - tail * t);
    float over = max(0.0, max(b.y - p.y, p.y - (b.y + Wake.z)));
    return sqrt(flat * flat + over * over);
}

// Leaves pushed along the way bodies near them move, by the height up the plant and its sway (root planted).
float3 FoliagePush(Instance at, float3 atWorld, float heightOS)
{
    int count = (int)Motion.y;
    if (count <= 0 || Push.x <= 0 || Sway.x <= 0 || heightOS <= 0) return 0;
    float radius = max(Push.y, 1e-3);
    float2 offset = 0;
    for (int i = 0; i < 16; i++)
    {
        if (i >= count) break;
        float2 dir;
        float amount;
        float d = FoliageWake(i, atWorld, dir, amount);
        if (amount > 0.001 && d < radius)
        {
            float f = 1.0 - d / radius;
            offset += dir * (f * f * amount);
        }
    }
    float len = length(offset);
    if (len < 1e-4) return 0;
    if (len > 1.0) offset /= len;
    float scale = InstanceHeightScale(at);
    float top = max(Sway.y, 1e-3) * scale;
    float up = pow(saturate(heightOS / max(Sway.y, 1e-3)), Push.z);
    offset *= Push.x * Sway.x * top * up;
    float drop = dot(offset, offset) / (2.0 * max(heightOS * scale, 0.05));
    return float3(offset.x, -drop, offset.y);
}

// Where a vertex goes: a leaf card turned toward the view about its centre, then the wind, and for leaves a flutter
// per corner and the push of bodies walking through (a card pushed whole, by its centre).
float3 FoliageWorld(Instance at, float3 positionOS, VertexExtra e)
{
    bool leaves = Motion.z > 0.5;
    bool card = leaves && e.uv1.w > 0.5;
    float3 pushAt = card ? e.uv1.xyz : positionOS;
    if (card)
    {
        float3 right = InstanceLocalDirection(at, ViewRight.xyz);
        float3 up = InstanceLocalDirection(at, ViewUp.xyz);
        float3 square = e.uv1.xyz + right * e.uv2.x + up * e.uv2.y;
        positionOS = lerp(positionOS, square, Sway.w);
    }
    float3 world = FoliageWind(at, InstancePoint(at, positionOS), positionOS.y);
    if (leaves)
    {
        float strength = length(Wind.xy);
        float2 dir = strength > 1e-4 ? Wind.xy / strength : float2(1, 0);
        float phase = dot(world, float3(1.7, 1.3, 2.1));
        float flutter = sin(Motion.x * 5.3 + phase) * Sway.z * (0.35 + strength);
        world += float3(dir.x * 0.6, 1.0, dir.y * 0.6) * flutter;
        world += FoliagePush(at, InstancePoint(at, pushAt), pushAt.y);
    }
    return world;
}

// The tree's leaf colour: one of the colours used, by a hash of where it stands, varied by the tree variety.
float3 TreeColour(Instance at)
{
    float3 origin = InstanceOrigin(at);
    float h1 = frac(sin(dot(origin.xz, float2(41.37, 289.91))) * 24634.6345);
    float h2 = frac(sin(dot(origin.xz, float2(17.13, 113.7))) * 12741.913);
    int count = clamp((int)round(Leaf.x), 1, 4);
    int i = min((int)(h1 * count), count - 1);
    return LeafColors[i].rgb * (1.0 + (h2 * 2.0 - 1.0) * Leaf.y);
}
