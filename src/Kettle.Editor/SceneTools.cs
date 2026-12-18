using System;
using ImGuiNET;
using Kettle.Compat;
using Kettle.Compat.Editing;
using Kettle.Input;
using UnityEngine;
using NV2 = System.Numerics.Vector2;

namespace Kettle.Editor
{
    public enum GizmoMode { Move, Rotate, Scale, Select }

    // The world under the panels: free camera, click to select, move / rotate / scale handles.
    public static partial class EditorApp
    {
        static GizmoMode gizmo = GizmoMode.Move;
        static bool localAxes;
        static bool freeCamera, flying;
        static Vector3 camPos; static float camYaw, camPitch, camSpeed = 12f;
        /// <summary>The orbit pivot's distance ahead of the camera (Alt-drag orbits it, scroll dollies toward it, F sets it).</summary>
        static float orbitDist = 12f;
        static bool orbiting, panning;
        // Play: the camera eases from where it flew back to the game camera, then hands over
        static bool returning; static float returnT; static Vector3 returnFrom; static float returnYaw0, returnPitch0;
        static float[] savedPose, pose = new float[5];

        // drag state
        static int dragAxis = -1;              // 0..2 while dragging a handle
        static Vector3 dragStartPos, dragStartScale, dragAxisDir, dragPlaneU, dragPlaneV;
        static Quaternion dragStartRot;
        static float dragT0, dragAngle0;
        static bool pressOnScene; static NV2 pressAt;

        const uint ColX = 0xFF4D4DF2, ColY = 0xFF55D255, ColZ = 0xFFF2864D, ColHot = 0xFF33E6FF, ColBox = 0xFF33E6FF;

        static void SceneTools(ImGuiIOPtr io)
        {
            var bridge = RenderBridge.Instance;
            if (bridge == null) return;
            if (freeCamera) FlyCamera(io);
            if (GameInput) return;
            var dl = ImGui.GetBackgroundDrawList();
            var mouse = io.MousePos;
            bool overUi = io.WantCaptureMouse && dragAxis < 0;
            if (terrainMode) { TerrainSceneTool(io, dl, overUi); return; }
            if (dragAxis < 0 && !pressOnScene && HostSceneTool != null && HostSceneTool(overUi)) return;
            if (modal)
            {
                StepModal(io, mouse);
                if (Selected) { DrawSelectionMarks(dl, -1); if (modal) DrawReadout(ImGui.GetForegroundDrawList(), mouse); }
                lastHot = -1;
                return;
            }

            int hot = -1;
            if (Selected && Selected.transform)
            {
                handleAlpha = HandleAlphaFor(mouse);
                if (dragAxis >= 0) hot = dragAxis;
                else if (!overUi)
                {
                    if (handleAlpha > 0.35f) hot = HoverAxis(mouse);
                    if (hot < 0 && HoverGround(mouse)) hot = 3;
                }
                DrawSelectionMarks(dl, hot);
                if (handleAlpha > 0.01f && (dragAxis < 0 || dragAxis < 3)) DrawGizmo(dl, hot, handleAlpha);
                if (Handles == HandleStyle.Keys && !overUi) TryStartModal(io, mouse);
            }
            lastHot = hot;
            // press: a handle starts a drag (with Alt, on a copy); empty world starts a click (select on release if it didn't move)
            if (!overUi && ImGui.IsMouseClicked(ImGuiMouseButton.Left) && !modal)
            {
                if (hot >= 0 && Selected) BeginDrag(hot, mouse, io.KeyAlt);
                else if (!io.KeyAlt) { pressOnScene = true; pressAt = mouse; }
            }
            if (dragAxis >= 0 && !modal)
            {
                if (scriptedDrag) { }
                else if (ImGui.IsMouseDown(ImGuiMouseButton.Left)) Drag(mouse);
                else EndDrag();
                if (dragAxis >= 0 && Selected) DrawReadout(ImGui.GetForegroundDrawList(), scriptedDrag && Project(Selected.transform.position, out var sm) ? sm : mouse);
            }
            if (pressOnScene && ImGui.IsMouseReleased(ImGuiMouseButton.Left))
            {
                pressOnScene = false;
                if ((mouse - pressAt).Length() < 5) Select(Pick(mouse));
            }
        }

        // ------------------------------------------------------------------ camera

