using System;
using System.Collections.Generic;
using Kettle.Render;
using Kettle.Shaders;
using UnityEngine;
using N = System.Numerics;
using Material = UnityEngine.Material;

namespace Kettle.Compat
{
    // Screen-space UI: UIWorld's overlay canvases drawn onto the backbuffer after post-processing.
    public sealed partial class RenderBridge
    {
        readonly List<DrawItem> uiItems = new List<DrawItem>(64);
        readonly Dictionary<UICanvasDraw, (GpuMesh mesh, int version)> uiMeshes = new Dictionary<UICanvasDraw, (GpuMesh, int)>();
        readonly Dictionary<Texture, Kettle.Render.PropertySheet> uiTexBlocks = new Dictionary<Texture, Kettle.Render.PropertySheet>();
        MaterialData uiDefault;
        MeshVertex[] uiScratch = new MeshVertex[1024];
        static readonly int UiMainTex = PropertyIds.Get("_MainTex");
        static readonly int UiMainTexelSize = PropertyIds.Get("_MainTex_TexelSize");
        static readonly int UiTextureWidth = PropertyIds.Get("_TextureWidth"), UiTextureHeight = PropertyIds.Get("_TextureHeight");
        bool uiMaskWarned;

        void RenderUI()
        {
            var overlay = UIWorld.Overlay;
            if (overlay.Count == 0) return;
            if (uiDefault == null)
            {
                var sh = BuiltinShaderLibrary.Find("UI/Default");
                if (sh == null) return;
                uiDefault = new MaterialData { Shader = sh, Name = "UI/Default (Kettle)", RenderQueue = 3000, Version = 0 };
            }
            uiItems.Clear();
            int w = gpu.Width, h = gpu.Height;
            for (int c = 0; c < overlay.Count; c++)
            {
                var d = overlay[c];
                if (d.indexCount == 0 || d.batches.Count == 0) continue;
                var gm = UiMesh(d);
                var world = d.localToWorld;
                var nworld = GpuResources.M(world);
                for (int b = 0; b < d.batches.Count; b++)
                {
                    var batch = d.batches[b];
                    if (!batch.colorWrite || batch.indexCount == 0) continue;
                    if (batch.stencil.compare != UIStencilCompare.Disabled && !uiMaskWarned) { uiMaskWarned = true; Log.NotYet("UI stencil masks (Mask component): drawn unmasked"); }
                    MaterialData md = null;
                    if (batch.material) md = Res.Material(batch.material);
                    else if (batch.isText) { var font = TMPro.TMP_Settings.defaultFontAsset; if (font != null && font.material) md = Res.Material(font.material); }
                    md ??= uiDefault;
                    if (md.Shader == null) continue;
                    var item = new DrawItem
                    {
                        Mesh = gm, SubMesh = b, Material = md, Block = UiTextureBlock(batch.texture),
                        World = nworld, WorldInverse = N.Matrix4x4.Identity, LodFade = 1, RenderingLayerMask = 1,
                    };
                    if (batch.clip)
                    {
                        var r = batch.clipRect;
                        var p0 = world.MultiplyPoint3x4(new Vector3(r.xMin, r.yMin, 0));
                        var p1 = world.MultiplyPoint3x4(new Vector3(r.xMax, r.yMax, 0));
                        float x0 = Math.Max(0, Math.Min(p0.x, p1.x)), x1 = Math.Min(w, Math.Max(p0.x, p1.x));
                        float y0 = Math.Max(0, Math.Min(p0.y, p1.y)), y1 = Math.Min(h, Math.Max(p0.y, p1.y));
                        if (x1 <= x0 || y1 <= y0) continue;
                        item.Scissor = new N.Vector4(x0, h - y1, x1 - x0, y1 - y0);   // scissor y runs down from the top
                    }
                    uiItems.Add(item);
                }
            }
            var proj = GpuResources.M(Matrix4x4.Ortho(0, w, 0, h, -1000, 1000));
            Renderer.RenderOverlay(uiItems, proj);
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
            for (int i = 0; i < n; i++)
            {
                ref readonly var s = ref d.vertices[i];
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
            return gm;
        }
    }
}
