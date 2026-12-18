using System;
using Kettle;
using Kettle.Render;
using Kettle.Render.Xr;
using SDL;
using UnityEngine;
using Camera = UnityEngine.Camera;
using static SDL.SDL3;

namespace Kettle.Compat
{
    /// <summary>
    /// M10: with an OpenXR session running (<c>--xr</c>), the screen camera renders as the headset's two eyes. The
    /// camera is the rig: its position and heading place the tracking space in the world (pitch and roll come from the
    /// head), and each eye's pose and four field-of-view angles come from xrLocateViews for the frame's predicted
    /// display time. Both eyes render into the session's eye targets (the device copies those into the swapchain images),
    /// and are mirrored side by side to the window: with instanced stereo (<see cref="SceneRenderer.RenderStereo"/>, the
    /// default: one draw per object for both eyes), or one eye after the other (<c>--xr-stereo per-eye</c>).
    /// </summary>
    public sealed unsafe partial class RenderBridge
    {
        readonly ViewSetup[] xrEyes = { new ViewSetup(), new ViewSetup() };
        /// <summary>Where the tracking space sits in the world this frame (engine/Unity handedness): the rig.</summary>
        public static Vector3 XrRigPosition;
        public static Quaternion XrRigRotation = Quaternion.identity;
        /// <summary>World size of one tracked metre (1 = life size; god scale later).</summary>
        public static float XrRigScale = 1f;
        /// <summary>The hands place the world (VrTools' grab): the rig stops following the game camera.</summary>
        public static bool XrRigFree;

        bool XrOn => gpu.Xr != null && gpu.Xr.ShouldRender;

        /// <summary>The XR quality preset (PLAN M10): while the headset renders, depth of field is off and MSAA is 4×
        /// (the engine has no post AA to swap out), and <see cref="XrQualityChanged"/> lets the game lower its own
        /// costs (Bards: ground-fog steps, grass reach and density, god rays). On unless <c>--xr-quality off</c>.</summary>
        public static bool XrQuality = true;
        /// <summary>Raised with true when the headset starts rendering with the preset, false when it stops.</summary>
        public static event Action<bool> XrQualityChanged;
        /// <summary>Called each XR frame after the cameras' begin-rendering callbacks, right before the eyes render
        /// (the game's place to override per-camera globals for the headset).</summary>
        public static event Action XrBeforeRender;
        bool xrQualityApplied;
        static bool? xrQualityOption;

        /// <summary>Mixed reality asked for at start-up (<c>--xr-passthrough</c>); the wrist panel toggles it later.</summary>
        static bool xrMrApplied;

        /// <summary>After a camera's begin-rendering callbacks, before its globals are synced: the preset and the game's
        /// per-frame XR overrides, for the camera that becomes the headset's eyes.</summary>
        void XrBeforeCamera(Camera cam)
        {
            if (!XrOn || cam.targetTexture != null) return;
            XrQualityUpdate(true);
            if (XrQuality) XrBeforeRender?.Invoke();
        }

        void XrQualityUpdate(bool rendering)
        {
            if (xrQualityOption == null)
            {
                var o = HostSystems.Options;
                xrQualityOption = !(o != null && o.Extra.TryGetValue("xr-quality", out var q) && (q == "off" || q == "0" || q == "false"));
                XrQuality = xrQualityOption.Value;
                if (!XrQuality) Log.Info("XR: quality preset off (--xr-quality off)");
            }
            bool want = rendering && XrQuality;
            if (want == xrQualityApplied) return;
            xrQualityApplied = want;
            if (want) Log.Info("XR: quality preset on: DoF off, 4x MSAA, the game's own costs lowered");
            XrQualityChanged?.Invoke(want);
        }

        bool? xrInstanced;
        /// <summary>Instanced stereo for the headset's eyes (decided once, logged): on unless <c>--xr-stereo per-eye</c>
        /// (or KETTLE_XR_STEREO=per-eye) asks for one eye after the other, or the side-by-side target would be wider than
        /// D3D12's 16384-texel limit.</summary>
        bool XrInstancedStereo
        {
            get
            {
                if (xrInstanced != null) return xrInstanced.Value;
                var xr = gpu.Xr;
                string want = null;
                var o = HostSystems.Options;
                if (o != null && o.Extra.TryGetValue("xr-stereo", out var s)) want = s;
                want ??= Environment.GetEnvironmentVariable("KETTLE_XR_STEREO");
                string why = null;
                if (want != null && want.Equals("per-eye", StringComparison.OrdinalIgnoreCase)) why = "asked for";
                else if (xr == null || 2 * xr.EyeWidth > 16384) why = $"the eyes side by side ({2 * (xr?.EyeWidth ?? 0)} px) are wider than a texture can be";
                xrInstanced = why == null;
                if (why == null)
                    Log.Info($"XR: instanced stereo: one draw per object for both eyes (instances x2, eye = SV_InstanceID & 1) into a {2 * xr.EyeWidth}x{xr.EyeHeight} side-by-side target clipped at the middle (SV_ClipDistance); shadows once, post per eye. "
                        + "(SDL GPU renders one layer of an array texture per pass, so the two-layer SV_RenderTargetArrayIndex form isn't open to it.)");
                else Log.Info($"XR: per-eye stereo, each eye drawn on its own ({why})");
                return xrInstanced.Value;
            }
        }

