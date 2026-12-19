// Copies a texture of the same size (keeping a history for the next frame).

#include "fullscreen.hlsli"

FullscreenOut VSMain(uint id : SV_VertexID) { return Fullscreen(id); }

SDL_COMBINED Texture2D<float4> Source : register(t0, space2);
SDL_COMBINED SamplerState SourceSampler : register(s0, space2);

float4 PSMain(FullscreenOut i) : SV_Target0
{
    return Source.Load(int3(int2(i.position.xy), 0));
}
