// The ground fog's motion ("Hidden/Kettle/Ground Fog Sim", run by Bards' GroundFog through Graphics.Blit): Kettle's
// take on one step of Bards' small 2D fluid over a window round the camera, ping-ponged between two half-float
// textures. Texel = (velocity x, velocity z, density, 1), density 1 = undisturbed fog. The texture is world-anchored
// and wraps, so the camera moving never resamples it; texels that have just come into the window start fresh. Each
// step: carry the fog back along its velocity and the wind, spread and settle the motion, refill toward 1, then every
// disturber clears it where it stands, hands it its velocity and shoves it outward, piling a little in front.
// SDL3 GPU bindings: the last state at t0 space2 (repeating), the values at b0 space3.
#include "fullscreen.hlsli"

#define MAX_DISTURBERS 48

SDL_COMBINED Texture2D State : register(t0, space2);
SDL_COMBINED SamplerState StateSampler : register(s0, space2);

cbuffer Sim : register(b0, space3)
{
    float4 Window;      // xy this centre, zw last step's centre (world x, z)
    float4 Params;      // x window size (m), y dt, z refill, w settle
    float4 Params2;     // x carry, y push, z clear, w spread
    float4 Params3;     // x max speed, y pile up, z reset all, w disturber count
    float4 Wind;        // xy wind (m/s); z, w one texel's size in uv
    float4 Dist[MAX_DISTURBERS];      // x, z, radius, strength
    float4 DistVel[MAX_DISTURBERS];   // vx, vz, kind (0 body, 1 puff)
};

FullscreenOut VSMain(uint id : SV_VertexID) { return Fullscreen(id); }

// the world point inside the window this texel stands for
float2 WorldOf(float2 uv, float2 centre, float size)
{
    float2 p = uv * size;
    return p + size * round((centre - p) / size);
}

float4 At(float2 uv) { return State.SampleLevel(StateSampler, uv, 0); }

float4 PSMain(FullscreenOut i) : SV_Target0
{
    float size = Params.x, dt = Params.y;
    float2 w = WorldOf(i.uv, Window.xy, size);

    // new to the window (or a reset): undisturbed fog
    float2 fromLast = abs(w - Window.zw);
    float edge = size * (0.5 - Wind.z);
    if (Params3.z > 0.5 || max(fromLast.x, fromLast.y) > edge) return float4(0, 0, 1, 1);

    float4 here = At(i.uv);
    float2 back = w - (here.xy + Wind.xy) * dt;
    float4 carried = At(back / size);

    float2 t = Wind.zw;
    float2 around = (At(i.uv + float2(t.x, 0)).xy + At(i.uv - float2(t.x, 0)).xy
                   + At(i.uv + float2(0, t.y)).xy + At(i.uv - float2(0, t.y)).xy) * 0.25;

    float2 vel = lerp(carried.xy, around, Params2.w);
    vel *= exp(-Params.w * dt);
    float density = carried.z;
    density += (1.0 - density) * (1.0 - exp(-Params.z * dt));

    int count = (int)Params3.w;
    for (int k = 0; k < MAX_DISTURBERS; k++)
    {
        if (k >= count) break;
        float4 d = Dist[k];
        float4 dv = DistVel[k];
        // against the stretch it covered this step, so a fast body leaves no gaps
        float2 from = d.xy - dv.xy * dt;
        float2 seg = d.xy - from;
        float along = saturate(dot(w - from, seg) / max(dot(seg, seg), 1e-6));
        float2 rel = w - (from + seg * along);
        float dist = length(rel);
        float r = max(d.z, 0.05);
        if (dist > r * 2.5) continue;
        float2 dir = rel / max(dist, 1e-3);
        float core = 1.0 - smoothstep(0.0, r, dist);            // under the body
        float halo = 1.0 - smoothstep(r * 0.5, r * 2.5, dist);  // the fog it shoves
        float strength = d.w;
        if (dv.z < 0.5)
        {
            // a body: the fog round it takes its velocity and is pushed aside, more the faster it goes
            float speed = length(dv.xy);
            float2 target = dv.xy * Params2.x + dir * Params2.y * (0.25 + speed);
            vel = lerp(vel, target, saturate(halo * strength * 8.0 * dt));
            // standing clears it over time; moving carves it by the distance covered
            density -= Params2.z * core * strength * dt * 0.4;
            density *= exp(-Params2.z * core * strength * speed * dt / r);
            // a little piles up in front of it
            float ring = saturate(halo - core);
            float ahead = speed > 0.1 ? saturate(dot(dir, dv.xy / speed)) : 0.0;
            density += (Params3.y - 1.0) * ring * ahead * saturate(speed * 0.5) * dt * 2.0;
        }
        else
        {
            // a puff (a note): one outward breath, clearing a little at its heart
            vel += dir * Params2.y * strength * halo;
            density -= 0.2 * core * strength;
        }
    }

    float speedNow = length(vel);
    if (speedNow > Params3.x) vel *= Params3.x / speedNow;
    density = clamp(density, 0.0, Params3.y);
    return float4(vel, density, 1);
}
