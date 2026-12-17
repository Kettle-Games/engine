using System;
using System.Collections.Generic;
using Kettle.Render;
using UnityEngine;
using UnityEngine.Rendering.Universal;
using N = System.Numerics;

namespace Kettle.Compat
{
    // URP camera stacks: Overlay cameras in a base camera's cameraStack draw after it, onto the same target.
    // Approximation: they draw after the base camera's post-processing with no depth buffer (Bards' only overlay camera
    // draws the radial wheels with ZTest Always), in render-queue order, back to front within a queue.
    public sealed partial class RenderBridge
    {
        readonly List<DrawItem> stackItems = new List<DrawItem>(256);
        readonly List<long> stackKeys = new List<long>(256);
        long[] stackSortKeys = new long[256];
        DrawItem[] stackSorted = new DrawItem[256];

        void RenderStack(UniversalAdditionalCameraData baseExtra, ViewSetup baseView)
        {
            var stack = baseExtra.cameraStack;
            for (int s = 0; s < stack.Count; s++)
            {
                var oc = stack[s];
                if (!oc || !oc.isActiveAndEnabled) continue;
                var oextra = oc.GetComponent<UniversalAdditionalCameraData>();
                if (oextra != null && oextra.renderType != CameraRenderType.Overlay) continue;
                RenderCallbacks.RaiseBeginCameraRendering(oc);
                try
                {
                    var ov = SetupView(oc, oextra);
                    if (ov == null) continue;
                    Renderer.Draws.Clear();
                    CollectDraws(oc, ov);
                    SortStack(ov);
                    var viewProj = ov.View * ov.Projection;   // Numerics order: view then projection
                    Renderer.RenderOverlay(stackItems, viewProj, baseView.Target);
                }
                catch (Exception e) { Log.Exception(e, "overlay camera " + oc.name); }
                finally { Renderer.Draws.Clear(); RenderCallbacks.RaiseEndCameraRendering(oc); }
            }
        }

        void SortStack(ViewSetup v)
        {
            var draws = Renderer.Draws;
            int n = draws.Count;
            if (stackSortKeys.Length < n) { stackSortKeys = new long[n * 2]; stackSorted = new DrawItem[n * 2]; }
            for (int i = 0; i < n; i++)
            {
                var d = draws[i];
                var c = (d.BoundsMin + d.BoundsMax) * 0.5f;
                float dist = N.Vector3.Dot(c - v.Position, v.Forward);
                int far = (int)Math.Clamp(100000f - dist * 10f, 0, 0xFFFFFF);   // back to front
                stackSortKeys[i] = ((long)(d.Material?.RenderQueue ?? 3000) << 40) | ((long)far << 16) | (uint)i & 0xFFFF;
                stackSorted[i] = d;
            }
            Array.Sort(stackSortKeys, stackSorted, 0, n);
            stackItems.Clear();
            for (int i = 0; i < n; i++) stackItems.Add(stackSorted[i]);
        }
    }
}
