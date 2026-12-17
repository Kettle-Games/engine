// Kettle's plain copy for blits without a material (Graphics.Blit(src, dst), Blitter.BlitTexture(cmd, src, scaleBias,
// mip, bilinear), CopyTexture into a render texture): the full-screen triangle of Blit.hlsl, _BlitTexture at the
// blit's uv and mip level, written as it is.
Shader "Hidden/BlitCopy"
{
    SubShader
    {
        Tags { "RenderPipeline" = "UniversalPipeline" }
        ZTest Always ZWrite Off Cull Off Blend Off

        Pass
        {
            Name "BlitCopy"
            HLSLPROGRAM
            #pragma vertex Vert
            #pragma fragment Frag
            #include "Packages/com.unity.render-pipelines.universal/ShaderLibrary/Core.hlsl"
            #include "Packages/com.unity.render-pipelines.core/Runtime/Utilities/Blit.hlsl"

            half4 Frag(Varyings input) : SV_Target
            {
                return SAMPLE_TEXTURE2D_X_LOD(_BlitTexture, sampler_LinearClamp, input.texcoord, _BlitMipLevel);
            }
            ENDHLSL
        }
    }
}
