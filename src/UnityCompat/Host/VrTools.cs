using System;
using Kettle.Compat.Editing;
using Kettle.Input;
using Kettle.Render.Xr;
using UnityEngine;
using Kettle.World;

namespace Kettle.Compat
{
    /// <summary>
    /// VR hands for the world and the terrain (M10 controllers, docs/TerrainEditor.md T6):
    /// - squeeze one hand and pull to move the world; squeeze both to move, turn and scale it (a tabletop for big strokes,
    ///   life size to stand in it). The first grab frees the rig from the game camera; left primary + both squeezes resets.
    /// - left primary (X) toggles sculpting (or start with <c>--vr-sculpt</c>). Right trigger sculpts where the right
    ///   controller points, its travel the pressure; with the controller at the ground it sculpts right under it
    ///   (direct). Right stick: up/down the radius, a left/right flick the tool. Haptics while the brush touches.
    /// A ray and the brush ring are drawn with LineRenderers so both eyes see them.
    /// </summary>
    public static class VrTools
    {
        static XrSystem xr;
        public static bool Sculpting;
        static bool grabbing, twoHand, stickFlicked;
        static Vector3 grabWorld;                 // world point held by a one-hand grab
        static float startScale, startDist, startYaw;
        static Vector3 startMidWorld;
        static LineRenderer ray, ring;
        static readonly Vector3[] ringPts = new Vector3[48];
        static readonly Vector3[] rayPts = new Vector3[2];
        static Terrain lastTerrain;
        static readonly bool debug = Environment.GetEnvironmentVariable("KETTLE_VR_DEBUG") == "1";

        public static void Install(EngineOptions o)
        {
            xr = HostSystems.Gpu?.Xr;
            if (xr == null) return;
            Sculpting = o != null && o.Extra.ContainsKey("vr-sculpt");
            HostSystems.AfterFrame += Tick;
            VrPanel.Install();
            Log.Info($"VR tools: squeeze to grab the world, X toggles sculpting{(Sculpting ? " (on)" : "")}");
        }

        static Vector3 V(System.Numerics.Vector3 v) => new Vector3(v.X, v.Y, v.Z);
        static Quaternion Q(System.Numerics.Quaternion q) => new Quaternion(q.X, q.Y, q.Z, q.W);
        /// <summary>True while an XR session runs (the editor then draws onto a <see cref="VrScreen"/>).</summary>
        public static bool Running => xr != null && xr.Running;
        /// <summary>Set by the editor: what the wrist panel's Editor button does.</summary>
        public static Action ToggleEditor;
        /// <summary>Set by the editor: the right trigger pressed on the world (not on a panel) while sculpting is off.</summary>
        public static Action<Ray> WorldClick;

        /// <summary>Lines traced in the air (docs/TerrainEditor.md, VR): the host offers its kinds (ids and labels); the wrist
        /// panel picks one (null = sculpting); the right trigger then traces it over the ground, and on release the host gets
        /// the kind and the points (world, on the ground).</summary>
        public static string[] LineKinds, LineLabels;
        public static string LineKind;
        public static Action<string, System.Collections.Generic.List<Vector3>> LineTraced;
        /// <summary>Things placed with a click (structures, stamps): the host's kinds; the wrist panel picks one (null =
        /// off); each right-trigger press drops it where the ray meets the ground, facing away from the viewer.</summary>
        public static string[] PlaceKinds, PlaceLabels;
        public static string PlaceKind;
        public static Action<string, Vector3, float> Placed;
        static bool placeHeld;
        static readonly System.Collections.Generic.List<Vector3> traced = new System.Collections.Generic.List<Vector3>();
        static readonly Vector3[] tracedShow = new Vector3[512];
        static LineRenderer traceLine;
        /// <summary>The head in the rig's space (tracking space, Unity axes).</summary>
        public static bool HeadLocal(out Vector3 position, out Quaternion rotation)
        {
            position = default; rotation = Quaternion.identity;
            if (xr == null) return false;
            var p = XrMath.ToUnity(xr.Head.Position); var q = XrMath.ToUnity(xr.Head.Orientation);
            position = new Vector3(p.X, p.Y, p.Z); rotation = new Quaternion(q.X, q.Y, q.Z, q.W);
            return true;
        }
        static bool rightWasDown;
        static bool AnyScreen() { foreach (var s in VrScreen.All) if (s.Visible) return true; return false; }