        static void EnterFreeCamera()
        {
            if (freeCamera) return;
            var bridge = RenderBridge.Instance;
            savedPose = bridge.DebugPose;
            var m = bridge.ScreenWorldToCamera.inverse;
            camPos = bridge.ScreenCameraPosition;
            var fwd = m.MultiplyVector(new Vector3(0, 0, -1)).normalized;
            camYaw = Mathf.Atan2(fwd.x, fwd.z) * Mathf.Rad2Deg;
            camPitch = -Mathf.Asin(Mathf.Clamp(fwd.y, -1f, 1f)) * Mathf.Rad2Deg;
            freeCamera = true;
            ApplyCamera();
        }

        static void LeaveFreeCamera()
        {
            if (!freeCamera) return;
            freeCamera = flying = orbiting = panning = returning = false;
            if (RenderBridge.Instance != null) RenderBridge.Instance.DebugPose = savedPose;
        }

        static void ApplyCamera()
        {
            pose[0] = camPos.x; pose[1] = camPos.y; pose[2] = camPos.z; pose[3] = camYaw; pose[4] = camPitch;
            RenderBridge.Instance.DebugPose = pose;
        }

        static Quaternion CamRotation => Quaternion.Euler(camPitch, camYaw, 0);

        /// <summary>Unity's scene-view controls: right-drag looks and WASD/QE fly while it's held (Shift faster, the wheel
        /// sets the speed); Alt+left-drag orbits the pivot; middle-drag pans; the wheel alone dollies toward the pivot.</summary>
        static void FlyCamera(ImGuiIOPtr io)
        {
            bool overUi = io.WantCaptureMouse && !flying && !orbiting && !panning;
            if (!flying && !orbiting && !panning && !overUi)
            {
                if (modal) { }   // a key-started transform owns both buttons (left keeps, right cancels)
                else if (ImGui.IsMouseClicked(ImGuiMouseButton.Right)) flying = true;
                else if (io.KeyAlt && ImGui.IsMouseClicked(ImGuiMouseButton.Left) && lastHot < 0) orbiting = true;   // Alt on a handle copies
                else if (ImGui.IsMouseClicked(ImGuiMouseButton.Middle)) panning = true;
            }
            if (flying && !InputHub.MouseButtons.Down[1]) flying = false;
            if (orbiting && !InputHub.MouseButtons.Down[0]) orbiting = false;
            if (panning && !InputHub.MouseButtons.Down[2]) panning = false;
            if (orbiting)
            {
                var pivot = camPos + CamRotation * Vector3.forward * orbitDist;
                camYaw += InputHub.MouseDeltaX * 0.25f;
                camPitch = Mathf.Clamp(camPitch + InputHub.MouseDeltaY * 0.25f, -89f, 89f);
                camPos = pivot - CamRotation * Vector3.forward * orbitDist;
                ApplyCamera(); return;
            }
            if (panning)
            {
                float pk = Mathf.Max(0.002f, orbitDist * 0.0016f);
                camPos += CamRotation * new Vector3(-InputHub.MouseDeltaX * pk, InputHub.MouseDeltaY * pk, 0);
                ApplyCamera(); return;
            }
            if (!flying)
            {
                if (InputHub.ScrollY != 0 && !overUi)
                {
                    float step = Mathf.Max(0.25f, orbitDist * 0.15f) * InputHub.ScrollY;
                    camPos += CamRotation * Vector3.forward * step;
                    orbitDist = Mathf.Max(0.5f, orbitDist - step);
                }
                ApplyCamera(); return;
            }
            camYaw += InputHub.MouseDeltaX * 0.15f;
            camPitch = Mathf.Clamp(camPitch + InputHub.MouseDeltaY * 0.15f, -89f, 89f);
            if (InputHub.ScrollY != 0) camSpeed = Mathf.Clamp(camSpeed * (InputHub.ScrollY > 0 ? 1.25f : 0.8f), 1f, 400f);
            var k = InputHub.Keys.Down;
            var rot = CamRotation;
            var move = Vector3.zero;
            if (k[26]) move += Vector3.forward; if (k[22]) move += Vector3.back;    // W S
            if (k[4]) move += Vector3.left; if (k[7]) move += Vector3.right;        // A D
            if (k[20]) move += Vector3.down; if (k[8]) move += Vector3.up;          // Q E
            float speed = camSpeed * (k[225] || k[229] ? 4f : 1f);
            camPos += rot * move * speed * Time.unscaledDeltaTime;
            ApplyCamera();
        }