        void RenderXr(Camera cam, ViewSetup v)
        {
            var xr = gpu.Xr;
            if (!xrMrApplied)
            {
                xrMrApplied = true;
                var o = HostSystems.Options;
                if (o != null && o.Extra.ContainsKey("xr-passthrough")) xr.MixedReality = true;
            }
            if (XrQuality) Renderer.Msaa = 4;
            if (!XrRigFree)
            {
                var fwd = cam.transform.forward; fwd.y = 0;
                XrRigPosition = cam.transform.position;
                XrRigRotation = fwd.sqrMagnitude > 1e-6f ? Quaternion.LookRotation(fwd.normalized, Vector3.up) : Quaternion.identity;
            }
            var rig = Matrix4x4.TRS(XrRigPosition, XrRigRotation, Vector3.one * XrRigScale);
            var flipZ = Matrix4x4.Scale(new Vector3(1, 1, -1));
            // clip planes follow the world's scale (a tabletop world keeps its near plane in hand reach)
            float n = cam.nearClipPlane * Math.Min(1f, XrRigScale) , f = cam.farClipPlane * Math.Max(1f, XrRigScale);

            eyeViews.Clear();
            for (int e = 0; e < 2; e++)
            {
                xr.EyePose(e, out var p, out var q, out var fov);
                var eyeWorld = rig * Matrix4x4.TRS(new Vector3(p.X, p.Y, p.Z), new Quaternion(q.X, q.Y, q.Z, q.W), Vector3.one);
                var view = flipZ * eyeWorld.inverse;
                var proj = Matrix4x4.Frustum(n * MathF.Tan(fov.AngleLeft), n * MathF.Tan(fov.AngleRight), n * MathF.Tan(fov.AngleDown), n * MathF.Tan(fov.AngleUp), n, f);
                Vector3 pos = eyeWorld.GetColumn(3);
                Vector3 forward = eyeWorld.MultiplyVector(Vector3.forward).normalized;

                var eye = xrEyes[e];
                eye.View = GpuResources.M(view);
                eye.Projection = GpuResources.M(proj);
                eye.Position = GpuResources.V3(pos);
                eye.Forward = GpuResources.V3(forward);
                eye.Near = n; eye.Far = f;
                eye.FieldOfView = (fov.AngleUp - fov.AngleDown) * Mathf.Rad2Deg;
                eye.Orthographic = false;
                eye.CullingMask = v.CullingMask; eye.Clear = v.Clear; eye.ClearColor = v.ClearColor; eye.Skybox = v.Skybox;
                eye.Width = xr.EyeWidth; eye.Height = xr.EyeHeight; eye.Overlay = false;
                eye.ReuseShadows = e == 1;
                eye.PostProcessing = v.PostProcessing; eye.Post = v.Post;
                if (XrQuality) eye.Post.DofOn = false;
                eye.AlphaFromDepth = xr.MixedReality;
                eye.Tag = v.Tag;
                eye.Target = xr.EyeTargets[e];
                eyeViews.Add(eye);
            }
            if (XrInstancedStereo) Renderer.RenderStereo(xrEyes[0], xrEyes[1]);
            else Renderer.Render(eyeViews, clearUnusedBackbuffer: false);
            xr.Rendered = true;

            // the desktop mirror: both eyes side by side, each fitted into half the window
            var cmd = gpu.Cmd;
            var clear = new SDL_GPUColorTargetInfo { texture = gpu.Backbuffer.Handle, load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_CLEAR, store_op = SDL_GPUStoreOp.SDL_GPU_STOREOP_STORE, clear_color = new SDL_FColor { a = 1 } };
            SDL_EndGPURenderPass(SDL_BeginGPURenderPass(cmd, &clear, 1, null));
            int halfW = Math.Max(1, gpu.Width / 2);
            float s = Math.Min(halfW / (float)xr.EyeWidth, gpu.Height / (float)xr.EyeHeight);
            uint w = (uint)Math.Max(1, xr.EyeWidth * s), h = (uint)Math.Max(1, xr.EyeHeight * s);
            for (int e = 0; e < 2; e++)
            {
                var blit = new SDL_GPUBlitInfo
                {
                    source = new SDL_GPUBlitRegion { texture = xr.EyeTargets[e].Handle, w = (uint)xr.EyeWidth, h = (uint)xr.EyeHeight },
                    destination = new SDL_GPUBlitRegion { texture = gpu.Backbuffer.Handle, x = (uint)(e * halfW + (halfW - w) / 2), y = (uint)((gpu.Height - h) / 2), w = w, h = h },
                    load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_LOAD,
                    filter = SDL_GPUFilter.SDL_GPU_FILTER_LINEAR,
                };
                SDL_BlitGPUTexture(cmd, &blit);
            }
        }
    }
}
