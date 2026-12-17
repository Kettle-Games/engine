using System;
using System.Collections.Generic;
using Kettle;
using Kettle.Render;
using SDL;
using UnityEngine;
using Camera = UnityEngine.Camera;
using static SDL.SDL3;

namespace Kettle.Compat
{
    /// <summary>
    /// <c>--stereo [ipd]</c>: renders the screen camera as two eyes, the way an OpenXR frame would ask for them (M10 readiness):
    /// one <see cref="SceneRenderer.Render"/> call with two views, each with its own view matrix (the camera moved half the
    /// interpupillary distance along its right axis), an asymmetric projection built from four field-of-view angles, and
    /// its own colour target (standing in for a swapchain image), run through the whole post chain and renderer
    /// features. The eyes are then copied side by side into the backbuffer. Nothing here is XR yet; it checks that the
    /// renderer has no single-view assumptions.
    /// </summary>
    public sealed unsafe partial class RenderBridge
    {
        float stereoIpd = -1;              // < 0: off
        bool stereoRead;
        readonly ViewSetup[] eyes = { new ViewSetup(), new ViewSetup() };
        readonly GpuTexture[] eyeTargets = new GpuTexture[2];
        readonly List<ViewSetup> eyeViews = new List<ViewSetup>(2);

        // Typical headset angles (radians): wider toward the outside of each eye, more below than above.
        const float InnerAngle = 0.70f, OuterAngle = 0.87f, UpAngle = 0.80f, DownAngle = 0.87f;

        bool StereoOn
        {
            get
            {
                if (!stereoRead)
                {
                    stereoRead = true;
                    var o = HostSystems.Options;
                    if (o != null && o.Extra.TryGetValue("stereo", out var s))
                    {
                        stereoIpd = float.TryParse(s, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out var ipd) ? ipd : 0.064f;
                        Log.Info($"render: stereo preview, two eye views {stereoIpd * 1000:0} mm apart, side by side");
                    }
                }
                return stereoIpd >= 0;
            }
        }

        /// <summary>Renders `v` (a screen camera, already set up) as two eyes and composes them into the backbuffer.</summary>
        void RenderStereo(Camera cam, ViewSetup v)
        {
            int w = Math.Max(1, gpu.Width / 2), h = gpu.Height;
            var right = cam.transform.right;
            eyeViews.Clear();
            for (int e = 0; e < 2; e++)
            {
                if (eyeTargets[e] == null || eyeTargets[e].Width != w || eyeTargets[e].Height != h)
                {
                    eyeTargets[e]?.Dispose();
                    eyeTargets[e] = GpuTexture.CreateTarget(gpu, w, h, GpuDevice.BackbufferFormat, sampled: true, name: e == 0 ? "LeftEye" : "RightEye");
                }
                float offset = (e == 0 ? -0.5f : 0.5f) * stereoIpd;
                // left eye: outer edge is its left; right eye: its right
                float l = e == 0 ? OuterAngle : InnerAngle, r = e == 0 ? InnerAngle : OuterAngle;
                float n = cam.nearClipPlane, f = cam.farClipPlane;
                var proj = Matrix4x4.Frustum(-n * MathF.Tan(l), n * MathF.Tan(r), -n * MathF.Tan(DownAngle), n * MathF.Tan(UpAngle), n, f);
                var view = Matrix4x4.Translate(new Vector3(-offset, 0, 0)) * cam.worldToCameraMatrix;

                var eye = eyes[e];
                eye.View = GpuResources.M(view);
                eye.Projection = GpuResources.M(proj);
                eye.Position = v.Position + GpuResources.V3(right) * offset;
                eye.Forward = v.Forward;
                eye.Near = n; eye.Far = f;
                eye.FieldOfView = (UpAngle + DownAngle) * Mathf.Rad2Deg;
                eye.Orthographic = false;
                eye.CullingMask = v.CullingMask; eye.Clear = v.Clear; eye.ClearColor = v.ClearColor; eye.Skybox = v.Skybox;
                eye.Width = w; eye.Height = h; eye.Overlay = false;
                eye.ReuseShadows = e == 1;   // one shadow map for both eyes, fitted to the left one
                eye.PostProcessing = v.PostProcessing; eye.Post = v.Post;
                eye.Tag = v.Tag;
                eye.Target = eyeTargets[e];
                eyeViews.Add(eye);
            }
            Renderer.Render(eyeViews, clearUnusedBackbuffer: false);

            var cmd = gpu.Cmd;
            for (int e = 0; e < 2; e++)
            {
                var blit = new SDL_GPUBlitInfo
                {
                    source = new SDL_GPUBlitRegion { texture = eyeTargets[e].Handle, w = (uint)w, h = (uint)h },
                    destination = new SDL_GPUBlitRegion { texture = gpu.Backbuffer.Handle, x = (uint)(e * w), w = (uint)w, h = (uint)h },
                    load_op = SDL_GPULoadOp.SDL_GPU_LOADOP_LOAD,
                    filter = SDL_GPUFilter.SDL_GPU_FILTER_LINEAR,
                };
                SDL_BlitGPUTexture(cmd, &blit);
            }
        }
    }
}