        static Matrix4x4 Rig => Matrix4x4.TRS(RenderBridge.XrRigPosition, RenderBridge.XrRigRotation, Vector3.one * RenderBridge.XrRigScale);

        static void Tick()
        {
            var input = xr.Input;
            if (input == null || !xr.Running) { Hide(); HideHands(); return; }
            ref var L = ref input.Hands[XrInput.Left];
            ref var R = ref input.Hands[XrInput.Right];
            DrawHands(input);
            if (L.PrimaryPressed && !(L.Squeeze > 0.6f && R.Squeeze > 0.6f)) { Sculpting = !Sculpting; Log.Info("VR tools: sculpting " + (Sculpting ? "on" : "off")); }
            Grab(ref L, ref R);
            if (debug && (Time.frameCount % 30) == 0)
            {
                var head = Rig.MultiplyPoint3x4(new Vector3(xr.Head.Position.X, xr.Head.Position.Y, -xr.Head.Position.Z));
                var t = Terrain.activeTerrain;
                Log.Info($"VR debug f{Time.frameCount}: rig {RenderBridge.XrRigPosition} scale {RenderBridge.XrRigScale:0.00} free {RenderBridge.XrRigFree}, head {head} ground {(t ? t.SampleHeight(head) + t.GetPosition().y : 0):0.0}, R trig {R.Trigger:0.00} sq {R.Squeeze:0.00} aim {R.AimPosition} L sq {L.Squeeze:0.00}");
            }
            // the wrist panel over the left hand; the right ray points at it before it sculpts
            var rig = Rig;
            var hu = XrMath.ToUnity(xr.Head.Position);
            var headWorld = rig.MultiplyPoint3x4(new Vector3(hu.X, hu.Y, hu.Z));
            // the tool wheel on the left stick (sculpting only); the wrist panel steps aside while it's open
            bool wheel = Sculpting && L.GripValid && VrToolWheel.Update(ref L, input, rig.MultiplyPoint3x4(V(L.GripPosition)), headWorld, RenderBridge.XrRigScale);
            VrPanel.Place(L.GripValid && !wheel ? rig.MultiplyPoint3x4(V(L.GripPosition)) : (Vector3?)null, headWorld, RenderBridge.XrRigScale);
            foreach (var sc in VrScreen.All) { sc.Follow(rig, RenderBridge.XrRigScale); sc.PointerOn = sc.PointerDown = false; sc.Scroll = 0; }
            bool rightDown = R.Trigger > 0.5f, rightPressed = rightDown && !rightWasDown;
            rightWasDown = rightDown;
            if (R.AimValid)
            {
                var origin = rig.MultiplyPoint3x4(V(R.AimPosition));
                var dir = rig.MultiplyVector(Q(R.AimRotation) * Vector3.forward).normalized;
                var aim = new Ray(origin, dir);
                Kettle.Compat.Editing.EditContext.SetPointer(aim, "vr");   // "this" and "over there" follow the right hand
                if (VrPanel.Point(aim, rightDown, out float pd))
                {
                    TerrainEdits.Instance?.Brush.End();
                    ShowRay(origin, origin + dir * pd, new Color(0.55f, 0.8f, 1f), RenderBridge.XrRigScale);
                    if (ring) ring.gameObject.SetActive(false);
                    return;
                }
                // floating screens (the editor): the nearest one the ray meets takes it
                VrScreen near = null; float nd = float.MaxValue, nx = 0, ny = 0;
                foreach (var sc in VrScreen.All)
                    if (sc.Hit(aim, out float d, out float x, out float y) && d < nd) { near = sc; nd = d; nx = x; ny = y; }
                if (near != null) { near.PointerOn = true; near.PointerDown = rightDown; near.PointerX = nx; near.PointerY = ny; }
                if (near != null && !near.PassThrough)
                {
                    near.Scroll = Math.Abs(R.Stick.Y) > 0.2f ? R.Stick.Y * 0.25f : 0;
                    TerrainEdits.Instance?.Brush.End();
                    ShowRay(origin, origin + dir * nd, new Color(0.55f, 0.8f, 1f), RenderBridge.XrRigScale);
                    if (ring) ring.gameObject.SetActive(false);
                    return;
                }
                if (!Sculpting && WorldClick != null && AnyScreen())
                {
                    // the editor is up: the ray picks objects in the world
                    TerrainEdits.Instance?.Brush.End(); Hide();
                    ShowRay(origin, origin + dir * (25f * RenderBridge.XrRigScale), new Color(1f, 1f, 1f, 0.8f), RenderBridge.XrRigScale);
                    if (rightPressed) WorldClick(aim);
                    return;
                }
            }
            if (Sculpting && PlaceKind != null) { TerrainEdits.Instance?.Brush.End(); EndTrace(); Place(input, ref R); }
            else if (Sculpting && LineKind != null) { TerrainEdits.Instance?.Brush.End(); Trace(input, ref R); }
            else if (Sculpting) { EndTrace(); Sculpt(input, ref R); }
            else { TerrainEdits.Instance?.Brush.End(); EndTrace(); Hide(); }
        }

