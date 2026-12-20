using System.Numerics;
using System.Runtime.InteropServices;
using Kettle.Platform;

namespace Kettle.Render;

/// <summary>
/// Bards' sky and fog. A camera that clears to its skybox, with RenderSettings.skybox on "Bards/Gradient Sky" (Bards'
/// Atmosphere sets one), draws that sky behind everything (sky.hlsl, Kettle's take on Bards' sky shader) instead of
/// its background colour. The fog of the lit, grass and foliage shaders takes Atmosphere's globals
/// (<c>_BardsFogSun</c>, <c>_BardsFogSunColor</c>, <c>_BardsFogHalo</c>, <c>_BardsHeightFog</c>, <c>_BardsFogSky</c>,
/// <c>_BardsFogZenith</c>, <c>_BardsFogLimit</c>): capped, in the colour of the sky behind, with height fog. Without
/// them (no Atmosphere) the fog is the scene's plain fog, as before.
/// </summary>
public sealed partial class SceneRenderer
{
    internal const string SkyShader = "Bards/Gradient Sky";

    [StructLayout(LayoutKind.Sequential)]
    struct SkyUniforms
    {
        public Matrix4x4 InverseViewProjection;
        public Vector4 CameraPosition, FogColor;
        public Vector4 BardsFogSun, BardsFogSunColor, BardsFogHalo, BardsHeightFog, BardsFogSky, BardsFogZenith, BardsFogLimit;
        public Vector4 ZenithColor, HorizonColor, GroundColor, Shape, SunDirection, SunColor, SunShape;
        public Vector4 CloudColor, CloudShadeColor, Clouds, MoonDirection, MoonColor, MoonShape, Stars, StarAxis;
    }

    GpuPipeline skyPipeline;
    SkyUniforms sky;
    bool drawSky;

    /// <summary>Whether last frame drew Bards' sky behind the scene.</summary>
    public bool SkyDrawn => drawSky;

    static readonly int FogSunId = Shader.PropertyToID("_BardsFogSun"), FogSunColorId = Shader.PropertyToID("_BardsFogSunColor"),
        FogHaloId = Shader.PropertyToID("_BardsFogHalo"), HeightFogId = Shader.PropertyToID("_BardsHeightFog"),
        FogSkyId = Shader.PropertyToID("_BardsFogSky"), FogZenithId = Shader.PropertyToID("_BardsFogZenith"),
        FogLimitId = Shader.PropertyToID("_BardsFogLimit"),
        ZenithColorId = Shader.PropertyToID("_ZenithColor"), HorizonColorId = Shader.PropertyToID("_HorizonColor"),
        SkyGroundColorId = Shader.PropertyToID("_GroundColor"), SkyCurveId = Shader.PropertyToID("_SkyCurve"),
        GroundSharpnessId = Shader.PropertyToID("_GroundSharpness"), SkySunDirectionId = Shader.PropertyToID("_SunDirection"),
        SkySunColorId = Shader.PropertyToID("_SunColor"), SunSizeId = Shader.PropertyToID("_SunSize"),
        SunHaloSizeId = Shader.PropertyToID("_SunHaloSize"), SunHaloStrengthId = Shader.PropertyToID("_SunHaloStrength"),
        HorizonGlowId = Shader.PropertyToID("_HorizonGlow"), CloudColorId = Shader.PropertyToID("_CloudColor"),
        CloudShadeColorId = Shader.PropertyToID("_CloudShadeColor"), CloudCoverageId = Shader.PropertyToID("_CloudCoverage"),
        CloudSoftnessId = Shader.PropertyToID("_CloudSoftness"), CloudScaleId = Shader.PropertyToID("_CloudScale"),
        CloudSpeedId = Shader.PropertyToID("_CloudSpeed"), ExposureId = Shader.PropertyToID("_Exposure"),
        SkyVibranceId = Shader.PropertyToID("_SkyVibrance"), SkyHazeId = Shader.PropertyToID("_SkyHaze"),
        MoonDirectionId = Shader.PropertyToID("_MoonDirection"), MoonColorId = Shader.PropertyToID("_MoonColor"),
        MoonSizeId = Shader.PropertyToID("_MoonSize"), MoonGlowId = Shader.PropertyToID("_MoonGlow"),
        StarIntensityId = Shader.PropertyToID("_StarIntensity"), StarDensityId = Shader.PropertyToID("_StarDensity"),
        StarChanceId = Shader.PropertyToID("_StarChance"), StarAxisId = Shader.PropertyToID("_StarAxis"),
        StarAngleId = Shader.PropertyToID("_StarAngle");

