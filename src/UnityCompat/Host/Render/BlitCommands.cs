using System;
using System.Collections.Generic;
using Kettle.Render;
using UnityEngine;
using N = System.Numerics;

namespace Kettle.Compat
{
    // Graphics.Blit and friends, queued by the compat layer and run here in order before each camera.
    public sealed partial class RenderBridge
    {
        GpuMesh blitQuad;
        readonly List<Kettle.Render.PropertySheet> blitSheets = new List<Kettle.Render.PropertySheet>();
        static readonly int BlitMainTex = PropertyIds.Get("_MainTex"), BlitMainTexel = PropertyIds.Get("_MainTex_TexelSize");
        static readonly int BlitTexture = PropertyIds.Get("_BlitTexture"), BlitScaleBias = PropertyIds.Get("_BlitScaleBias");
        MaterialData blitCopy;
        bool commandsWarned, copyWarned, blitLogged;

        void DrainCommands()
        {
            var list = RenderWorld.Commands;
            if (list.Count == 0) return;
            int sheet = 0;
            for (int i = 0; i < list.Count; i++)
            {
                var c = list[i];
                try
                {
                    switch (c.Type)
                    {
                        case GpuCommand.Kind.Blit: Blit(c, ref sheet); break;
                        case GpuCommand.Kind.CopyTexture:
                            if (c.Destination != null) Blit(new GpuCommand { Type = GpuCommand.Kind.Blit, Source = c.Source, Destination = c.Destination, Scale = Vector2.one, Pass = -1 }, ref sheet);
                            else if (!copyWarned) { copyWarned = true; Log.NotYet("Graphics.CopyTexture into a Texture2D on the GPU"); }
                            break;
                        default:
                            if (!commandsWarned) { commandsWarned = true; Log.NotYet("render command " + c.Type); }
                            break;
                    }
                }
                catch (Exception e) { if (!commandsWarned) { commandsWarned = true; Log.Exception(e, "Graphics.Blit"); } }
            }
            list.Clear();
        }

        void Blit(in GpuCommand c, ref int sheet)
        {
            if (c.Destination == null) { if (!commandsWarned) { commandsWarned = true; Log.NotYet("Graphics.Blit to the screen"); } return; }
            var target = Res.RenderTarget(c.Destination);
            if (target == null) return;
            MaterialData md;
            if (c.Material != null) md = Res.Material(c.Material);
            else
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
            if (sheet == blitSheets.Count) blitSheets.Add(new Kettle.Render.PropertySheet());
            var b = blitSheets[sheet++];
            if (c.Properties != null) Res.Convert(c.Properties.Sheet, b); else b.Clear();
            if (c.Source != null)
            {
                var src = Res.Texture(c.Source);
                if (src != null)
                {
                    b.Textures[BlitMainTex] = src; b.Textures[BlitTexture] = src;
                    float w = c.Source.width, h = c.Source.height;
                    b.Vectors[BlitMainTexel] = new N.Vector4(1f / w, 1f / h, w, h);
                }
            }
            var scale = c.Scale == Vector2.zero ? Vector2.one : c.Scale;
            b.Vectors[BlitScaleBias] = new N.Vector4(scale.x, scale.y, c.Offset.x, c.Offset.y);
            b.Version++;
            var item = new DrawItem
            {
                Mesh = BlitQuad(scale, c.Offset), SubMesh = 0, Material = md, Block = b,
                World = N.Matrix4x4.Identity, WorldInverse = N.Matrix4x4.Identity, LodFade = 1, RenderingLayerMask = 1,
            };
            // ortho with v = 0 at the top of the target: a render texture's row 0 is then v = 0, as for an uploaded Texture2D,
            // so blits don't flip their image (ping-pong simulations stay put)
            var proj = GpuResources.M(Matrix4x4.Ortho(0, 1, 1, 0, -1, 1));
            Renderer.RenderToTarget(item, c.Pass, proj, target);
            if (!blitLogged) { blitLogged = true; Log.Info($"first Graphics.Blit: {c.Source?.name} -> {c.Destination.name} {target.Width}x{target.Height} with {md.Name} pass {c.Pass}"); }
        }

        Vector2 quadScale = new Vector2(float.NaN, 0), quadOffset;
        MeshVertex[] quadVerts = new MeshVertex[4];
        static readonly int[] QuadIndices = { 0, 3, 2, 0, 2, 1 };   // clockwise on screen under the flipped ortho
        GpuMesh BlitQuad(Vector2 scale, Vector2 offset)
        {
            blitQuad ??= new GpuMesh();
            if (scale == quadScale && offset == quadOffset && blitQuad.SubMeshes.Length > 0) return blitQuad;
            quadScale = scale; quadOffset = offset;
            for (int i = 0; i < 4; i++)
            {
                float x = i >= 2 ? 1 : 0, y = i == 1 || i == 2 ? 1 : 0;
                ref var v = ref quadVerts[i];
                v = default;
                v.Px = x; v.Py = y; v.Pz = 0; v.Nz = -1; v.Tx = 1; v.Tw = 1; v.R = v.G = v.B = v.A = 1;
                v.U0 = x * scale.x + offset.x; v.V0 = y * scale.y + offset.y;
            }
            blitQuad.Upload(gpu, Renderer.Uploads, quadVerts, QuadIndices);
            blitQuad.SubMeshes = new[] { new SubMeshRange { IndexStart = 0, IndexCount = 6, Topology = Topology.Triangles } };
            return blitQuad;
        }
    }
}
