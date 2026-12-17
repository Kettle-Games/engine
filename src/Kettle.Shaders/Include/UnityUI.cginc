// Kettle's stand-in for Unity's UnityUI.cginc: the helpers uGUI shaders use for RectMask2D
// clipping and colour space.
#ifndef KETTLE_UNITY_UI_INCLUDED
#define KETTLE_UNITY_UI_INCLUDED

// 1 inside the rect (xy = min corner, zw = max corner, in the canvas's object space), 0 outside.
inline float UnityGet2DClipping(float2 position, float4 clipRect)
{
    float2 inside = step(clipRect.xy, position.xy) * step(position.xy, clipRect.zw);
    return inside.x * inside.y;
}

// sRGB vertex colours to linear (UI in a linear-space project).
inline half3 UIGammaToLinear(half3 value)
{
    half3 low = value * 0.0773993808h;
    half3 high = pow(value * 0.9478672986h + 0.0521327014h, 2.4h);
    return half3(value.r <= 0.04045h ? low.r : high.r, value.g <= 0.04045h ? low.g : high.g, value.b <= 0.04045h ? low.b : high.b);
}

#endif
