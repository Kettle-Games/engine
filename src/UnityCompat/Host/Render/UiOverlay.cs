using System;
using System.Collections.Generic;
using Kettle.Render;
using Kettle.Shaders;
using UnityEngine;
using N = System.Numerics;
using Material = UnityEngine.Material;

namespace Kettle.Compat
{
    // Screen-space UI: UIWorld's overlay canvases drawn onto the backbuffer after post-processing. By default through
    // Kettle.UI (UiKettle.cs); this file is the legacy path (Bards' own UI materials as draw items), still used for
    // what Kettle.UI can't stand for (unknown materials, stencil masks of other shapes) and for world-space canvases.
    public sealed partial class RenderBridge
    {
        readonly List<DrawItem> uiItems = new List<DrawItem>(64);
        readonly Dictionary<UICanvasDraw, (GpuMesh mesh, int version)> uiMeshes = new Dictionary<UICanvasDraw, (GpuMesh, int)>();
        readonly Dictionary<Texture, Kettle.Render.PropertySheet> uiTexBlocks = new Dictionary<Texture, Kettle.Render.PropertySheet>();
        MaterialData uiDefault;
        readonly Dictionary<UICanvasDraw, Bounds> uiBounds = new Dictionary<UICanvasDraw, Bounds>();
        MeshVertex[] uiScratch = new MeshVertex[1024];
        static readonly int UiMainTex = PropertyIds.Get("_MainTex");
        static readonly int UiMainTexelSize = PropertyIds.Get("_MainTex_TexelSize");
        static readonly int UiTextureWidth = PropertyIds.Get("_TextureWidth"), UiTextureHeight = PropertyIds.Get("_TextureHeight");
        bool uiMaskWarned, uiStencilLogged;

        /// <summary>The game's screen-space UI is left out (the editor's scene view: Edit with the free camera).</summary>
        public static bool HideGameUi;

        void RenderUI()
        {
            if (HideGameUi) return;
            var overlay = UIWorld.Overlay;
            if (overlay.Count == 0) return;
            if (!UiLegacy)
            {
                long a0 = AllocProfile.On ? AllocProfile.Now() : 0;
                RenderUIKettle();
                if (AllocProfile.On) AllocProfile.Add("render: uGUI through Kettle.UI", null, a0);
                return;
            }
            if (!EnsureUiDefault()) return;
            uiItems.Clear();
            int w = gpu.Width, h = gpu.Height;
            for (int c = 0; c < overlay.Count; c++) AddCanvasItems(overlay[c], uiItems, w, h, screen: true);
            var proj = GpuResources.M(Matrix4x4.Ortho(0, w, 0, h, -1000, 1000));
            Renderer.RenderOverlay(uiItems, proj);
        }

        bool EnsureUiDefault()
        {
            if (uiDefault != null) return true;
            var sh = BuiltinShaderLibrary.Find("UI/Default");
            if (sh == null) return false;
            uiDefault = new MaterialData { Shader = sh, Name = "UI/Default (Kettle)", RenderQueue = 3000, Version = 0 };
            return true;
        }

        /// <summary>One canvas draw's batches as draw items. Screen: pixel space with scissor clips (w, h = target size).
        /// World: world-space canvases and 3D TextMeshPro, drawn in the camera's transparent pass (no clipping).</summary>
        void AddCanvasItems(UICanvasDraw d, List<DrawItem> dst, int w, int h, bool screen)
        {
            if (d.indexCount == 0 || d.batches.Count == 0) return;
            var gm = UiMesh(d);
            var world = d.localToWorld;
            var nworld = GpuResources.M(world);
            N.Vector3 bmin = default, bmax = default;
            if (!screen)
            {
                uiBounds.TryGetValue(d, out var lb);
                var wb = UnityEngine.Renderer.TransformBounds(lb, world);
                bmin = GpuResources.V3(wb.min); bmax = GpuResources.V3(wb.max);
            }
            for (int b = 0; b < d.batches.Count; b++) AddBatchItem(d, b, gm, world, nworld, bmin, bmax, dst, w, h, screen);
        }