        // ------------------------------------------------------------------ the world in your hands

        static void Grab(ref XrHand l, ref XrHand r)
        {
            bool lg = l.GripValid && l.Squeeze > 0.6f, rg = r.GripValid && r.Squeeze > 0.6f;
            if (!lg && !rg) { grabbing = twoHand = false; return; }
            if (!RenderBridge.XrRigFree) RenderBridge.XrRigFree = true;   // from now on the hands place the world
            if (lg && rg && l.Primary) { RenderBridge.XrRigFree = false; RenderBridge.XrRigScale = 1f; grabbing = false; return; }   // reset
            var lp = V(l.GripPosition); var rp = V(r.GripPosition);
            if (lg && rg)
            {
                var d = rp - lp;
                float dist = Math.Max(0.05f, new Vector2(d.x, d.z).magnitude);
                float yaw = Mathf.Atan2(d.x, d.z) * Mathf.Rad2Deg;
                var mid = (lp + rp) * 0.5f;
                if (!twoHand)
                {
                    twoHand = grabbing = true;
                    startScale = RenderBridge.XrRigScale; startDist = dist; startYaw = yaw;
                    startMidWorld = Rig.MultiplyPoint3x4(mid);
                    startRigYaw = RenderBridge.XrRigRotation.eulerAngles.y;
                }
                // hands apart = the world grows (the rig shrinks); turning the hands turns the world with them
                RenderBridge.XrRigScale = Mathf.Clamp(startScale * startDist / dist, 0.05f, 2000f);
                RenderBridge.XrRigRotation = Quaternion.Euler(0, startRigYaw - (yaw - startYaw), 0);
                // keep the world point that was between the hands between them
                var rot = RenderBridge.XrRigRotation; float s = RenderBridge.XrRigScale;
                RenderBridge.XrRigPosition = startMidWorld - rot * (mid * s);
                return;
            }
            twoHand = false;
            var hp = lg ? lp : rp;
            if (!grabbing) { grabbing = true; grabWorld = Rig.MultiplyPoint3x4(hp); return; }
            // the held world point stays in the hand
            RenderBridge.XrRigPosition += grabWorld - Rig.MultiplyPoint3x4(hp);
        }
        static float startRigYaw;
        static float lastGripY, smoothVy;
        static bool pushPull;
        static TerrainTool? lastPush;
        static TerrainTool toolBefore;

        // ------------------------------------------------------------------ sculpting