        static void FrameSelected()
        {
            if (!Selected) return;
            var b = BoundsOf(Selected);
            float r = Mathf.Max(1f, b.extents.magnitude);
            EnterFreeCamera();
            var fwd = CamRotation * Vector3.forward;
            orbitDist = r * 2.2f + 1f;
            camPos = b.center - fwd * orbitDist;
            ApplyCamera();
        }

        /// <summary>Back to Play: start easing the flown camera to the game camera (or let go at once if there is none).</summary>
        static void BeginReturn()
        {
            flying = orbiting = panning = false;
            if (!freeCamera) return;
            returning = true; returnT = 0; returnFrom = camPos; returnYaw0 = camYaw; returnPitch0 = camPitch;
        }

        /// <summary>One step of the ease back (Play): to where the game camera is now, 0.45 s, smoothstep.</summary>
        static void StepReturn()
        {
            var cam = Camera.main;
            if (!returning || cam == null || RenderBridge.Instance == null) { returning = false; LeaveFreeCamera(); return; }
            returnT = Mathf.Min(1f, returnT + Time.unscaledDeltaTime / 0.45f);
            float t = returnT * returnT * (3 - 2 * returnT);
            var fwd = cam.transform.forward;
            float yaw = Mathf.Atan2(fwd.x, fwd.z) * Mathf.Rad2Deg, pitch = -Mathf.Asin(Mathf.Clamp(fwd.y, -1f, 1f)) * Mathf.Rad2Deg;
            camPos = Vector3.Lerp(returnFrom, cam.transform.position, t);
            camYaw = returnYaw0 + Mathf.DeltaAngle(returnYaw0, yaw) * t;
            camPitch = Mathf.Lerp(returnPitch0, pitch, t);
            ApplyCamera();
            if (returnT >= 1f) { returning = false; LeaveFreeCamera(); }
        }

        /// <summary>Moves the editor camera to look at a world point from `distance` metres, keeping its heading (hosts:
        /// "show me" buttons).</summary>
        public static void LookAt(Vector3 target, float distance)
        {
            EnterFreeCamera();
            camPitch = Mathf.Max(camPitch, 30f);
            var fwd = CamRotation * Vector3.forward;
            camPos = target - fwd * distance;
            ApplyCamera();
        }

        // ------------------------------------------------------------------ projection

        static bool Project(Vector3 world, out NV2 screen)
        {
            var b = RenderBridge.Instance;
            var clip = b.ScreenProjection * (b.ScreenWorldToCamera * new UnityEngine.Vector4(world.x, world.y, world.z, 1));
            screen = default;
            if (clip.w <= 1e-4f) return false;
            var io = ImGui.GetIO();
            screen = new NV2((clip.x / clip.w * 0.5f + 0.5f) * io.DisplaySize.X, (0.5f - clip.y / clip.w * 0.5f) * io.DisplaySize.Y);
            return true;
        }

        static Ray MouseRay(NV2 mouse)
        {
            var b = RenderBridge.Instance;
            var io = ImGui.GetIO();
            float x = mouse.X / io.DisplaySize.X * 2 - 1, y = 1 - mouse.Y / io.DisplaySize.Y * 2;
            var inv = (b.ScreenProjection * b.ScreenWorldToCamera).inverse;
            var p = inv * new UnityEngine.Vector4(x, y, 0.5f, 1);
            var world = new Vector3(p.x, p.y, p.z) / p.w;
            var origin = b.ScreenCameraPosition;
            return new Ray(origin, (world - origin).normalized);
        }

        static float HandleSize(Vector3 at) => Vector3.Distance(RenderBridge.Instance.ScreenCameraPosition, at) * 0.14f;

        static Vector3 Axis(int i)
        {
            var t = Selected.transform;
            bool local = localAxes || gizmo == GizmoMode.Scale;
            return i switch { 0 => local ? t.right : Vector3.right, 1 => local ? t.up : Vector3.up, _ => local ? t.forward : Vector3.forward };
        }

        // ------------------------------------------------------------------ drawing

