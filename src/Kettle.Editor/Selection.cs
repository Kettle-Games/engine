using System;
using System.Collections.Generic;
using ImGuiNET;
using Kettle.Compat;
using Kettle.Compat.Editing;
using UnityEngine;
using NV2 = System.Numerics.Vector2;
using NV4 = System.Numerics.Vector4;

namespace Kettle.Editor
{
    /// <summary>How the move / rotate / scale handles appear (docs/EditorLook.md, "Handles are a setting").</summary>
    public enum HandleStyle
    {
        /// <summary>A: the current tool's handles fade in as the cursor nears the selection (the default).</summary>
        NearCursor,
        /// <summary>B: always shown; W / E / R pick the tool (Unity's way).</summary>
        Always,
        /// <summary>C: no handles; G / R / S start moving, turning or sizing, X / Y / Z lock an axis (Blender's way).</summary>
        Keys,
    }

    // Selecting and moving: the outline, the name tag, the pivot dot and its ground ring, handles by style, the ghost at
    // the old spot while dragging, the offset readout, Alt-drag copies, Blender-style keys.
    public static partial class EditorApp
    {
        public static HandleStyle Handles = HandleStyle.NearCursor;
        static float handleAlpha;
        static int lastHot = -1;
        static GizmoMode dragOp;
        static Vector3 groundOffset;
        static UnityEngine.Matrix4x4 dragStartMatrix;
        static bool copiedOnDrag;
        // C: a key-started transform, live until a click / Enter (keep) or right-click / Esc (undo)
        static bool modal; static int modalLock = -1; static NV2 modalMouse0; static float modalAngle0, modalDist0; static Vector3 modalHit0;

        // ------------------------------------------------------------------ handle visibility

        static float HandleAlphaFor(NV2 mouse)
        {
            if (Handles == HandleStyle.Keys || gizmo == GizmoMode.Select) return 0;
            if (Handles == HandleStyle.Always || dragAxis >= 0) return 1;
            if (!Project(Selected.transform.position, out var sp)) return 0;
            float d = (mouse - sp).Length() / Scale;
            float L = 0;
            if (Project(Selected.transform.position + Vector3.up * HandleSize(Selected.transform.position), out var tip)) L = (tip - sp).Length() / Scale;
            // fully shown within the handles' reach, gone 150 px beyond
            float near = Math.Max(70f, L + 20f), far = near + 150f;
            return Math.Clamp((far - d) / (far - near), 0f, 1f);
        }

        static uint AxisColor(int i, int hot, float alpha)
        {
            var t = Theme.Current;
            var c = i == hot ? new NV4(1, 1, 1, 1) : i == 0 ? t.AxisX : i == 1 ? t.AxisY : t.AxisZ;
            return Theme.Solid(Theme.WithAlpha(c, alpha));
        }

        // ------------------------------------------------------------------ marks on the selection

        static float GroundRingRadius()
        {
            var b = BoundsOf(Selected);
            return Mathf.Clamp(Mathf.Max(b.extents.x, b.extents.z) * 1.05f, 0.4f, 25f);
        }

        static Vector3 GroundRingPoint(Vector3 o, float r, int i, int n) { float a = i / (float)n * Mathf.PI * 2; return o + new Vector3(Mathf.Cos(a) * r, 0, Mathf.Sin(a) * r); }

        /// <summary>Over the ring or the pivot dot (they drag the selection along the ground).</summary>
        static bool HoverGround(NV2 mouse)
        {
            var o = Selected.transform.position;
            if (Project(o, out var so) && (mouse - so).Length() < 11 * Scale) return true;
            float r = GroundRingRadius();
            const int n = 48;
            bool hp = false; NV2 prev = default;
            for (int i = 0; i <= n; i++)
            {
                if (!Project(GroundRingPoint(o, r, i, n), out var sp)) { hp = false; continue; }
                if (hp && SegDist(mouse, prev, sp) < 7 * Scale) return true;
                prev = sp; hp = true;
            }
            return false;
        }