        static void Sculpt(XrInput input, ref XrHand r)
        {
            var edits = TerrainEdits.Instance;
            if (edits == null || !r.AimValid) { Hide(); return; }
            var b = edits.Brush;
            float dt = Math.Max(1e-4f, Time.unscaledDeltaTime), scale = RenderBridge.XrRigScale;
            // stick: radius up/down, a flick left/right cycles the tool
            if (Math.Abs(r.Stick.Y) > 0.2f) b.Radius = Mathf.Clamp(b.Radius * (1f + r.Stick.Y * 1.5f * dt), 0.5f, 400f);
            if (Math.Abs(r.Stick.X) > 0.7f) { if (!stickFlicked) { stickFlicked = true; int ti = Array.IndexOf(TerrainBrush.Tools, b.Tool), tn = TerrainBrush.Tools.Length; b.Tool = TerrainBrush.Tools[((ti < 0 ? 0 : ti) + (r.Stick.X > 0 ? 1 : tn - 1)) % tn]; Log.Info("VR tools: " + b.Tool); } }
            else if (Math.Abs(r.Stick.X) < 0.3f) stickFlicked = false;

            var rig = Rig;
            var origin = rig.MultiplyPoint3x4(V(r.AimPosition));
            var dir = rig.MultiplyVector(Q(r.AimRotation) * Vector3.forward).normalized;
            var grip = rig.MultiplyPoint3x4(V(r.GripPosition));
            // direct: the controller at or under the ground sculpts right below it
            bool hit = false; Terrain t = null; Vector3 point = default;
            if (TerrainBrush.Hit(new Ray(grip + Vector3.up * 1000f, Vector3.down), out var tDown, out var below, 2000f) && grip.y - below.y < 0.12f * scale)
            { hit = true; t = tDown; point = below; }
            else hit = b.Aim(new Ray(origin, dir), out t, out point, 3000f * Math.Max(1f, scale));
            if (hit) TerrainOverlay.Focus = point;

            float pressure = r.Trigger;
            // direct contact with Raise or Lower picked: push the controller into the ground to lower it, pull it up to
            // raise it (docs/TerrainEditor.md); the vertical speed adds to the trigger's pressure
            bool direct = hit && t == tDown && point == below;
            float vy = (grip.y - lastGripY) / dt / Math.Max(1e-3f, scale);
            lastGripY = grip.y;
            smoothVy = Mathf.Lerp(smoothVy, vy, Math.Min(1f, dt * 12f));
            if (direct && (b.Tool == TerrainTool.Raise || b.Tool == TerrainTool.Lower || pushPull) && Math.Abs(smoothVy) > 0.08f)
            {
                if (!pushPull) { pushPull = true; toolBefore = b.Tool; }
                var want = smoothVy < 0 ? TerrainTool.Lower : TerrainTool.Raise;
                if (b.Tool != want) { if (b.Stroking) b.End(); b.Tool = want; if (want != lastPush) { lastPush = want; Log.Info($"VR tools: {(want == TerrainTool.Lower ? "pushing into" : "pulling up")} the ground ({want})"); } }
                pressure = Math.Max(pressure, Mathf.Clamp01(Math.Abs(smoothVy) / 0.6f));
            }
            else if (pushPull && !direct) { if (b.Stroking) b.End(); b.Tool = toolBefore; pushPull = false; }
            if (hit && pressure > 0.05f)
            {
                if (!b.Stroking || t != lastTerrain) b.Begin(t, point, pressure); else b.Move(t, point, pressure, dt);
                lastTerrain = t;
                input.Haptic(XrInput.Right, 0.15f + 0.5f * pressure, 0.025f);
            }
            else if (b.Stroking && pressure <= 0.02f) b.End();

            Show(origin, hit ? point : origin + dir * 30f * scale, hit, point, b, scale);
        }

        // ------------------------------------------------------------------ tracing lines

