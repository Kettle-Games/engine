// Meadow's tiles on "Kettle/Flat Lit" (a surface detail: engine/docs/Shaders.md): square tiles laid out in uv0 read
// as metres, grout between them, each tile its own tone, its edges bevelled in the normal. Tiles.json says what fills
// the values.
#define TileSize   DetailValue[0]   // xy the tile's size (m), z the grout's width (m), w the tone variation
#define GroutColor DetailValue[1]   // linear rgb

float TileHash(float2 c) { return frac(sin(dot(c, float2(12.9898, 78.233))) * 43758.5453); }

void Detail(inout DetailSurface s)
{
    float2 size = max(TileSize.xy, 0.01);
    float2 cell = floor(s.uv / size);
    float2 p = s.uv - (cell + 0.5) * size;   // from the tile's centre
    float2 edge = size * 0.5 - abs(p);       // to its sides
    float aa = max(length(fwidth(s.uv)), 1e-4);
    float inTile = smoothstep(TileSize.z * 0.5 - aa, TileSize.z * 0.5 + aa, min(edge.x, edge.y));
    float tone = 1 + (TileHash(cell) - 0.5) * 2 * TileSize.w;
    s.albedo = lerp(GroutColor.rgb, s.albedo * tone, inTile);
    // the bevel: the normal leans outward over the tile's last few centimetres
    float2 lean = sign(p) * (1 - saturate(edge / 0.03)) * inTile;
    s.normal = normalize(s.normal + (s.tangent * lean.x + s.bitangent * lean.y) * 0.5);
}
