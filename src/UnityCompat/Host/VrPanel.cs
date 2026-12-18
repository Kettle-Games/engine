using System;
using System.Numerics;
using Kettle.Compat.Editing;
using Kettle.UI;
using UnityEngine;
using Kettle.World;
using UVector3 = UnityEngine.Vector3;
using UQuaternion = UnityEngine.Quaternion;

namespace Kettle.Compat
{
    /// <summary>
    /// A world-space panel drawn with the native UI (docs/UI.md U5): its own UI tree, drawn into a RenderTexture that a
    /// quad shows in the world; a ray is its pointer. The first one is the VR sculpting panel on the left wrist (tool,
    /// radius, strength, layers, undo, save), pointed at with the right controller, trigger to press.
    /// </summary>
    public static class VrPanel
    {
        const float W = 440, H = 372, PixelScale = 2f;       // UI units, and texture pixels per unit
        const float WorldWidth = 0.26f;                        // metres (tracked), scaled with the rig
        static Ui ui;
        static readonly UiInput input = new UiInput();
        static RenderTexture rt;
        static GameObject quad;
        static bool visible, pointerOn, pointerDown;
        static float pointerU, pointerV;

        public static bool Visible => visible;

        // ---- styles
        static readonly UiStyle root = new UiStyle
        {
            Width = UiSize.Percent(1), Height = UiSize.Percent(1), Padding = new UiEdges(18, 14), Gap = 10, Radius = 22,
            Background = UiColor.Rgba(0.07f, 0.09f, 0.11f, 1f), BorderWidth = 2, BorderColor = UiColor.Rgba(1, 1, 1, 0.16f),
        };
        static readonly UiStyle title = new UiStyle { Text = new UiTextStyle { Size = 22, Color = UiColor.White } };
        static readonly UiStyle small = new UiStyle { Text = new UiTextStyle { Size = 15, Color = UiColor.Rgba(1, 1, 1, 0.65f) } };
        static readonly UiStyle row = new UiStyle { Direction = UiDirection.Row, Gap = 8, AlignItems = UiAlign.Center, Width = UiSize.Percent(1) };
        static readonly UiStyle rowLabel = new UiStyle { Width = 92, Text = new UiTextStyle { Size = 17, Color = UiColor.Rgba(1, 1, 1, 0.8f) } };
        static readonly UiStyle value = new UiStyle { Width = UiSize.Grow(), Text = new UiTextStyle { Size = 19, Color = UiColor.White, Align = UiTextAlign.Center } };
        static readonly UiStyle button = MakeButton(UiColor.Rgba(1, 1, 1, 0.10f));
        static readonly UiStyle buttonOn = MakeButton(UiColor.Rgba(0.30f, 0.58f, 0.95f, 1f));
        static readonly UiStyle grow = new UiStyle { Width = UiSize.Grow() };

        static UiStyle MakeButton(UiColor bg) => new UiStyle
        {
            Padding = new UiEdges(6, 8), Radius = 10, Background = bg, Focusable = true, Width = UiSize.Grow(),
            AlignItems = UiAlign.Center, Justify = UiJustify.Center,
            Text = new UiTextStyle { Size = 17, Color = UiColor.White, Align = UiTextAlign.Center },
            Hover = new UiStateStyle { Background = UiColor.Rgba(0.45f, 0.70f, 1f, 0.55f) },
            Press = new UiStateStyle { Scale = 0.94f },
        };

        internal static void Install() => HostSystems.Overlay += Render;

        /// <summary>Places the panel above a hand (world pose of the grip) facing the head; hides it when null.</summary>
        internal static void Place(UVector3? grip, UVector3 head, float rigScale)
        {
            visible = grip.HasValue;
            if (!visible) { if (quad) quad.SetActive(false); return; }
            Ensure();
            quad.SetActive(true);
            var pos = grip.Value + UVector3.up * (0.13f * rigScale);
            var toPanel = pos - head;
            quad.transform.position = pos;
            quad.transform.rotation = toPanel.sqrMagnitude > 1e-8f ? UQuaternion.LookRotation(toPanel.normalized, UVector3.up) : UQuaternion.identity;
            quad.transform.localScale = new UVector3(WorldWidth * rigScale, WorldWidth * H / W * rigScale, 1);
        }