        /// <summary>The right trigger held traces a line over the ground: under the controller when the world is a tabletop
        /// (rig scaled up), else where its ray meets the ground; a point every few metres, a tick on each.</summary>
        static void Trace(XrInput input, ref XrHand r)
        {
            if (!r.AimValid) return;
            float scale = RenderBridge.XrRigScale;
            var rig = Rig;
            var origin = rig.MultiplyPoint3x4(V(r.AimPosition));
            var dir = rig.MultiplyVector(Q(r.AimRotation) * Vector3.forward).normalized;
            var grip = rig.MultiplyPoint3x4(V(r.GripPosition));
            bool hit = scale > 4f
                ? TerrainBrush.Hit(new Ray(grip + Vector3.up * 2000f, Vector3.down), out _, out var point, 4000f)
                : TerrainBrush.Hit(new Ray(origin, dir), out _, out point, 3000f * Math.Max(1f, scale));
            var col = new Color(1f, 0.75f, 0.35f);
            ShowRay(scale > 4f ? grip : origin, hit ? point : origin + dir * 30f * scale, col, scale);
            if (ring) ring.gameObject.SetActive(false);
            if (r.Trigger > 0.5f && hit)
            {
                float spacing = Math.Max(3f, 0.02f * scale);
                if (traced.Count == 0 || (point - traced[traced.Count - 1]).magnitude >= spacing)
                {
                    if (traced.Count < tracedShow.Length) { traced.Add(point); input.Haptic(XrInput.Right, 0.35f, 0.02f); }
                }
            }
            else if (r.Trigger < 0.2f) EndTrace();
            ShowTrace(col, scale, hit && r.Trigger > 0.5f ? point : (Vector3?)null);
        }

        /// <summary>Place mode: the ray shows where the kind would go; a trigger press drops it there (one per press).</summary>
        static void Place(XrInput input, ref XrHand r)
        {
            if (!r.AimValid) return;
            float scale = RenderBridge.XrRigScale;
            var rig = Rig;
            var origin = rig.MultiplyPoint3x4(V(r.AimPosition));
            var dir = rig.MultiplyVector(Q(r.AimRotation) * Vector3.forward).normalized;
            bool hit = TerrainBrush.Hit(new Ray(origin, dir), out _, out var point, 3000f * Math.Max(1f, scale));
            var col = new Color(0.55f, 0.85f, 1f);
            ShowRay(origin, hit ? point : origin + dir * 30f * scale, col, scale);
            if (ring) ring.gameObject.SetActive(false);
            if (r.Trigger > 0.6f && !placeHeld)
            {
                placeHeld = true;
                if (hit)
                {
                    float yaw = Mathf.Atan2(dir.x, dir.z) * Mathf.Rad2Deg;
                    input.Haptic(XrInput.Right, 0.6f, 0.05f);
                    Log.Info($"VR tools: placed a {PlaceKind} at {point.x:0.#}, {point.z:0.#}");
                    try { Placed?.Invoke(PlaceKind, point, yaw); } catch (Exception e) { Log.Exception(e, "VR place"); }
                }
            }
            else if (r.Trigger < 0.2f) placeHeld = false;
        }

        static void EndTrace()
        {
            if (traced.Count >= 2 && LineKind != null)
            {
                var pts = Simplify(traced, 1.5f);
                Log.Info($"VR tools: traced a {LineKind} ({traced.Count} points, {pts.Count} kept)");
                try { LineTraced?.Invoke(LineKind, pts); } catch (Exception e) { Log.Exception(e, "VR line"); }
            }
            traced.Clear();
            if (traceLine) traceLine.gameObject.SetActive(false);
        }

        static void ShowTrace(Color col, float scale, Vector3? head)
        {
            int n = traced.Count + (head.HasValue ? 1 : 0);
            if (n < 2) { if (traceLine) traceLine.gameObject.SetActive(false); return; }
            traceLine ??= Line("VR Trace", false);
            traceLine.gameObject.SetActive(true);
            for (int i = 0; i < traced.Count; i++) tracedShow[i] = traced[i] + Vector3.up * 0.6f;
            if (head.HasValue) tracedShow[traced.Count] = head.Value + Vector3.up * 0.6f;
            traceLine.positionCount = n; traceLine.SetPositions(tracedShow);
            traceLine.startWidth = traceLine.endWidth = Math.Max(0.4f, 0.006f * scale);
            traceLine.startColor = traceLine.endColor = col;
        }