        /// <summary>The name tag, the pivot dot and the ground ring; while dragging, the offset readout.</summary>
        static void DrawSelectionMarks(ImDrawListPtr dl, int hot)
        {
            var t = Theme.Current;
            var tr = Selected.transform;
            var o = tr.position;
            // the ground ring: an ellipse on the ground under the pivot
            float r = GroundRingRadius();
            const int n = 64;
            uint ringCol = Theme.Solid(hot == 3 ? t.Accent : new NV4(1, 1, 1, 0.75f));
            uint ringShadow = Theme.Solid(new NV4(0, 0, 0, 0.3f));
            bool hp = false; NV2 prev = default;
            for (int i = 0; i <= n; i++)
            {
                if (!Project(GroundRingPoint(o, r, i, n), out var sp)) { hp = false; continue; }
                if (hp) { dl.AddLine(prev + new NV2(0, 1.5f * Scale), sp + new NV2(0, 1.5f * Scale), ringShadow, 2.5f * Scale); dl.AddLine(prev, sp, ringCol, (hot == 3 ? 2.5f : 1.6f) * Scale); }
                prev = sp; hp = true;
            }
            // the pivot dot
            if (Project(o, out var so))
            {
                dl.AddCircleFilled(so, 6.5f * Scale, Theme.Solid(new NV4(0, 0, 0, 0.35f)));
                dl.AddCircleFilled(so, 5f * Scale, Theme.Solid(hot == 3 ? t.Accent : new NV4(1, 1, 1, 1)));
            }
            // the name tag, above the object
            var b = BoundsOf(Selected);
            if (Project(b.center + Vector3.up * b.extents.y, out var top))
            {
                string name = Selected.name;
                var ts = ImGui.CalcTextSize(name);
                ImGui.PushFont(ImGuiBackend.BoldFont);
                ts = ImGui.CalcTextSize(name);
                float h = ts.Y + 8 * Scale;
                var min = new NV2(top.X - ts.X * 0.5f - 10 * Scale, top.Y - h - 12 * Scale);
                var max = min + new NV2(ts.X + 20 * Scale, h);
                dl.AddRectFilled(min + new NV2(0, 2) * Scale, max + new NV2(0, 2) * Scale, Theme.Solid(new NV4(0, 0, 0, 0.25f)), h * 0.5f);
                dl.AddRectFilled(min, max, Theme.Solid(t.Accent), h * 0.5f);
                dl.AddText(min + new NV2(10 * Scale, 4 * Scale), Theme.Solid(Theme.Hex("#1A1208")), name);
                ImGui.PopFont();
            }
        }

        /// <summary>What a drag has done so far, beside the cursor ("↔ 2.40 m", "turn 45°", "size ×1.50").</summary>
        static void DrawReadout(ImDrawListPtr dl, NV2 mouse)
        {
            if (!Selected) return;
            var tr = Selected.transform;
            string text;
            switch (dragOp)
            {
                case GizmoMode.Rotate:
                {
                    float a = Quaternion.Angle(dragStartRot, tr.rotation);
                    text = $"turn {a:0.#}°";
                    break;
                }
                case GizmoMode.Scale:
                {
                    var s = tr.localScale; var s0 = dragStartScale;
                    float f = Math.Abs(s0.x) > 1e-5f && Math.Abs(s.x / s0.x - 1) > 1e-4f ? s.x / s0.x : Math.Abs(s0.y) > 1e-5f && Math.Abs(s.y / s0.y - 1) > 1e-4f ? s.y / s0.y : Math.Abs(s0.z) > 1e-5f ? s.z / s0.z : 1;
                    text = $"size ×{f:0.00}";
                    break;
                }
                default:
                {
                    var d = tr.position - dragStartPos;
                    text = $"↔ {d.magnitude:0.00} m   x {d.x:+0.00;-0.00;0}  y {d.y:+0.00;-0.00;0}  z {d.z:+0.00;-0.00;0}";
                    break;
                }
            }
            if (copiedOnDrag) text = "copy · " + text;
            if (modal && modalLock >= 0) text += modalLock switch { 0 => "  · X", 1 => "  · Y", _ => "  · Z" };
            if (ImGui.GetIO().KeyCtrl) text += "  · snap";
            var t = Theme.Current;
            ImGui.PushFont(ImGuiBackend.MonoFont);
            var ts = ImGui.CalcTextSize(text);
            var min = mouse + new NV2(18, 18) * Scale;
            var max = min + ts + new NV2(16, 8) * Scale;
            dl.AddRectFilled(min, max, Theme.Solid(Theme.WithAlpha(t.PanelSolid, 0.9f)), (max.Y - min.Y) * 0.5f);
            dl.AddText(min + new NV2(8, 4) * Scale, Theme.Solid(t.Text), text);
            ImGui.PopFont();
        }