        static void DrawGizmo(ImDrawListPtr dl, int hot, float alpha)
        {
            var o = Selected.transform.position;
            if (!Project(o, out var so)) return;
            float L = HandleSize(o);
            float th = 3f * Scale;
            for (int i = 0; i < 3; i++)
            {
                uint col = AxisColor(i, hot, alpha);
                var a = Axis(i);
                if (gizmo == GizmoMode.Rotate)
                {
                    Ring(o, a, L, out var _);
                    NV2 prev = default; bool havePrev = false;
                    for (int s = 0; s <= 48; s++)
                    {
                        var p = RingPoint(o, a, L, s / 48f * Mathf.PI * 2);
                        if (Project(p, out var sp)) { if (havePrev) dl.AddLine(prev, sp, col, th); prev = sp; havePrev = true; } else havePrev = false;
                    }
                    continue;
                }
                if (!Project(o + a * L, out var se)) continue;
                dl.AddLine(so, se, col, th);
                if (gizmo == GizmoMode.Move)
                {
                    var dir = se - so; float len = dir.Length(); if (len < 1) continue; dir /= len;
                    var perp = new NV2(-dir.Y, dir.X);
                    float h = 14 * Scale, w = 6 * Scale;
                    dl.AddTriangleFilled(se + dir * h, se + perp * w, se - perp * w, col);
                }
                else dl.AddRectFilled(se - new NV2(5, 5) * Scale, se + new NV2(5, 5) * Scale, col);
            }
        }

        static void Ring(Vector3 o, Vector3 axis, float r, out Vector3 u)
        {
            u = Vector3.Cross(axis, Mathf.Abs(axis.y) < 0.9f ? Vector3.up : Vector3.right).normalized;
        }
        static Vector3 RingPoint(Vector3 o, Vector3 axis, float r, float ang)
        {
            Ring(o, axis, r, out var u);
            var v = Vector3.Cross(axis, u);
            return o + (u * Mathf.Cos(ang) + v * Mathf.Sin(ang)) * r;
        }

        static Bounds BoundsOf(GameObject go)
        {
            bool any = false;
            var b = new Bounds(go.transform.position, Vector3.zero);
            foreach (var r in go.GetComponentsInChildren<Renderer>())
            {
                if (!r || !r.enabled || r is ParticleSystemRenderer) continue;
                var rb = PickBounds(r);
                if (rb.extents.sqrMagnitude > 250000f) continue;   // sky domes, fog volumes
                if (!any) { b = rb; any = true; } else b.Encapsulate(rb);
            }
            return b;
        }

        // ------------------------------------------------------------------ handles

        static int HoverAxis(NV2 mouse)
        {
            var o = Selected.transform.position;
            if (!Project(o, out var so)) return -1;
            float L = HandleSize(o), best = 9 * Scale;
            int hit = -1;
            for (int i = 0; i < 3; i++)
            {
                var a = Axis(i);
                if (gizmo == GizmoMode.Rotate)
                {
                    NV2 prev = default; bool hp = false;
                    for (int s = 0; s <= 48; s++)
                    {
                        if (!Project(RingPoint(o, a, L, s / 48f * Mathf.PI * 2), out var sp)) { hp = false; continue; }
                        if (hp) { float d = SegDist(mouse, prev, sp); if (d < best) { best = d; hit = i; } }
                        prev = sp; hp = true;
                    }
                }
                else if (Project(o + a * L, out var se)) { float d = SegDist(mouse, so, se); if (d < best) { best = d; hit = i; } }
            }
            return hit;
        }

        static float SegDist(NV2 p, NV2 a, NV2 b)
        {
            var ab = b - a; float l2 = ab.LengthSquared();
            float t = l2 > 0 ? Math.Clamp(NV2.Dot(p - a, ab) / l2, 0, 1) : 0;
            return (p - (a + ab * t)).Length();
        }

        /// <summary>Where along the line (o, dir) the mouse ray passes closest.</summary>
        static float AxisParam(Vector3 o, Vector3 dir, Ray ray)
        {
            var w = o - ray.origin;
            float b = Vector3.Dot(dir, ray.direction);
            float den = 1 - b * b;
            if (den < 1e-5f) return 0;
            return (b * Vector3.Dot(ray.direction, w) - Vector3.Dot(dir, w)) / den;
        }

        static bool PlaneAngle(Ray ray, out float angle)
        {
            angle = 0;
            var o = dragStartPos;
            float den = Vector3.Dot(ray.direction, dragAxisDir);
            if (Mathf.Abs(den) < 1e-5f) return false;
            float t = Vector3.Dot(o - ray.origin, dragAxisDir) / den;
            var p = ray.origin + ray.direction * t - o;
            angle = Mathf.Atan2(Vector3.Dot(p, dragPlaneV), Vector3.Dot(p, dragPlaneU)) * Mathf.Rad2Deg;
            return true;
        }

