using System;
using System.Collections.Generic;
using Kettle.Render;
using UnityEngine;
using UnityEngine.Experimental.Rendering;
using UnityEngine.Rendering;
using UnityEngine.Rendering.RenderGraphModule;
using UnityEngine.Rendering.Universal;
using N = System.Numerics;

namespace Kettle.Compat
{
    // URP renderer features (Bards' frosted glass, god rays): each base camera lets the features enqueue their passes,
    // then the passes record into a render graph at two points of the camera — before post-processing (on the HDR colour)
    // and after it (on the final colour) — and their blits run here.
    public sealed partial class RenderBridge
    {
        const int ExternalColor = 1;
        readonly RenderGraph featureGraph = new RenderGraph("Kettle");
        readonly ContextContainer featureFrame = new ContextContainer();
        readonly RasterCommandBuffer featureCmd = new RasterCommandBuffer();
        readonly List<RenderTexture> graphTextures = new List<RenderTexture>();
        readonly List<Kettle.Render.PropertySheet> featureSheets = new List<Kettle.Render.PropertySheet>();
        readonly TextureRef colorRef = new TextureRef { Sampler = SamplerKey.LinearClamp };
        static readonly int BlitTexel = PropertyIds.Get("_BlitTexture_TexelSize"), BlitMip = PropertyIds.Get("_BlitMipLevel");
        static readonly string DebugSkipPass = Environment.GetEnvironmentVariable("KETTLE_SKIP_PASS");
        Camera featureCamera;
        bool featureWarned;
        readonly HashSet<string> featureLogged = new HashSet<string>();

        /// <summary>Per base camera, before it renders: the features enqueue their passes for it.</summary>
        void BeginFeatures(Camera cam)
        {
            featureCamera = null;
            Renderer.SsaoSettings.Enabled = false;
            var r = ScriptableRenderer.Main;
            if (r.Features.Count == 0) return;
            ScreenSpaceAmbientOcclusion.Requested = null;
            r.BeginCamera(cam, featureFrame);
            if (r.ActivePasses.Count > 0) featureCamera = cam;
            var ao = ScreenSpaceAmbientOcclusion.Requested?.m_Settings;
            if (ao != null)
            {
                ref var s = ref Renderer.SsaoSettings;
                s.Enabled = true; s.Intensity = ao.Intensity; s.Radius = ao.Radius; s.Falloff = ao.Falloff; s.DirectStrength = ao.DirectLightingStrength;
                s.Downsample = ao.Downsample; s.Samples = ao.SampleCount > 0 ? ao.SampleCount : ao.Samples switch { 0 => 12, 1 => 8, _ => 4 };
            }
        }

        void OnColorStage(ViewSetup v, GpuTexture color, bool afterPost)
        {
            if (featureCamera == null || color == null) return;
            var r = ScriptableRenderer.Main;
            var from = afterPost ? RenderPassEvent.AfterRenderingPostProcessing : RenderPassEvent.BeforeRendering;
            var to = afterPost ? (RenderPassEvent)int.MaxValue : RenderPassEvent.AfterRenderingPostProcessing;
            bool any = false;
            for (int i = 0; i < r.ActivePasses.Count && !any; i++) { var e = r.ActivePasses[i].renderPassEvent; any = e >= from && e < to; }
            if (!any) return;
            try
            {
                featureGraph.BeginRecording();
                var res = featureFrame.Get<UniversalResourceData>();
                var desc = new TextureDesc(color.Width, color.Height)
                {
                    format = afterPost ? GraphicsFormat.R8G8B8A8_SRGB : GraphicsFormat.R16G16B16A16_SFloat,
                    filterMode = UnityEngine.FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp, name = "_CameraColorAttachment",
                };
                res.activeColorTexture = res.cameraColor = featureGraph.ImportExternal(ExternalColor, desc);
                res.isActiveTargetBackBuffer = false;
                if (r.RecordPasses(featureGraph, featureFrame, from, to) == 0) return;
                colorRef.Texture = color; colorRef.Version++;
                int sheet = 0;
                for (int p = 0; p < featureGraph.Passes.Count; p++)
                {
                    var pass = featureGraph.Passes[p];
                    if (DebugSkipPass != null && pass.Name == DebugSkipPass) continue;
                    featureCmd.Reset();
                    pass.Execute(featureCmd);
                    if (featureCmd.Commands.Count == 0) continue;
                    SyncGlobals();   // the pass may have set globals for its own draw
                    var target = Resolve(pass.ColorAttachments[0], color)?.Texture;
                    if (target == null) continue;
                    for (int c = 0; c < featureCmd.Commands.Count; c++)
                    {
                        var cmd = featureCmd.Commands[c];
                        if (cmd.Kind != RasterCommandKind.Blit) { Warn("render-graph command " + cmd.Kind); continue; }
                        var src = cmd.SourceRT != null ? (cmd.SourceRT.rt != null ? Res.Texture(cmd.SourceRT.rt) : Res.Texture(cmd.SourceRT.externalTexture)) : Resolve(cmd.Source, color);
                        if (src == null) continue;
                        if (src.Texture == target) { Warn($"render pass '{pass.Name}' reads the texture it draws into"); continue; }
                        FeatureBlit(cmd, src, target, v, ref sheet);
                    }
                    if (pass.Name != null && featureLogged.Add(pass.Name)) Log.Info($"renderer features: first '{pass.Name}' -> {target.Width}x{target.Height} ({(afterPost ? "after" : "before")} post)");
                }
            }
            catch (Exception e) { if (!featureWarned) { featureWarned = true; Log.Exception(e, "renderer features"); } }
        }