    void CreateSky()
    {
        using var vs = Device.CreateShader(Shaders("sky", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain");
        using var ps = Device.CreateShader(Shaders("sky", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", uniformBuffers: 1);
        skyPipeline = Device.CreatePipeline(new PipelineDesc
        {
            Name = "sky", Vertex = vs, Fragment = ps, Color = GpuFormat.Rgba16F,
            HasDepth = true, DepthTest = DepthTest.Always, DepthWrite = false,
        });
    }

    static Vector4 LinearColour(Vector4 c) => new(Linear(new Color(c.X, c.Y, c.Z, c.W)), c.W);

    /// <summary>Atmosphere's fog globals into the frame (all zero without one).</summary>
    void BardsFog()
    {
        frameData.BardsFogSun = Shader.GetGlobalVector(FogSunId);
        frameData.BardsFogSunColor = LinearColour(Shader.GetGlobalVector(FogSunColorId));
        frameData.BardsFogHalo = Shader.GetGlobalVector(FogHaloId);
        frameData.BardsHeightFog = Shader.GetGlobalVector(HeightFogId);
        frameData.BardsFogSky = Shader.GetGlobalVector(FogSkyId);
        frameData.BardsFogZenith = LinearColour(Shader.GetGlobalVector(FogZenithId));
        frameData.BardsFogLimit = Shader.GetGlobalVector(FogLimitId);
    }

    /// <summary>Whether this frame draws Bards' sky (the camera clears to its skybox, and the skybox is Bards'), and
    /// its values: called once the view is known.</summary>
    void PrepareSky(Camera cam, SceneLighting lighting, in Matrix4x4 viewProjection, Vector3 eye)
    {
        var m = lighting?.skybox;
        drawSky = m != null && m.shader?.name == SkyShader && (cam == null || cam.clearFlags == CameraClearFlags.Skybox);
        if (!drawSky) return;
        float F(int id, float fallback) => m.values.TryGetValue(id, out var x) ? x.X : fallback;
        Vector4 V(int id, Vector4 fallback) => m.values.TryGetValue(id, out var x) ? x : fallback;
        Vector4 C(int id, Vector4 fallback) => LinearColour(V(id, fallback));
        Matrix4x4.Invert(viewProjection, out sky.InverseViewProjection);
        sky.CameraPosition = new Vector4(eye, 1);
        // the fog's colour where fog is on (a volume's or the script's), else the scene's
        sky.FogColor = frameData.FogColor.W > 0 ? frameData.FogColor with { W = 1 } : new Vector4(Linear(lighting.fogColor), 1);
        sky.BardsFogSun = frameData.BardsFogSun; sky.BardsFogSunColor = frameData.BardsFogSunColor;
        sky.BardsFogHalo = frameData.BardsFogHalo; sky.BardsHeightFog = frameData.BardsHeightFog;
        sky.BardsFogSky = frameData.BardsFogSky; sky.BardsFogZenith = frameData.BardsFogZenith; sky.BardsFogLimit = frameData.BardsFogLimit;
        // the defaults are Bards' sky shader's own
        sky.ZenithColor = C(ZenithColorId, new Vector4(0.30f, 0.50f, 0.80f, 1));
        sky.HorizonColor = C(HorizonColorId, new Vector4(0.95f, 0.85f, 0.72f, 1));
        sky.GroundColor = C(SkyGroundColorId, new Vector4(0.42f, 0.40f, 0.38f, 1));
        sky.Shape = new Vector4(F(SkyCurveId, 0.45f), F(GroundSharpnessId, 6), F(ExposureId, 1), F(SkyVibranceId, 0.35f));
        sky.SunDirection = V(SkySunDirectionId, new Vector4(0, 0.6f, 0.8f, 0));
        sky.SunColor = C(SkySunColorId, new Vector4(1, 0.93f, 0.8f, 1));
        sky.SunShape = new Vector4(F(SunSizeId, 2), F(SunHaloSizeId, 18), F(SunHaloStrengthId, 0.35f), F(HorizonGlowId, 0.4f));
        sky.CloudColor = C(CloudColorId, new Vector4(1, 0.97f, 0.93f, 1));
        sky.CloudShadeColor = C(CloudShadeColorId, new Vector4(0.78f, 0.76f, 0.86f, 1));
        sky.Clouds = new Vector4(F(CloudCoverageId, 0.35f), F(CloudSoftnessId, 0.04f), F(CloudScaleId, 0.6f), F(CloudSpeedId, 0.004f));
        sky.MoonDirection = V(MoonDirectionId, new Vector4(0, -1, 0, 0));
        sky.MoonColor = C(MoonColorId, new Vector4(0.92f, 0.94f, 1, 1));
        sky.MoonShape = new Vector4(F(MoonSizeId, 2.6f), F(MoonGlowId, 0.35f), F(SkyHazeId, 0.4f), (float)Time.time);
        sky.Stars = new Vector4(F(StarIntensityId, 0), F(StarDensityId, 180), F(StarChanceId, 0.12f), F(StarAngleId, 0));
        sky.StarAxis = V(StarAxisId, new Vector4(0, 0.77f, 0.64f, 0));
    }

    void DrawSky(GpuPass pass)
    {
        if (!drawSky) return;
        pass.Bind(skyPipeline);
        pass.FragmentUniforms(0, sky);
        pass.Draw(3);
    }

    void DisposeSky() => skyPipeline?.Dispose();
}
