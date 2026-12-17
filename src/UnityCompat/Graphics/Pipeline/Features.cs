using System;
using Kettle;
using UnityEngine.Rendering.RenderGraphModule;

namespace UnityEngine.Rendering.Universal
{
    /// <summary>URP's Full Screen Pass renderer feature (Bards' god rays): draws `passMaterial` over the camera colour at
    /// the injection point. With fetchColorBuffer the colour is copied first and the material reads it as _BlitTexture.</summary>
    public class FullScreenPassRendererFeature : ScriptableRendererFeature
    {
        public enum InjectionPoint
        {
            BeforeRenderingTransparents = RenderPassEvent.BeforeRenderingTransparents,
            BeforeRenderingPostProcessing = RenderPassEvent.BeforeRenderingPostProcessing,
            AfterRenderingPostProcessing = RenderPassEvent.AfterRenderingPostProcessing,
        }

        public InjectionPoint injectionPoint = InjectionPoint.AfterRenderingPostProcessing;
        public bool fetchColorBuffer = true;
        public ScriptableRenderPassInput requirements = ScriptableRenderPassInput.None;
        public Material passMaterial;
        public int passIndex;
        public bool bindDepthStencilAttachment;

        FullScreenPass pass;

        public override void Create() => pass = new FullScreenPass();

        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            if (passMaterial == null || pass == null) return;
            var cam = renderingData.cameraData;
            if (cam.cameraType == CameraType.Preview || cam.cameraType == CameraType.Reflection) return;
            pass.renderPassEvent = (RenderPassEvent)injectionPoint;
            pass.material = passMaterial; pass.passIndex = passIndex; pass.fetch = fetchColorBuffer;
            pass.ConfigureInput(requirements);
            renderer.EnqueuePass(pass);
        }

        sealed class FullScreenPass : ScriptableRenderPass
        {
            internal Material material;
            internal int passIndex;
            internal bool fetch;

            sealed class PassData { public TextureHandle source; public Material material; public int pass; }
            static readonly BaseRenderFunc<PassData, RasterGraphContext> Run = (d, ctx) =>
            {
                if (d.material != null) Blitter.BlitTexture(ctx.cmd, d.source, new Vector4(1, 1, 0, 0), d.material, d.pass);
                else Blitter.BlitTexture(ctx.cmd, d.source, new Vector4(1, 1, 0, 0), 0, true);
            };

            public override void RecordRenderGraph(RenderGraph graph, ContextContainer frameData)
            {
                var res = frameData.Get<UniversalResourceData>();
                var color = res.activeColorTexture;
                if (!color.IsValid()) return;
                var source = color;
                if (fetch)
                {
                    var desc = graph.GetTextureDesc(color);
                    desc.name = "FullscreenPassColorCopy"; desc.clearBuffer = false;
                    source = graph.CreateTexture(desc);
                    using (var b = graph.AddRasterRenderPass<PassData>("Copy Color Full Screen", out var copy))
                    {
                        copy.source = color; copy.material = null;
                        b.UseTexture(color);
                        b.SetRenderAttachment(source, 0, AccessFlags.WriteAll);
                        b.SetRenderFunc(Run);
                    }
                }
                using (var b = graph.AddRasterRenderPass<PassData>("Full Screen Pass", out var d))
                {
                    d.source = source; d.material = material; d.pass = passIndex;
                    b.UseTexture(source);
                    b.SetRenderAttachment(color, 0, AccessFlags.Write);
                    b.SetRenderFunc(Run);
                }
            }
        }
    }

    /// <summary>URP's SSAO renderer feature: it asks the renderer (<see cref="Requested"/>, read per camera) for the engine's
    /// own depth-based AO with its settings. Approximation: always applied after opaques, from depth (no normals pass).</summary>
    public class ScreenSpaceAmbientOcclusion : ScriptableRendererFeature
    {
        [Serializable]
        public class Settings
        {
            public int AOMethod, BlurQuality, Samples, SampleCount = -1;
            public bool Downsample, AfterOpaque, NormalSamples;
            public int Source;
            public float Intensity = 3f, DirectLightingStrength = 0.25f, Radius = 0.035f, Falloff = 100f;
        }

        public Settings m_Settings = new Settings();
        /// <summary>The SSAO feature that asked for the camera being set up (null = none). The renderer resets it per camera.</summary>
        public static ScreenSpaceAmbientOcclusion Requested;

        public override void Create() { }
        public override void AddRenderPasses(ScriptableRenderer renderer, ref RenderingData renderingData)
        {
            var t = renderingData.cameraData.cameraType;
            if (t == CameraType.Preview || t == CameraType.Reflection) return;
            Requested = this;
        }
    }
}