        TextureRef Resolve(TextureHandle h, GpuTexture color)
        {
            if (h.ExternalId == ExternalColor) return colorRef;
            if (h.Imported != null) return h.Imported.rt != null ? Res.Texture(h.Imported.rt) : h.Imported.externalTexture != null ? Res.Texture(h.Imported.externalTexture) : null;
            int k = h.CreatedIndex;
            if (k <= 0) return null;
            var d = featureGraph.CreatedTextures[k - 1];
            while (graphTextures.Count < k) graphTextures.Add(null);
            var rt = graphTextures[k - 1];
            int w = Math.Max(1, d.width), hgt = Math.Max(1, d.height);
            if (d.sizeMode == TextureSizeMode.Scale) { w = Math.Max(1, (int)(color.Width * d.scale.x)); hgt = Math.Max(1, (int)(color.Height * d.scale.y)); }
            var fmt = d.format == GraphicsFormat.None ? GraphicsFormat.R16G16B16A16_SFloat : d.format;
            if (rt == null || rt.width != w || rt.height != hgt || rt.graphicsFormat != fmt)
            {
                rt?.Release();
                rt = new RenderTexture(new RenderTextureDescriptor(w, hgt, fmt, 0)) { name = d.name ?? "Render graph texture", filterMode = UnityEngine.FilterMode.Bilinear, wrapMode = TextureWrapMode.Clamp };
                rt.Create();
                graphTextures[k - 1] = rt;
            }
            return Res.Texture(rt);
        }

        void FeatureBlit(in RasterCommand c, TextureRef src, GpuTexture target, ViewSetup view, ref int sheet)
        {
            MaterialData md = c.Material != null ? Res.Material(c.Material) : null;
            if (md == null)
            {
                if (blitCopy == null)
                {
                    var sh = Kettle.Shaders.BuiltinShaderLibrary.Find("Hidden/BlitCopy") ?? Kettle.Shaders.BuiltinShaderLibrary.Find("Unlit/Texture");
                    if (sh == null) return;
                    blitCopy = new MaterialData { Shader = sh, Name = "Blit copy (Kettle)" };
                }
                md = blitCopy;
            }
            if (md?.Shader == null) return;
            if (sheet == featureSheets.Count) featureSheets.Add(new Kettle.Render.PropertySheet());
            var b = featureSheets[sheet++];
            b.Clear();
            float w = src.Texture.Width, h = src.Texture.Height;
            b.Textures[BlitMainTex] = src; b.Textures[BlitTexture] = src;
            b.Vectors[BlitMainTexel] = new N.Vector4(1f / w, 1f / h, w, h);
            b.Vectors[BlitTexel] = new N.Vector4(1f / w, 1f / h, w, h);
            var sb = c.ScaleBias == Vector4.zero ? new Vector4(1, 1, 0, 0) : c.ScaleBias;
            b.Vectors[BlitScaleBias] = new N.Vector4(sb.x, sb.y, sb.z, sb.w);
            b.Vectors[BlitMip] = new N.Vector4(c.MipLevel, 0, 0, 0);
            b.Version++;
            var item = new DrawItem
            {
                Mesh = BlitQuad(Vector2.one, Vector2.zero), SubMesh = 0, Material = md, Block = b,
                World = N.Matrix4x4.Identity, WorldInverse = N.Matrix4x4.Identity, LodFade = 1, RenderingLayerMask = 1,
            };
            var proj = GpuResources.M(Matrix4x4.Ortho(0, 1, 1, 0, -1, 1));
            Renderer.RenderToTarget(item, c.Material != null ? c.Pass : -1, proj, target, c.Material != null ? view : null);
        }

        void Warn(string what) { if (!featureWarned) { featureWarned = true; Log.NotYet(what); } }
    }
}