        /// <summary>Douglas–Peucker over x, z: drops points within `tolerance` metres of the line through their neighbours.</summary>
        static System.Collections.Generic.List<Vector3> Simplify(System.Collections.Generic.List<Vector3> pts, float tolerance)
        {
            var keep = new bool[pts.Count];
            keep[0] = keep[pts.Count - 1] = true;
            void Run(int a, int b)
            {
                if (b - a < 2) return;
                float best = 0; int at = -1;
                var p = new Vector2(pts[a].x, pts[a].z); var q = new Vector2(pts[b].x, pts[b].z); var d = q - p; float l2 = Math.Max(1e-6f, d.sqrMagnitude);
                for (int i = a + 1; i < b; i++)
                {
                    var x = new Vector2(pts[i].x, pts[i].z);
                    float t = Mathf.Clamp01(Vector2.Dot(x - p, d) / l2);
                    float dist = (p + d * t - x).magnitude;
                    if (dist > best) { best = dist; at = i; }
                }
                if (best > tolerance) { keep[at] = true; Run(a, at); Run(at, b); }
            }
            Run(0, pts.Count - 1);
            var o = new System.Collections.Generic.List<Vector3>();
            for (int i = 0; i < pts.Count; i++) if (keep[i]) o.Add(pts[i]);
            return o;
        }

        // ------------------------------------------------------------------ visuals

        static LineRenderer Line(string name, bool loop)
        {
            var go = new GameObject(name) { hideFlags = HideFlags.HideAndDontSave };
            UnityEngine.Object.DontDestroyOnLoad(go);
            var lr = go.AddComponent<LineRenderer>();
            lr.useWorldSpace = true; lr.loop = loop;
            lr.sharedMaterial = new Material(Shader.Find("Sprites/Default")) { name = name };
            return lr;
        }

        static void Show(Vector3 from, Vector3 to, bool hit, Vector3 point, TerrainBrush b, float scale)
        {
            ring ??= Line("VR Brush", true);
            var col = TerrainBrush.ColorOf(b.Tool);
            ShowRay(from, to, col, scale);
            ring.gameObject.SetActive(hit);
            if (!hit) return;
            var t = lastTerrain ? lastTerrain : Terrain.activeTerrain;
            for (int i = 0; i < ringPts.Length; i++)
            {
                float a = i * Mathf.PI * 2 / ringPts.Length;
                var p = point + new Vector3(Mathf.Cos(a) * b.Radius, 0, Mathf.Sin(a) * b.Radius);
                p.y = (t ? t.SampleHeight(p) + t.GetPosition().y : point.y) + 0.2f;
                ringPts[i] = p;
            }
            ring.positionCount = ringPts.Length; ring.SetPositions(ringPts);
            ring.startWidth = ring.endWidth = Math.Max(0.15f, b.Radius * 0.02f);
            ring.startColor = ring.endColor = col;
        }

        static void ShowRay(Vector3 from, Vector3 to, Color col, float scale)
        {
            ray ??= Line("VR Pointer", false);
            ray.gameObject.SetActive(true);
            rayPts[0] = from; rayPts[1] = to;
            ray.positionCount = 2; ray.SetPositions(rayPts);
            ray.startWidth = 0.004f * scale; ray.endWidth = 0.012f * scale;
            ray.startColor = new Color(col.r, col.g, col.b, 0.9f); ray.endColor = new Color(col.r, col.g, col.b, 0.5f);
        }

        // ------------------------------------------------------------------ tracked hands (XR_EXT_hand_tracking)