        // ------------------------------------------------------------------ dragging along the ground

        static bool GroundHit(Ray ray, float y, out Vector3 hit)
        {
            hit = default;
            if (Mathf.Abs(ray.direction.y) < 1e-4f) return false;
            float d = (y - ray.origin.y) / ray.direction.y;
            if (d < 0) return false;
            hit = ray.origin + ray.direction * d;
            return true;
        }

        // ------------------------------------------------------------------ C: Blender's keys

        static void TryStartModal(ImGuiIOPtr io, NV2 mouse)
        {
            if (modal || io.WantTextInput || flying || io.KeyCtrl || dragAxis >= 0) return;
            GizmoMode? op = ImGui.IsKeyPressed(ImGuiKey.G, false) ? GizmoMode.Move : ImGui.IsKeyPressed(ImGuiKey.R, false) ? GizmoMode.Rotate : ImGui.IsKeyPressed(ImGuiKey.S, false) ? GizmoMode.Scale : null;
            if (op == null) return;
            var t = Selected.transform;
            modal = true; modalLock = -1; dragOp = op.Value; dragAxis = 4;   // 4: no handle, the keys drive it
            copiedOnDrag = false;
            dragStartPos = t.position; dragStartRot = t.rotation; dragStartScale = t.localScale;
            startLocalPos = t.localPosition; startLocalRot = t.localRotation;
            dragStartMatrix = t.localToWorldMatrix;
            modalMouse0 = mouse;
            Project(dragStartPos, out var sp);
            modalAngle0 = MathF.Atan2(mouse.Y - sp.Y, mouse.X - sp.X);
            modalDist0 = Math.Max(4f, (mouse - sp).Length());
            ViewPlaneHit(MouseRay(mouse), out modalHit0);
        }

        static bool ViewPlaneHit(Ray ray, out Vector3 hit)
        {
            var n = CamForward;
            hit = default;
            float den = Vector3.Dot(ray.direction, n);
            if (Mathf.Abs(den) < 1e-5f) return false;
            float d = Vector3.Dot(dragStartPos - ray.origin, n) / den;
            hit = ray.origin + ray.direction * d;
            return true;
        }

        static Vector3 CamForward => (RenderBridge.Instance.ScreenWorldToCamera.inverse.MultiplyVector(new Vector3(0, 0, -1))).normalized;