        static void BeginDrag(int axis, NV2 mouse, bool copy = false)
        {
            copiedOnDrag = false;
            if (copy)
            {
                // Alt-drag: the copy moves, the original stays
                var dup = Structure.Duplicate(Selected);
                if (dup) { Select(dup); copiedOnDrag = true; }
            }
            var t = Selected.transform;
            dragAxis = axis;
            dragOp = axis == 3 ? GizmoMode.Move : gizmo == GizmoMode.Select ? GizmoMode.Move : gizmo;
            dragStartMatrix = t.localToWorldMatrix;
            dragAxisDir = axis < 3 ? Axis(axis) : Vector3.up;
            if (axis == 3 && GroundHit(MouseRay(mouse), t.position.y, out var gh)) groundOffset = gh - t.position; else groundOffset = Vector3.zero;
            dragStartPos = t.position; dragStartRot = t.rotation; dragStartScale = t.localScale;
            startLocalPos = t.localPosition; startLocalRot = t.localRotation;
            var ray = MouseRay(mouse);
            dragT0 = AxisParam(dragStartPos, dragAxisDir, ray);
            Ring(dragStartPos, dragAxisDir, 1, out dragPlaneU);
            dragPlaneV = Vector3.Cross(dragAxisDir, dragPlaneU);
            PlaneAngle(ray, out dragAngle0);
        }
        static Vector3 startLocalPos; static Quaternion startLocalRot;

        static void Drag(NV2 mouse)
        {
            var t = Selected.transform;
            var ray = MouseRay(mouse);
            if (dragAxis == 3)
            {
                // along the ground: the pivot follows the mouse on the level it started at
                if (GroundHit(ray, dragStartPos.y, out var hit))
                {
                    var p = hit - groundOffset;
                    if (ImGui.GetIO().KeyCtrl) { p.x = Mathf.Round(p.x * 4) / 4; p.z = Mathf.Round(p.z * 4) / 4; }
                    t.position = new Vector3(p.x, dragStartPos.y, p.z);
                }
                return;
            }
            switch (dragOp)
            {
                case GizmoMode.Move:
                {
                    float d = AxisParam(dragStartPos, dragAxisDir, ray) - dragT0;
                    if (ImGui.GetIO().KeyCtrl) d = Mathf.Round(d * 4) / 4;
                    t.position = dragStartPos + dragAxisDir * d;
                    break;
                }
                case GizmoMode.Rotate:
                    if (PlaneAngle(ray, out var a))
                    {
                        float delta = Mathf.DeltaAngle(dragAngle0, a);
                        if (ImGui.GetIO().KeyCtrl) delta = Mathf.Round(delta / 15) * 15;
                        t.rotation = Quaternion.AngleAxis(delta, dragAxisDir) * dragStartRot;
                    }
                    break;
                case GizmoMode.Scale:
                {
                    float L = HandleSize(dragStartPos);
                    float d = AxisParam(dragStartPos, dragAxisDir, ray);
                    float f = Mathf.Max(0.01f, 1 + (d - dragT0) / Mathf.Max(0.01f, L));
                    var s = dragStartScale;
                    if (dragAxis == 0) s.x *= f; else if (dragAxis == 1) s.y *= f; else s.z *= f;
                    t.localScale = s;
                    break;
                }
            }
        }

        static void EndDrag()
        {
            var t = Selected ? Selected.transform : null;
            scriptedDrag = false;
            if (t != null)
                switch (dragOp)
                {
                    case GizmoMode.Move: EditCommands.Record(t, "m_LocalPosition", startLocalPos, t.localPosition); break;
                    case GizmoMode.Rotate: EditCommands.Record(t, "m_LocalRotation", startLocalRot, t.localRotation); break;
                    case GizmoMode.Scale: EditCommands.Record(t, "m_LocalScale", dragStartScale, t.localScale); break;
                }
            dragAxis = -1;
        }

        // ------------------------------------------------------------------ picking

        /// <summary>The object whose mesh the mouse ray hits first (bounds, then triangles).</summary>
        static GameObject Pick(NV2 mouse) => Pick(MouseRay(mouse));