        /// <summary>Where a world ray meets the panel (distance along it), and sets it as the pointer.</summary>
        internal static bool Point(Ray ray, bool down, out float distance)
        {
            distance = 0; pointerOn = false;
            if (!visible || !quad) return false;
            var t = quad.transform;
            var n = t.forward;
            float denom = UVector3.Dot(ray.direction, n);
            if (Math.Abs(denom) < 1e-5f) return false;
            float d = UVector3.Dot(t.position - ray.origin, n) / denom;
            if (d <= 0) return false;
            var local = t.InverseTransformPoint(ray.GetPoint(d));
            if (local.x < -0.5f || local.x > 0.5f || local.y < -0.5f || local.y > 0.5f) return false;
            pointerOn = true; pointerDown = down; pointerU = local.x + 0.5f; pointerV = 0.5f - local.y;
            distance = d;
            if (down && Environment.GetEnvironmentVariable("KETTLE_VR_DEBUG") == "1") Log.Info($"VR panel: pressed at {pointerU * W:0}, {pointerV * H:0}");
            return true;
        }

        static void Ensure()
        {
            if (quad) return;
            rt = new RenderTexture((int)(W * PixelScale), (int)(H * PixelScale), 0, UnityEngine.Experimental.Rendering.GraphicsFormat.R8G8B8A8_SRGB) { name = "VR Panel", filterMode = FilterMode.Trilinear };
            rt.useMipMap = false;
            // a 1x1 quad facing -z (its front is seen looking along +z)
            quad = new GameObject("VR Panel") { hideFlags = HideFlags.HideAndDontSave };
            UnityEngine.Object.DontDestroyOnLoad(quad);
            var mesh = new Mesh { name = "VR Panel" };
            mesh.vertices = new[] { new UVector3(-0.5f, -0.5f, 0), new UVector3(0.5f, -0.5f, 0), new UVector3(-0.5f, 0.5f, 0), new UVector3(0.5f, 0.5f, 0) };
            mesh.uv = new[] { new UnityEngine.Vector2(0, 1), new UnityEngine.Vector2(1, 1), new UnityEngine.Vector2(0, 0), new UnityEngine.Vector2(1, 0) };   // render targets keep row 0 at the top
            mesh.normals = new[] { -UVector3.forward, -UVector3.forward, -UVector3.forward, -UVector3.forward };
            mesh.triangles = new[] { 0, 2, 1, 2, 3, 1 };
            mesh.RecalculateBounds();
            quad.AddComponent<MeshFilter>().sharedMesh = mesh;
            quad.AddComponent<MeshRenderer>();
            var mat = new Material(Shader.Find("Universal Render Pipeline/Unlit")) { name = "VR Panel" };
            mat.SetTexture("_BaseMap", rt); mat.mainTexture = rt;
            mat.SetColor("_BaseColor", Color.white);
            quad.GetComponent<MeshRenderer>().sharedMaterial = mat;
        }

        static unsafe void Render(Kettle.Render.GpuDevice gpu)
        {
            if (!visible || rt == null) return;
            var sys = NativeUi.System;
            if (sys == null) return;
            var target = RenderBridge.Instance?.Res.RenderTarget(rt);
            if (target == null) return;
            ui ??= new Ui(sys.Text) { DebugName = "VR wrist panel" };
            input.ClearPointers(); input.ClearButtons();
            if (pointerOn) input.AddPointer(0, pointerU * W, pointerV * H, pointerDown);
            ui.HoverFocuses = true;
            ui.Scale = PixelScale;
            ui.BeginFrame(W, H, Math.Max(1e-4f, Time.unscaledDeltaTime), input);
            try { Build(ui); }
            catch (Exception e) { Log.Exception(e, "VR panel"); }
            ui.EndFrame();
            sys.Renderer.Render(gpu.Cmd, target, ui.Canvas, clear: true, clearColor: UiColor.Rgba(0.07f, 0.09f, 0.11f, 1f));
        }

        static readonly string[] toolNames = { "Raise", "Lower", "Smooth", "Flatten", "Paint" };
        static string radiusText = "", strengthText = "", statusText = "";
        static float shownRadius = -1, shownStrength = -1; static int shownStrokes = -1; static bool shownDirty;

