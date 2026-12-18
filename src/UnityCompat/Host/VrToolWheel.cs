using System;
using Kettle.Compat.Editing;
using Kettle.UI;
using UnityEngine;
using UVector3 = UnityEngine.Vector3;
using UQuaternion = UnityEngine.Quaternion;

namespace Kettle.Compat
{
    /// <summary>
    /// The tool wheel on the off hand (docs/TerrainEditor.md, VR): push the left thumbstick and a wheel of the brush's
    /// tools opens at the left controller, the wedge under the stick lit (a haptic tick as it moves on); let go and that
    /// tool is picked. Drawn with the native UI's wedges into a render texture on a quad facing the head, like the wrist
    /// panel (which hides while the wheel is open).
    /// </summary>
    static class VrToolWheel
    {
        const float Size = 320f, PixelScale = 2f, WorldWidth = 0.2f;
        static readonly TerrainTool[] tools = { TerrainTool.Raise, TerrainTool.Lower, TerrainTool.Smooth, TerrainTool.Flatten, TerrainTool.Paint, TerrainTool.Scatter, TerrainTool.Erase };
        static Ui ui;
        static RenderTexture rt;
        static GameObject quad;
        static bool open, installed;
        static int hovered = -1;
        public static bool Open => open;

        static readonly UiStyle root = new UiStyle { Width = UiSize.Percent(1), Height = UiSize.Percent(1) };
        static readonly UiStyle[] labels = new UiStyle[tools.Length];
        static readonly UiStyle centre = new UiStyle { Position = UiPosition.Anchored, Anchor = new System.Numerics.Vector2(0.5f, 0.5f), Pivot = new System.Numerics.Vector2(0.5f, 0.5f), Text = new UiTextStyle { Size = 17, Color = UiColor.Rgba(1, 1, 1, 0.7f), Align = UiTextAlign.Center } };
        static readonly Wedges wedges = new Wedges();

        sealed class Wedges : IUiDrawable
        {
            public void Draw(UiCanvas c, in UiDrawContext ctx)
            {
                float cx = ctx.Rect.X + ctx.Rect.W * 0.5f, cy = ctx.Rect.Y + ctx.Rect.H * 0.5f, ro = Math.Min(ctx.Rect.W, ctx.Rect.H) * 0.48f;
                float step = 360f / tools.Length;
                var b = TerrainEdits.Instance?.Brush;
                for (int i = 0; i < tools.Length; i++)
                {
                    bool lit = i == hovered, current = b != null && b.Tool == tools[i];
                    var fill = lit ? UiColor.Rgba(0.30f, 0.58f, 0.95f, 0.95f) : current ? UiColor.Rgba(0.22f, 0.30f, 0.40f, 0.92f) : UiColor.Rgba(0.08f, 0.10f, 0.13f, 0.86f);
                    c.Arc(cx, cy, ro * 0.38f, lit ? ro : ro * 0.94f, i * step - step * 0.5f, i * step + step * 0.5f, fill, gap: 4, cornerRadius: 8);
                }
            }
        }

        static void Install()
        {
            installed = true;
            for (int i = 0; i < tools.Length; i++)
            {
                // labels at the middle of each wedge: angle 0 = up, clockwise (as the wedges)
                float a = i * (MathF.PI * 2 / tools.Length), r = 0.33f;
                labels[i] = new UiStyle
                {
                    Position = UiPosition.Anchored, Pivot = new System.Numerics.Vector2(0.5f, 0.5f),
                    Anchor = new System.Numerics.Vector2(0.5f + r * MathF.Sin(a), 0.5f - r * MathF.Cos(a)),
                    Text = new UiTextStyle { Size = 19, Color = UiColor.White, Align = UiTextAlign.Center },
                };
            }
            HostSystems.Overlay += Render;
        }