        /// <summary>One batch of a canvas draw as a draw item (see <see cref="AddCanvasItems"/>).</summary>
        void AddBatchItem(UICanvasDraw d, int b, GpuMesh gm, in Matrix4x4 world, in N.Matrix4x4 nworld, N.Vector3 bmin, N.Vector3 bmax, List<DrawItem> dst, int w, int h, bool screen)
        {
            {
                var batch = d.batches[b];
                if (batch.indexCount == 0) return;
                var stc = batch.stencil;
                bool stencil = screen && stc.compare != UIStencilCompare.Disabled;
                if (!batch.colorWrite && !stencil) return;   // a mask graphic outside a stencil pass draws nothing
                if (!screen && stc.compare != UIStencilCompare.Disabled && !uiMaskWarned) { uiMaskWarned = true; Log.NotYet("UI stencil masks on world-space canvases: drawn unmasked"); }
                MaterialData md = null;
                if (batch.material) md = Res.Material(batch.material);
                else if (batch.isText) { var font = TMPro.TMP_Settings.defaultFontAsset; if (font != null && font.material) md = Res.Material(font.material); }
                md ??= uiDefault;
                if (md.Shader == null) return;
                var item = new DrawItem
                {
                    Mesh = gm, SubMesh = b, Material = md, Block = UiTextureBlock(batch.texture),
                    World = nworld, WorldInverse = N.Matrix4x4.Identity, LodFade = 1, RenderingLayerMask = 1,
                    BoundsMin = bmin, BoundsMax = bmax, Layer = d.layer, SortingOrder = d.sortingOrder,
                };
                if (stencil)
                {
                    item.Stencil = true; item.NoColor = !batch.colorWrite;
                    item.StencilCompare = stc.compare == UIStencilCompare.Equal ? CompareFunc.Equal : CompareFunc.Always;
                    item.StencilPass = stc.pass == UIStencilOp.Replace ? Kettle.Render.StencilOp.Replace : stc.pass == UIStencilOp.Zero ? Kettle.Render.StencilOp.Zero : Kettle.Render.StencilOp.Keep;
                    item.StencilRef = stc.reference; item.StencilReadMask = stc.readMask; item.StencilWriteMask = stc.writeMask;
                    if (!uiStencilLogged) { uiStencilLogged = true; Log.Info($"UI: first stencil-masked batch on '{d.canvas?.name}' ({stc})"); }
                }
                if (!screen) { N.Matrix4x4.Invert(nworld, out item.WorldInverse); }
                else if (batch.clip)
                {
                    var r = batch.clipRect;
                    var p0 = world.MultiplyPoint3x4(new Vector3(r.xMin, r.yMin, 0));
                    var p1 = world.MultiplyPoint3x4(new Vector3(r.xMax, r.yMax, 0));
                    float x0 = Math.Max(0, Math.Min(p0.x, p1.x)), x1 = Math.Min(w, Math.Max(p0.x, p1.x));
                    float y0 = Math.Max(0, Math.Min(p0.y, p1.y)), y1 = Math.Min(h, Math.Max(p0.y, p1.y));
                    if (x1 <= x0 || y1 <= y0) return;
                    item.Scissor = new N.Vector4(x0, h - y1, x1 - x0, y1 - y0);   // scissor y runs down from the top
                }
                dst.Add(item);
            }
        }

        /// <summary>World-space canvases and 3D text seen by this camera, into the frame's draw list.</summary>
        void AddWorldUI(Camera cam, List<DrawItem> draws)
        {
            var list = UIWorld.InWorld;
            if (list.Count == 0 || !EnsureUiDefault()) return;
            int mask = cam.cullingMask;
            for (int i = 0; i < list.Count; i++)
            {
                var d = list[i];
                if (d.renderMode == RenderMode.ScreenSpaceCamera ? d.camera != cam : ((1 << d.layer) & mask) == 0) continue;
                AddCanvasItems(d, draws, gpu.Width, gpu.Height, screen: false);
            }
        }

        Kettle.Render.PropertySheet UiTextureBlock(Texture t)
        {
            if (t == null) return null;
            if (!uiTexBlocks.TryGetValue(t, out var s)) uiTexBlocks[t] = s = new Kettle.Render.PropertySheet();
            var tr = Res.Texture(t);
            if (tr == null) return null;
            if (!s.Textures.TryGetValue(UiMainTex, out var old) || old != tr || s.Version == 0)
            {
                s.Textures[UiMainTex] = tr;
                s.Vectors[UiMainTexelSize] = new N.Vector4(1f / t.width, 1f / t.height, t.width, t.height);
                s.Vectors[UiTextureWidth] = new N.Vector4(t.width, 0, 0, 0);
                s.Vectors[UiTextureHeight] = new N.Vector4(t.height, 0, 0, 0);
                s.Version++;
            }
            return s;
        }

        GpuMesh UiMesh(UICanvasDraw d)
        {
            if (uiMeshes.TryGetValue(d, out var e) && e.version == d.version && e.mesh != null) return e.mesh;
            var gm = e.mesh ?? new GpuMesh();
            int n = d.vertexCount;
            if (uiScratch.Length < n) uiScratch = new MeshVertex[Math.Max(n, uiScratch.Length * 2)];
            Vector3 lo = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue), hi = -lo;
            for (int i = 0; i < n; i++)
            {
                ref readonly var s = ref d.vertices[i];
                lo = Vector3.Min(lo, s.position); hi = Vector3.Max(hi, s.position);
                ref var v = ref uiScratch[i];
                v.Px = s.position.x; v.Py = s.position.y; v.Pz = s.position.z;
                v.Nx = 0; v.Ny = 0; v.Nz = -1; v.Tx = 1; v.Ty = 0; v.Tz = 0; v.Tw = 1;
                // Canvas vertex colours are gamma; a linear-space project converts them (Canvas.vertexColorAlwaysGammaSpace off)
                v.R = Mathf.GammaToLinearSpace(s.color.r / 255f); v.G = Mathf.GammaToLinearSpace(s.color.g / 255f);
                v.B = Mathf.GammaToLinearSpace(s.color.b / 255f); v.A = s.color.a / 255f;
                v.U0 = s.uv0.x; v.V0 = s.uv0.y; v.U0z = s.uv0.z; v.U0w = s.uv0.w;
                v.U1 = s.uv1.x; v.V1 = s.uv1.y; v.U1z = s.uv1.z; v.U1w = s.uv1.w;
            }
            gm.Upload(gpu, Renderer.Uploads, new ReadOnlySpan<MeshVertex>(uiScratch, 0, n), new ReadOnlySpan<int>(d.indices, 0, d.indexCount));
            if (gm.SubMeshes.Length != d.batches.Count) gm.SubMeshes = new SubMeshRange[d.batches.Count];
            for (int b = 0; b < d.batches.Count; b++)
                gm.SubMeshes[b] = new SubMeshRange { IndexStart = d.batches[b].indexStart, IndexCount = d.batches[b].indexCount, BaseVertex = 0, Topology = Topology.Triangles };
            uiMeshes[d] = (gm, d.version);
            if (n > 0) { var bb = new Bounds(); bb.SetMinMax(lo, hi); uiBounds[d] = bb; }
            return gm;
        }
    }
}