        static void StepModal(ImGuiIOPtr io, NV2 mouse)
        {
            var t = Selected ? Selected.transform : null;
            if (t == null) { modal = false; dragAxis = -1; return; }
            if (ImGui.IsKeyPressed(ImGuiKey.X, false)) modalLock = modalLock == 0 ? -1 : 0;
            if (ImGui.IsKeyPressed(ImGuiKey.Y, false)) modalLock = modalLock == 1 ? -1 : 1;
            if (ImGui.IsKeyPressed(ImGuiKey.Z, false)) modalLock = modalLock == 2 ? -1 : 2;
            bool snap = io.KeyCtrl;
            var ray = MouseRay(mouse);
            Project(dragStartPos, out var sp);
            Vector3 axis = modalLock switch { 0 => Vector3.right, 1 => Vector3.up, 2 => Vector3.forward, _ => Vector3.zero };
            switch (dragOp)
            {
                case GizmoMode.Move:
                    if (modalLock >= 0)
                    {
                        // along the axis, from where the mouse ray passes closest to it
                        float s0 = AxisParam(dragStartPos, axis, MouseRay(modalMouse0)), s1 = AxisParam(dragStartPos, axis, ray);
                        float d = s1 - s0; if (snap) d = Mathf.Round(d * 4) / 4;
                        t.position = dragStartPos + axis * d;
                    }
                    else if (ViewPlaneHit(ray, out var hit))
                    {
                        var d = hit - modalHit0;
                        if (snap) d = new Vector3(Mathf.Round(d.x * 4) / 4, Mathf.Round(d.y * 4) / 4, Mathf.Round(d.z * 4) / 4);
                        t.position = dragStartPos + d;
                    }
                    break;
                case GizmoMode.Rotate:
                {
                    float a = MathF.Atan2(mouse.Y - sp.Y, mouse.X - sp.X);
                    float deg = Mathf.DeltaAngle(modalAngle0 * Mathf.Rad2Deg, a * Mathf.Rad2Deg);
                    if (snap) deg = Mathf.Round(deg / 15) * 15;
                    var ax = modalLock >= 0 ? axis : CamForward;
                    // screen angles run clockwise; turn the way the mouse goes as seen from the camera
                    if (Vector3.Dot(ax, CamForward) > 0) deg = -deg;
                    t.rotation = Quaternion.AngleAxis(-deg, ax) * dragStartRot;
                    break;
                }
                case GizmoMode.Scale:
                {
                    float f = Math.Max(0.01f, (mouse - sp).Length() / modalDist0);
                    if (snap) f = Mathf.Max(0.1f, Mathf.Round(f * 10) / 10);
                    var s = dragStartScale;
                    if (modalLock < 0) s *= f; else if (modalLock == 0) s.x *= f; else if (modalLock == 1) s.y *= f; else s.z *= f;
                    t.localScale = s;
                    break;
                }
            }
            bool keep = ImGui.IsMouseClicked(ImGuiMouseButton.Left) || ImGui.IsKeyPressed(ImGuiKey.Enter) || ImGui.IsKeyPressed(ImGuiKey.KeypadEnter);
            bool cancel = ImGui.IsMouseClicked(ImGuiMouseButton.Right) || ImGui.IsKeyPressed(ImGuiKey.Escape);
            if (cancel)
            {
                t.localPosition = startLocalPos; t.localRotation = startLocalRot; t.localScale = dragStartScale;
                modal = false; dragAxis = -1;
                Flash("Cancelled");
            }
            else if (keep) { modal = false; EndDrag(); }
        }

        // ------------------------------------------------------------------ the outline (drawn on the frame)

        static Outline outline;
        static bool outlineFailed;
        static readonly List<Outline.Item> outlineItems = new List<Outline.Item>();
        static readonly List<Renderer> selectionRenderers = new List<Renderer>();
        static GameObject selectionRenderersFor; static int selectionRenderersFrame;
        static readonly List<Renderer> pointedRenderers = new List<Renderer>();
        static GameObject pointedRenderersFor; static int pointedRenderersFrame;

        static void CollectRenderers() => CollectRenderers(Selected, selectionRenderers, ref selectionRenderersFor, ref selectionRenderersFrame);

        /// <summary>An object's meshes worth outlining (cached for half a second).</summary>
        static void CollectRenderers(GameObject target, List<Renderer> into, ref GameObject cachedFor, ref int cachedFrame)
        {
            if (cachedFor == target && Time.frameCount - cachedFrame < 30) return;
            cachedFor = target; cachedFrame = Time.frameCount;
            into.Clear();
            if (!target) return;
            foreach (var r in target.GetComponentsInChildren<Renderer>())
            {
                if (!r || r is ParticleSystemRenderer || r is LineRenderer) continue;
                if (PickBounds(r).extents.sqrMagnitude > 250000f) continue;   // sky domes, fog volumes
                into.Add(r);
            }
        }