        /// <summary>Called every VR frame with the left hand: opens, steers and closes the wheel. True while open.</summary>
        internal static bool Update(ref Kettle.Render.Xr.XrHand l, Kettle.Render.Xr.XrInput input, UVector3 grip, UVector3 head, float rigScale)
        {
            if (!installed) Install();
            float x = l.Stick.X, y = l.Stick.Y, mag = MathF.Sqrt(x * x + y * y);
            if (!open && mag > 0.6f) { open = true; hovered = -1; }
            if (!open) { if (quad) quad.SetActive(false); return false; }
            if (mag > 0.45f)
            {
                float deg = MathF.Atan2(x, y) * 180f / MathF.PI;   // 0 = up, clockwise
                if (deg < 0) deg += 360f;
                int i = (int)MathF.Round(deg / (360f / tools.Length)) % tools.Length;
                if (i != hovered) { hovered = i; input.Haptic(Kettle.Render.Xr.XrInput.Left, 0.25f, 0.015f); }
            }
            else if (mag < 0.25f)
            {
                var b = TerrainEdits.Instance?.Brush;
                if (hovered >= 0 && b != null && b.Tool != tools[hovered])
                {
                    b.Tool = tools[hovered];
                    input.Haptic(Kettle.Render.Xr.XrInput.Left, 0.6f, 0.04f);
                    Log.Info("VR tool wheel: " + b.Tool);
                }
                open = false; hovered = -1;
                if (quad) quad.SetActive(false);
                return false;
            }
            Ensure();
            quad.SetActive(true);
            var pos = grip + UVector3.up * (0.06f * rigScale);
            var toWheel = pos - head;
            quad.transform.position = pos;
            quad.transform.rotation = toWheel.sqrMagnitude > 1e-8f ? UQuaternion.LookRotation(toWheel.normalized, UVector3.up) : UQuaternion.identity;
            quad.transform.localScale = new UVector3(WorldWidth * rigScale, WorldWidth * rigScale, 1);
            return true;
        }

        static void Ensure()
        {
            if (quad) return;
            rt = new RenderTexture((int)(Size * PixelScale), (int)(Size * PixelScale), 0, UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_SRGB) { name = "VR Tool Wheel", filterMode = FilterMode.Trilinear };
            quad = new GameObject("VR Tool Wheel") { hideFlags = HideFlags.HideAndDontSave };
            UnityEngine.Object.DontDestroyOnLoad(quad);
            var mesh = new Mesh { name = "VR Tool Wheel" };
            mesh.vertices = new[] { new UVector3(-0.5f, -0.5f, 0), new UVector3(0.5f, -0.5f, 0), new UVector3(-0.5f, 0.5f, 0), new UVector3(0.5f, 0.5f, 0) };
            mesh.uv = new[] { new UnityEngine.Vector2(0, 1), new UnityEngine.Vector2(1, 1), new UnityEngine.Vector2(0, 0), new UnityEngine.Vector2(1, 0) };   // render targets keep row 0 at the top
            mesh.normals = new[] { -UVector3.forward, -UVector3.forward, -UVector3.forward, -UVector3.forward };
            mesh.triangles = new[] { 0, 2, 1, 2, 3, 1 };
            mesh.RecalculateBounds();
            quad.AddComponent<MeshFilter>().sharedMesh = mesh;
            // alpha-blended so the wheel's round edge shows the world behind it
            var mat = new Material(Shader.Find("Sprites/Default")) { name = "VR Tool Wheel", mainTexture = rt };
            var mr = quad.AddComponent<MeshRenderer>();
            mr.sharedMaterial = mat;
            mr.shadowCastingMode = UnityEngine.Rendering.ShadowCastingMode.Off;
        }

        static unsafe void Render(Kettle.Render.GpuDevice gpu)
        {
            if (!open || rt == null) return;
            var sys = NativeUi.System;
            if (sys == null) return;
            var target = RenderBridge.Instance?.Res.RenderTarget(rt);
            if (target == null) return;
            ui ??= new Ui(sys.Text) { DebugName = "VR tool wheel" };
            ui.Scale = PixelScale;
            ui.BeginFrame(Size, Size, Math.Max(1e-4f, Time.unscaledDeltaTime), null);
            try
            {
                ui.Begin("wheel", root);
                ui.Custom("wedges", -1, root, wedges);
                for (int i = 0; i < tools.Length; i++) ui.Label("tool", i, ToolName(tools[i]), labels[i]);
                ui.Label("centre", hovered >= 0 ? "let go" : "tools", centre);
                ui.End();
            }
            catch (Exception e) { Log.Exception(e, "VR tool wheel"); }
            ui.EndFrame();
            sys.Renderer.Render(gpu.Cmd, target, ui.Canvas, clear: true, clearColor: UiColor.Rgba(0, 0, 0, 0));
        }

        static string ToolName(TerrainTool t) => t switch
        {
            TerrainTool.Raise => "Raise", TerrainTool.Lower => "Lower", TerrainTool.Smooth => "Smooth", TerrainTool.Flatten => "Flatten",
            TerrainTool.Paint => "Paint", TerrainTool.Scatter => "Scatter", _ => "Erase",
        };
    }
}