        // each finger a line from the wrist through its joints to the tip
        static readonly XrHandJoint[][] fingers =
        {
            new[] { XrHandJoint.Wrist, XrHandJoint.ThumbMetacarpal, XrHandJoint.ThumbProximal, XrHandJoint.ThumbDistal, XrHandJoint.ThumbTip },
            new[] { XrHandJoint.Wrist, XrHandJoint.IndexMetacarpal, XrHandJoint.IndexProximal, XrHandJoint.IndexIntermediate, XrHandJoint.IndexDistal, XrHandJoint.IndexTip },
            new[] { XrHandJoint.Wrist, XrHandJoint.MiddleMetacarpal, XrHandJoint.MiddleProximal, XrHandJoint.MiddleIntermediate, XrHandJoint.MiddleDistal, XrHandJoint.MiddleTip },
            new[] { XrHandJoint.Wrist, XrHandJoint.RingMetacarpal, XrHandJoint.RingProximal, XrHandJoint.RingIntermediate, XrHandJoint.RingDistal, XrHandJoint.RingTip },
            new[] { XrHandJoint.Wrist, XrHandJoint.LittleMetacarpal, XrHandJoint.LittleProximal, XrHandJoint.LittleIntermediate, XrHandJoint.LittleDistal, XrHandJoint.LittleTip },
            new[] { XrHandJoint.IndexProximal, XrHandJoint.MiddleProximal, XrHandJoint.RingProximal, XrHandJoint.LittleProximal },   // the knuckles
        };
        static LineRenderer[,] bones;
        static Vector3[][] bonePts;
        static readonly int[] boneLook = { -1, -1 };     // the colour state last set per hand (the setters allocate: set on change only)
        static readonly float[] boneScale = { -1, -1 };
        static readonly Color[] boneColors = { new Color(0.92f, 0.9f, 0.86f, 0.95f), new Color(1f, 0.85f, 0.35f, 0.95f), new Color(1f, 0.55f, 0.3f, 0.95f) };

        static void DrawHands(XrInput input)
        {
            if (!input.HandTracking) return;
            if (bones == null)
            {
                bones = new LineRenderer[2, fingers.Length];
                bonePts = new Vector3[fingers.Length][];
                for (int f = 0; f < fingers.Length; f++) bonePts[f] = new Vector3[fingers[f].Length];
                for (int h = 0; h < 2; h++)
                    for (int f = 0; f < fingers.Length; f++)
                    {
                        var lr = Line(h == 0 ? "VR Left Hand" : "VR Right Hand", false);
                        lr.positionCount = fingers[f].Length;
                        bones[h, f] = lr;
                    }
            }
            var rig = Rig; float scale = RenderBridge.XrRigScale;
            for (int h = 0; h < 2; h++)
            {
                ref var hand = ref input.Hands[h];
                // a pinch lights the hand up (it is the trigger), a fist warms it (the squeeze)
                int look = hand.Squeeze > 0.6f ? 2 : hand.Trigger > 0.05f ? 1 : 0;
                bool restyle = hand.Tracked && (look != boneLook[h] || Math.Abs(scale - boneScale[h]) > 0.1f * scale);   // width: within 10%
                if (restyle) { boneLook[h] = look; boneScale[h] = scale; }
                var j = input.Joints[h];
                for (int f = 0; f < fingers.Length; f++)
                {
                    var lr = bones[h, f];
                    if (!hand.Tracked) { if (lr.gameObject.activeSelf) lr.gameObject.SetActive(false); continue; }
                    if (!lr.gameObject.activeSelf) lr.gameObject.SetActive(true);
                    var idx = fingers[f]; var pts = bonePts[f];
                    for (int i = 0; i < idx.Length; i++) pts[i] = rig.MultiplyPoint3x4(V(j.Position[(int)idx[i]]));
                    lr.SetPositions(pts);
                    if (restyle) { lr.startWidth = 0.012f * scale; lr.endWidth = 0.008f * scale; lr.startColor = lr.endColor = boneColors[look]; }
                }
            }
        }

        static void HideHands()
        {
            if (bones == null) return;
            foreach (var lr in bones) if (lr && lr.gameObject.activeSelf) lr.gameObject.SetActive(false);
        }

        static void Hide()
        {
            if (ray) ray.gameObject.SetActive(false);
            if (ring) ring.gameObject.SetActive(false);
        }
    }
}