        static GameObject Pick(Ray ray)
        {
            float best = float.MaxValue;
            GameObject hit = null;
            var list = RenderWorld.Renderers;
            for (int i = 0; i < list.Count; i++)
            {
                var r = list[i];
                if (!r || !r.enabled || !r.gameObject.activeInHierarchy) continue;
                if (r is ParticleSystemRenderer || r is LineRenderer || (r.gameObject.hideFlags & HideFlags.HideInHierarchy) != 0) continue;
                var pb = PickBounds(r);
                if (pb.extents.sqrMagnitude > 250000f) continue;
                if (!pb.IntersectRay(ray, out float bd) || bd > best) continue;
                float d = bd;
                if (r is MeshRenderer && r.GetComponent<MeshFilter>() is MeshFilter mf && mf.sharedMesh is Mesh m && m.vertexCount > 0)
                {
                    if (!RayMesh(ray, m, r.transform.localToWorldMatrix, out d)) continue;
                }
                if (d < best) { best = d; hit = r.gameObject; }
            }
            if (!pickQuiet) Log.Info(hit != null ? $"editor: picked '{PathOf(hit.transform)}' at {best:0.0} m" : "editor: picked nothing");
            return hit;
        }
        static bool pickQuiet;

        /// <summary>What a mesh belongs to, as you'd name it: the nearest object up the hierarchy (itself first) with a game
        /// script on it, else the mesh's own object.</summary>
        static GameObject OwnerOf(GameObject go)
        {
            if (!go) return null;
            for (var t = go.transform; t != null; t = t.parent)
            {
                t.gameObject.GetComponents(ownerScratch);
                for (int i = 0; i < ownerScratch.Count; i++)
                    if (ownerScratch[i] is MonoBehaviour mb && mb.GetType().Assembly != typeof(UnityEngine.Object).Assembly) { ownerScratch.Clear(); return t.gameObject; }
            }
            ownerScratch.Clear();
            return go;
        }
        static readonly System.Collections.Generic.List<Component> ownerScratch = new System.Collections.Generic.List<Component>();

        /// <summary>A renderer's bounds for picking and the selection box: skinned meshes use their mesh's bounds around
        /// the renderer (their culling bounds are padded).</summary>
        static Bounds PickBounds(Renderer r)
        {
            if (r is SkinnedMeshRenderer smr && smr.sharedMesh is Mesh m) return Renderer.TransformBounds(m.bounds, smr.transform.localToWorldMatrix);
            return r.bounds;
        }

        static bool RayMesh(Ray worldRay, Mesh m, Matrix4x4 l2w, out float dist)
        {
            dist = float.MaxValue;
            var w2l = l2w.inverse;
            var o = w2l.MultiplyPoint3x4(worldRay.origin);
            var dv = w2l.MultiplyVector(worldRay.direction);
            var pos = m.Positions;
            var idx = m.Indices;
            bool any = false;
            float bestT = float.MaxValue;
            for (int s = 0; s < m.subMeshCount; s++)
            {
                var sm = m.GetSubMesh(s);
                if (sm.topology != MeshTopology.Triangles) continue;
                int end = Math.Min(idx.Length, sm.indexStart + sm.indexCount) - 2;
                for (int i = sm.indexStart; i < end; i += 3)
                {
                    int a = idx[i] + sm.baseVertex, b = idx[i + 1] + sm.baseVertex, c = idx[i + 2] + sm.baseVertex;
                    if ((uint)a >= pos.Length || (uint)b >= pos.Length || (uint)c >= pos.Length) continue;
                    if (RayTri(o, dv, pos[a], pos[b], pos[c], out float t) && t < bestT) { bestT = t; any = true; }
                }
            }
            if (!any) return false;
            dist = Vector3.Distance(worldRay.origin, l2w.MultiplyPoint3x4(o + dv * bestT));
            return true;
        }

        static bool RayTri(Vector3 o, Vector3 d, Vector3 a, Vector3 b, Vector3 c, out float t)
        {
            t = 0;
            var e1 = b - a; var e2 = c - a;
            var p = Vector3.Cross(d, e2);
            float det = Vector3.Dot(e1, p);
            if (Mathf.Abs(det) < 1e-9f) return false;
            float inv = 1f / det;
            var s = o - a;
            float u = Vector3.Dot(s, p) * inv; if (u < 0 || u > 1) return false;
            var q = Vector3.Cross(s, e1);
            float v = Vector3.Dot(d, q) * inv; if (v < 0 || u + v > 1) return false;
            t = Vector3.Dot(e2, q) * inv;
            return t > 0;
        }
    }
}
