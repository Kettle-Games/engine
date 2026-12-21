// Bards' fog (Atmosphere's globals), shared by the lit, grass and foliage shaders and the Bards sky: Unity's distance
// fog, capped so far hills keep a trace of their own light (_FogLimit, the profile's fogMax), in the colour of the
// sky behind what it hides (the gradient sky's horizon-to-zenith, its sun band and halo, vibrance and haze, as far as
// the profile's fogSkyMatch), plus exponential height fog lying in the low ground. Unset (no Atmosphere) the globals
// are zero: plain fog colour, uncapped, no height fog, which is Kettle's fog as it was.
// Needs, from the including file's constant buffer: CameraPosition, FogColor (linear rgb, the fog's colour) and the
// Bards* vectors below.

#ifndef KETTLE_ATMOSPHERE
#define KETTLE_ATMOSPHERE

// AtmosphereSun        xyz direction to the sun (the sky's), w horizon glow
// AtmosphereSunColor   rgb the sky's sun colour (linear), a halo strength
// AtmosphereHalo       x halo size (degrees)
// HeightFog     x density at the ground height (per m), y falloff (per m), z ground height (world y), w most it hides
// AtmosphereSky        x how far the fog follows the sky's elevation, y sky curve, z sky vibrance, w sky haze
// AtmosphereZenith     rgb the sky's zenith colour (linear), a sky exposure
// FogLimit      x the least the distance fog leaves visible (1 - fogMax; 0 uncapped)

static const float AtmospherePi = 3.14159265;

float3 SkyGradient(float y, float3 horizon, float3 zenith, float curve)
{
    return lerp(horizon, zenith, pow(saturate(y), max(curve, 1e-3)));
}

// the sun's warm band along the horizon on its side, and its halo
float3 SunGlow(float3 d, float3 sunDir, float3 sunColor, float bandStrength, float haloSize, float haloStrength)
{
    float sunSide = saturate(dot(normalize(float3(d.x, 0, d.z) + 1e-5), normalize(float3(sunDir.x, 0, sunDir.z) + 1e-5)) * 0.5 + 0.5);
    float band = pow(1.0 - saturate(abs(d.y)), 6.0) * pow(sunSide, 4.0);
    float3 glow = sunColor * (band * bandStrength);
    if (haloSize > 0)
    {
        float angle = acos(clamp(dot(d, sunDir), -1.0, 1.0)) * (180.0 / AtmospherePi);
        glow += sunColor * (pow(saturate(1.0 - angle / haloSize), 3.0) * haloStrength);
    }
    return glow;
}

float SkyUp(float y) { return smoothstep(0.03, 0.35, y); }

float3 SkyVibrance(float3 color, float y, float vibrance)
{
    float luma = dot(color, float3(0.2126, 0.7152, 0.0722));
    return max(lerp(luma.xxx, color, 1.0 + vibrance * SkyUp(y)), 0);
}

// how much of what lies dist metres along d is hidden by the height fog (closed form along the ray)
float HeightFogAmount(float3 d, float dist)
{
    float density = HeightFog.x;
    if (density <= 0) return 0;
    float falloff = max(HeightFog.y, 1e-4);
    float camera = CameraPosition.y - HeightFog.z;
    float k = max(falloff * dist * d.y, -80.0);
    float along = abs(k) > 1e-4 ? (1.0 - exp(-k)) / k : 1.0 - 0.5 * k;
    float depth = density * dist * exp(clamp(-falloff * camera, -80.0, 80.0)) * along;
    return min(1.0 - exp(-depth), HeightFog.w);
}

// the haze along the horizon: the fog colour warmed by the sun's band and halo
float3 HorizonFogColor(float3 d)
{
    float3 color = FogColor.rgb;
    float3 sunDir = AtmosphereSun.xyz;
    if (dot(sunDir, sunDir) < 1e-6) return color;
    return color + SunGlow(d, normalize(sunDir), AtmosphereSunColor.rgb, AtmosphereSun.w, AtmosphereHalo.x, AtmosphereSunColor.a);
}

// the fog's colour looking along d: the sky behind, without its clouds, sun disc, moon or stars
float3 AtmosphereFogColor(float3 d)
{
    float3 horizon = HorizonFogColor(d);
    float match = AtmosphereSky.x;
    if (match <= 0 || d.y <= 0) return horizon;
    float3 sky = SkyGradient(d.y, FogColor.rgb, AtmosphereZenith.rgb, AtmosphereSky.y);
    sky += horizon - FogColor.rgb;
    sky = SkyVibrance(sky, d.y, AtmosphereSky.z) * AtmosphereZenith.a;
    float haze = HeightFogAmount(d, 100000.0) * lerp(1.0, AtmosphereSky.w, SkyUp(d.y));
    sky = lerp(sky, horizon, haze);
    return lerp(horizon, sky, match);
}

// the distance fog held under fogMax by a soft knee
float FogCap(float amount)
{
    float floorVisible = FogLimit.x;
    if (floorVisible > 0)
    {
        const float knee = 0.12;
        float cap = 1.0 - floorVisible;
        float h = saturate(0.5 + 0.5 * (cap - amount) / knee);
        amount = lerp(cap, amount, h) - knee * h * (1.0 - h);
    }
    return saturate(amount);
}

#endif