        /// <summary>The outline of the selection (and its ghost while dragging), on the frame before the panels.</summary>
        static void DrawOutlines(Kettle.Render.GpuDevice gpu)
        {
            if (inVr || terrainMode || outlineFailed) return;
            if (!Selected && !flashTarget) return;
            var bridge = RenderBridge.Instance;
            if (bridge == null) return;
            try
            {
                outline ??= new Outline(gpu, bridge.Renderer.Uploads);
                var viewProj = bridge.ScreenProjection * bridge.ScreenWorldToCamera;
                var t = Theme.Current;
                float s = Scale;
                // the activity feed: what was just changed, outlined a moment in its source's colour, whoever changed it
                float fa = FlashAlpha;
                if (flashTarget && fa > 0 && flashTarget != Selected)
                {
                    CollectRenderers(flashTarget, pointedRenderers, ref pointedRenderersFor, ref pointedRenderersFrame);
                    var fc = Linear(flashColor); fc.W *= fa;
                    if (Gather(bridge, pointedRenderers, UnityEngine.Matrix4x4.identity, out var pr))
                        outline.Draw(gpu.Backbuffer, outlineItems, viewProj, fc, 1.8f * s, 3f * s * fa, pr);
                }
                if (!Selected) return;
                CollectRenderers();
                // the ghost: the same meshes where the drag started
                if (dragAxis >= 0 && Selected.transform)
                {
                    var back = dragStartMatrix * Selected.transform.localToWorldMatrix.inverse;
                    if (Gather(bridge, selectionRenderers, back, out var gr))
                        outline.Draw(gpu.Backbuffer, outlineItems, viewProj, new System.Numerics.Vector4(1, 1, 1, 0.55f), 1.2f * s, 0, gr, fill: 0.12f);
                }
                if (Gather(bridge, selectionRenderers, UnityEngine.Matrix4x4.identity, out var rect))
                {
                    var a = Linear(t.Accent);
                    outline.Draw(gpu.Backbuffer, outlineItems, viewProj, a, 2f * s, 4f * s, rect);
                }
            }
            catch (Exception e) { Log.Exception(e, "editor outline (off)"); outlineFailed = true; }
        }

        /// <summary>The selection's meshes (moved by `pre`, a world-space change) and their screen rectangle, grown for the glow.</summary>
        static bool Gather(RenderBridge bridge, List<Renderer> renderers, UnityEngine.Matrix4x4 pre, out System.Numerics.Vector4 rect)
        {
            outlineItems.Clear();
            float x0 = float.MaxValue, y0 = float.MaxValue, x1 = float.MinValue, y1 = float.MinValue;
            Span<Vector3> c = stackalloc Vector3[8];
            for (int i = 0; i < renderers.Count; i++)
            {
                var r = renderers[i];
                if (!r || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                Mesh m = r is SkinnedMeshRenderer smr ? smr.GetSkinnedMesh() : r.GetComponent<MeshFilter>() is MeshFilter mf ? mf.sharedMesh : null;
                if (m == null || m.vertexCount == 0) continue;
                var g = bridge.Res.Mesh(m);
                if (g == null) continue;
                var world = pre * r.transform.localToWorldMatrix;
                outlineItems.Add(new Outline.Item { Mesh = g, World = world });
                var b = m.bounds;
                for (int k = 0; k < 8; k++)
                    c[k] = world.MultiplyPoint3x4(new Vector3((k & 1) != 0 ? b.max.x : b.min.x, (k & 2) != 0 ? b.max.y : b.min.y, (k & 4) != 0 ? b.max.z : b.min.z));
                bool behind = false;
                for (int k = 0; k < 8; k++)
                {
                    if (!Project(c[k], out var sp)) { behind = true; break; }
                    x0 = Math.Min(x0, sp.X); y0 = Math.Min(y0, sp.Y); x1 = Math.Max(x1, sp.X); y1 = Math.Max(y1, sp.Y);
                }
                if (behind) { x0 = y0 = 0; x1 = y1 = 1e5f; }
            }
            float grow = 10 * Scale;
            rect = new System.Numerics.Vector4(x0 - grow, y0 - grow, x1 + grow, y1 + grow);
            return outlineItems.Count > 0;
        }

        static System.Numerics.Vector4 Linear(NV4 c)
        {
            static float L(float v) => v <= 0.04045f ? v / 12.92f : MathF.Pow((v + 0.055f) / 1.055f, 2.4f);
            return new System.Numerics.Vector4(L(c.X), L(c.Y), L(c.Z), c.W);
        }
    }
}
