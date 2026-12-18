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
    /// display time. Both eyes render in one <see cref="SceneRenderer.Render"/> call into the session's eye targets
    /// (the device copies those into the swapchain images), and are mirrored side by side to the window.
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

        void RenderXr(Camera cam, ViewSetup v)
        {
            var xr = gpu.Xr;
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
                eye.Tag = v.Tag;
                eye.Target = xr.EyeTargets[e];
                eyeViews.Add(eye);
            }
            Renderer.Render(eyeViews, clearUnusedBackbuffer: false);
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