        static void Build(Ui u)
        {
            var edits = TerrainEdits.Instance;
            if (edits == null) return;
            var b = edits.Brush;
            u.Begin("panel", root);
            u.Label("title", VrTools.Sculpting ? "Sculpt" : "Sculpt (off — X turns it on)", title);
            u.Begin("tools", row);
            for (int i = 0; i < toolNames.Length; i++)
                if (u.Button("tool", i, toolNames[i], (int)b.Tool == i ? buttonOn : button)) { b.Tool = (TerrainTool)i; Log.Info("VR panel: " + b.Tool); }
            u.End();

            if (shownRadius != b.Radius) { shownRadius = b.Radius; radiusText = $"{b.Radius:0.#} m"; }
            if (shownStrength != b.Strength) { shownStrength = b.Strength; strengthText = $"{b.Strength:0.##}"; }
            u.Begin("radius", row);
            u.Label("l", "Radius", rowLabel);
            if (u.Button("minus", "−", button)) b.Radius = Math.Max(0.5f, b.Radius / 1.25f);
            u.Label("v", radiusText, value);
            if (u.Button("plus", "+", button)) b.Radius = Math.Min(400f, b.Radius * 1.25f);
            u.End();
            u.Begin("strength", row);
            u.Label("l", "Strength", rowLabel);
            if (u.Button("minus", "−", button)) b.Strength = Math.Max(0.02f, b.Strength / 1.25f);
            u.Label("v", strengthText, value);
            if (u.Button("plus", "+", button)) b.Strength = Math.Min(3f, b.Strength * 1.25f);
            u.End();

            if (VrTools.LineKinds != null)
            {
                // trace a line instead of sculpting: the button steps through the host's kinds and off
                u.Begin("line", row);
                u.Label("l", "Line", rowLabel);
                int k = VrTools.LineKind == null ? -1 : Array.IndexOf(VrTools.LineKinds, VrTools.LineKind);
                string label = k < 0 ? "Off (sculpt)" : VrTools.LineLabels[k];
                if (u.Button("kind", label, k < 0 ? button : buttonOn))
                {
                    k = k + 1 >= VrTools.LineKinds.Length ? -1 : k + 1;
                    VrTools.LineKind = k < 0 ? null : VrTools.LineKinds[k];
                    if (VrTools.LineKind != null) VrTools.PlaceKind = null;
                    Log.Info("VR panel: line " + (VrTools.LineKind ?? "off"));
                }
                u.End();
            }
            if (VrTools.PlaceKinds != null)
            {
                // a palette of things to drop with the trigger (structures, stamps): steps through the kinds and off
                u.Begin("place", row);
                u.Label("l", "Place", rowLabel);
                int k = VrTools.PlaceKind == null ? -1 : Array.IndexOf(VrTools.PlaceKinds, VrTools.PlaceKind);
                string label = k < 0 ? "Off" : VrTools.PlaceLabels[k];
                if (u.Button("prev", "<", button))
                {
                    k = k <= -1 ? VrTools.PlaceKinds.Length - 1 : k - 1;
                    VrTools.PlaceKind = k < 0 ? null : VrTools.PlaceKinds[k];
                    if (VrTools.PlaceKind != null) VrTools.LineKind = null;
                    Log.Info("VR panel: place " + (VrTools.PlaceKind ?? "off"));
                }
                if (u.Button("kind", label, k < 0 ? button : buttonOn))
                {
                    k = k + 1 >= VrTools.PlaceKinds.Length ? -1 : k + 1;
                    VrTools.PlaceKind = k < 0 ? null : VrTools.PlaceKinds[k];
                    if (VrTools.PlaceKind != null) VrTools.LineKind = null;
                    Log.Info("VR panel: place " + (VrTools.PlaceKind ?? "off"));
                }
                u.End();
            }
            u.Begin("actions", row);
            if (u.Button("undo", "Undo", button)) { EditCommands.Undo(); Log.Info("VR panel: undo"); }
            if (u.Button("redo", "Redo", button)) EditCommands.Redo();
            if (u.Button("save", "Save", button)) { var w = EditCommands.SaveAll(); Log.Info($"VR panel: saved {w.Count} file(s)"); }
            if (VrTools.ToggleEditor != null && u.Button("editor", "Editor", button)) { VrTools.ToggleEditor(); Log.Info("VR panel: editor"); }
            var xr = HostSystems.Gpu?.Xr;   // mixed reality: the room shows where the world has nothing (sky)
            if (xr?.MixedRealityMethod != null && u.Button("mr", "Room", xr.MixedReality ? buttonOn : button)) xr.MixedReality = !xr.MixedReality;
            u.End();

            int strokes = b.Active?.StrokeCount ?? 0;
            if (strokes != shownStrokes || edits.Dirty != shownDirty)
            {
                shownStrokes = strokes; shownDirty = edits.Dirty;
                statusText = $"{strokes} stroke{(strokes == 1 ? "" : "s")}{(edits.Dirty ? " · unsaved" : "")} · stick: radius, flick: tool";
            }
            u.Label("status", statusText, small);
            u.End();
        }
    }
}
