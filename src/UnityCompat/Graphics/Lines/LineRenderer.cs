using UnityEngine;
using System;
using System.Collections.Generic;
using Kettle;
using Kettle.Compat;
using UnityEngine.Rendering;

namespace Kettle.Compat
{
    /// <summary>Builds the camera-facing ribbon of a line (LineRenderer / TrailRenderer) into a Mesh, in world space:
    /// width from a curve, colour from a gradient (both over the fraction of the length), mitred or rounded corners,
    /// rounded caps, Unity's texture modes. Scratch lists are reused, so building allocates nothing once warm.</summary>
    public sealed class LineMeshBuilder
    {
        readonly List<Vector3> pos = new List<Vector3>(64);
        readonly List<Vector3> nrm = new List<Vector3>(64);
        readonly List<Vector4> tan = new List<Vector4>(64);
        readonly List<Color> col = new List<Color>(64);
        readonly List<Vector2> uv = new List<Vector2>(64);
        readonly List<int> idx = new List<int>(192);
        float[] dist = new float[16];
        Vector3[] pts = new Vector3[16];

        public struct Settings
        {
            public AnimationCurve widthCurve;
            public float widthMultiplier;
            public Gradient colorGradient;
            public bool loop;
            public LineAlignment alignment;
            /// <summary>For TransformZ: the face normal (the transform's forward).</summary>
            public Vector3 alignmentNormal;
            public int numCapVertices, numCornerVertices;
            public LineTextureMode textureMode;
            public Vector2 textureScale;
            public bool generateLightingData;
        }

        /// <summary>Points are in world space. Writes the result into `target` (cleared first). Returns the world bounds.</summary>
        public Bounds Build(Mesh target, ReadOnlySpan<Vector3> points, Settings s, Vector3 cameraPosition, Vector3 cameraForward)
        {
            pos.Clear(); nrm.Clear(); tan.Clear(); col.Clear(); uv.Clear(); idx.Clear();
            int n = points.Length;
            // drop consecutive duplicates (they have no direction)
            if (pts.Length < n + 1) { pts = new Vector3[Math.Max(n + 1, pts.Length * 2)]; dist = new float[pts.Length]; }
            int m = 0;
            for (int i = 0; i < n; i++)
                if (m == 0 || (points[i] - pts[m - 1]).sqrMagnitude > 1e-12f) pts[m++] = points[i];
            bool loop = s.loop && m > 2;
            if (loop && (pts[0] - pts[m - 1]).sqrMagnitude <= 1e-12f) m--;
            if (m < 2) { Commit(target, s); return default; }
            if (loop) pts[m] = pts[0];
            int segs = loop ? m : m - 1;
            int last = loop ? m : m - 1;     // index of the final point in pts (== first for loops)
            dist[0] = 0;
            for (int i = 1; i <= last; i++) dist[i] = dist[i - 1] + (pts[i] - pts[i - 1]).magnitude;
            float total = Math.Max(dist[last], 1e-6f);

            Vector3 Dir(int a, int b) { var d = pts[b] - pts[a]; float l = d.magnitude; return l > 1e-12f ? d / l : Vector3.forward; }
            Vector3 Facing(Vector3 p)
            {
                if (s.alignment == LineAlignment.TransformZ) return s.alignmentNormal.sqrMagnitude > 0 ? s.alignmentNormal.normalized : Vector3.forward;
                var v = p - cameraPosition;
                return v.sqrMagnitude > 1e-12f ? v.normalized : cameraForward;
            }
            Vector3 Side(Vector3 dir, Vector3 facing)
            {
                var sd = Vector3.Cross(dir, facing);
                float l = sd.magnitude;
                if (l < 1e-6f) { sd = Vector3.Cross(dir, Math.Abs(dir.y) < 0.99f ? Vector3.up : Vector3.right); l = sd.magnitude; }
                return sd / l;
            }
            float U(int i)
            {
                switch (s.textureMode)
                {
                    case LineTextureMode.Tile: return dist[i] * (s.textureScale.x == 0 ? 1 : s.textureScale.x);
                    case LineTextureMode.DistributePerSegment: return (float)i / Math.Max(1, last);
                    case LineTextureMode.RepeatPerSegment: return i * (s.textureScale.x == 0 ? 1 : s.textureScale.x);
                    default: return dist[i] / total;
                }
            }
            float HalfWidth(float t) => 0.5f * s.widthMultiplier * (s.widthCurve != null && s.widthCurve.length > 0 ? s.widthCurve.Evaluate(t) : 1f);
            Color ColorAt(float t) => s.colorGradient != null ? s.colorGradient.Evaluate(t) : Color.white;

            int AddV(Vector3 p, Vector3 facing, Vector3 dir, Color c, Vector2 tc)
            {
                pos.Add(p); nrm.Add(-facing); col.Add(c); uv.Add(tc);
                if (s.generateLightingData) tan.Add(new Vector4(dir.x, dir.y, dir.z, 1f));
                return pos.Count - 1;
            }

            int prevA = -1, prevB = -1;   // the previous pair (left, right) to connect from
            for (int i = 0; i <= last; i++)
            {
                bool isEnd = !loop && (i == 0 || i == last);
                int ip = i == 0 ? (loop ? m - 1 : 0) : i - 1;
                int inx = i == last ? (loop ? 1 : last) : i + 1;
                var p = pts[i];
                float t = dist[i] / total;
                float hw = HalfWidth(t);
                var c = ColorAt(t);
                var facing = Facing(p);
                float u = U(i);
                Vector3 dIn = i == 0 && !loop ? Dir(0, 1) : Dir(ip, i);
                Vector3 dOut = i == last && !loop ? Dir(last - 1, last) : Dir(i, inx);
                var sIn = Side(dIn, facing); var sOut = Side(dOut, facing);

                if (isEnd || Vector3.Dot(dIn, dOut) > 0.9999f)
                {
                    var side = isEnd ? (i == 0 ? sOut : sIn) : (sIn + sOut).normalized;
                    var dir = i == 0 ? dOut : dIn;
                    int a = AddV(p + side * hw, facing, dir, c, new Vector2(u, 1));
                    int b = AddV(p - side * hw, facing, dir, c, new Vector2(u, 0));
                    if (prevA >= 0) Quad(prevA, prevB, a, b);
                    if (isEnd && s.numCapVertices > 0) Cap(p, side, i == 0 ? -dir : dir, hw, facing, c, u, a, b, s.numCapVertices);
                    prevA = a; prevB = b;
                    continue;
                }

                // a corner
                var miter = (sIn + sOut).normalized;
                float cos = Math.Max(Vector3.Dot(miter, sIn), 0.25f);
                float miterLen = hw / cos;
                if (s.numCornerVertices <= 0)
                {
                    int a = AddV(p + miter * miterLen, facing, dIn, c, new Vector2(u, 1));
                    int b = AddV(p - miter * miterLen, facing, dIn, c, new Vector2(u, 0));
                    if (prevA >= 0) Quad(prevA, prevB, a, b);
                    prevA = a; prevB = b;
                }
                else
                {
                    // outer side: where the turn opens. +side is outer when the line turns towards −side.
                    float turn = Vector3.Dot(Vector3.Cross(dIn, dOut), facing);
                    float o = turn > 0 ? -1f : 1f;
                    // inner point (shared), arc on the outer side from sIn to sOut
                    var inner = p - miter * miterLen * o;
                    var startOuter = p + sIn * hw * o;
                    int innerIdx, outerFirst;
                    if (o > 0)
                    {
                        outerFirst = AddV(startOuter, facing, dIn, c, new Vector2(u, 1));
                        innerIdx = AddV(inner, facing, dIn, c, new Vector2(u, 0));
                        if (prevA >= 0) Quad(prevA, prevB, outerFirst, innerIdx);
                    }
                    else
                    {
                        innerIdx = AddV(inner, facing, dIn, c, new Vector2(u, 1));
                        outerFirst = AddV(startOuter, facing, dIn, c, new Vector2(u, 0));
                        if (prevA >= 0) Quad(prevA, prevB, innerIdx, outerFirst);
                    }
                    int prevOuter = outerFirst;
                    int steps = s.numCornerVertices + 1;
                    for (int k = 1; k <= steps; k++)
                    {
                        var sd = Vector3.Slerp(sIn, sOut, (float)k / steps);
                        int cur = AddV(p + sd * hw * o, facing, dOut, c, new Vector2(u, o > 0 ? 1 : 0));
                        Tri(innerIdx, prevOuter, cur, facing);
                        prevOuter = cur;
                    }
                    if (o > 0) { prevA = prevOuter; prevB = innerIdx; }
                    else { prevA = innerIdx; prevB = prevOuter; }
                }
            }
            if (loop)
            {
                // the final pair duplicates the first point; nothing else to close
            }

            Commit(target, s);
            if (pos.Count == 0) return default;
            var b0 = new Bounds(pos[0], Vector3.zero);
            for (int i = 1; i < pos.Count; i++) b0.Encapsulate(pos[i]);
            return b0;
        }

        void Quad(int a0, int b0, int a1, int b1)
        {
            // a = +side, b = −side; front faces the camera (Unity: clockwise as seen from the front, so the
            // standard-formula cross product of a front triangle points back at the viewer)
            idx.Add(a0); idx.Add(b1); idx.Add(a1);
            idx.Add(a0); idx.Add(b0); idx.Add(b1);
        }
        void Tri(int a, int b, int c, Vector3 facing)
        {
            // keep the triangle front-facing towards −facing (the viewer)
            var n = Vector3.Cross(pos[b] - pos[a], pos[c] - pos[a]);
            if (Vector3.Dot(n, -facing) > 0) { idx.Add(a); idx.Add(b); idx.Add(c); }
            else { idx.Add(a); idx.Add(c); idx.Add(b); }
        }
        void Cap(Vector3 center, Vector3 side, Vector3 outward, float hw, Vector3 facing, Color c, float u, int a, int b, int verts)
        {
            int ci = pos.Count;
            pos.Add(center); nrm.Add(-facing); col.Add(c); uv.Add(new Vector2(u, 0.5f));
            if (tan.Count > 0) tan.Add(new Vector4(outward.x, outward.y, outward.z, 1));
            int prev = a;
            int steps = verts + 1;
            for (int k = 1; k < steps; k++)
            {
                float ang = Mathf.PI * k / steps;
                var d = side * Mathf.Cos(ang) + outward * Mathf.Sin(ang);
                pos.Add(center + d * hw); nrm.Add(-facing); col.Add(c); uv.Add(new Vector2(u, 0.5f + 0.5f * Mathf.Cos(ang)));
                if (tan.Count > 0) tan.Add(new Vector4(outward.x, outward.y, outward.z, 1));
                int cur = pos.Count - 1;
                Tri(ci, prev, cur, facing);
                prev = cur;
            }
            Tri(ci, prev, b, facing);
        }

        void Commit(Mesh target, in Settings s)
        {
            if (target == null) return;
            target.Clear();
            if (target.subMeshCount != 1) target.subMeshCount = 1;
            if (pos.Count >= 65535) target.indexFormat = IndexFormat.UInt32;
            target.SetVertices(pos);
            target.SetNormals(nrm);
            if (s.generateLightingData && tan.Count == pos.Count) target.SetTangents(tan.ToArray());
            target.SetColors(col);
            target.SetUVs(0, uv);
            target.SetTriangles(idx, 0, true);
        }
    }
}

namespace UnityEngine
{
    /// <summary>A line drawn as a camera-facing (or transform-facing) ribbon. The renderer calls <see cref="BuildMesh"/> per camera
    /// and draws the result with identity transform (the mesh is in world space) and this renderer's material.</summary>
    public sealed class LineRenderer : Renderer
    {
        Vector3[] points = { Vector3.zero, new Vector3(0, 0, 1) };
        int count = 2;
        AnimationCurve width = new AnimationCurve(new Keyframe(0f, 1f));
        Gradient gradient = NewWhite();
        float widthMul = 1f;
        Bounds lastBounds;
        LineMeshBuilder builder;
        /// <summary>Bumped when positions or appearance change (a renderer may skip rebuilding a View-aligned line only if the camera didn't move).</summary>
        public int shapeVersion;

        static Gradient NewWhite()
        {
            var g = new Gradient();
            g.SetKeys(new[] { new GradientColorKey(Color.white, 0f), new GradientColorKey(Color.white, 1f) }, new[] { new GradientAlphaKey(1f, 0f), new GradientAlphaKey(1f, 1f) });
            return g;
        }
        void Changed() { shapeVersion++; }

        public int positionCount
        {
            get => count;
            set
            {
                value = Math.Max(0, value);
                if (value > points.Length) Array.Resize(ref points, Math.Max(value, points.Length * 2));
                for (int i = count; i < value; i++) points[i] = Vector3.zero;
                count = value; Changed();
            }
        }
        public void SetPosition(int index, Vector3 position)
        {
            if ((uint)index >= (uint)count) { Debug.LogError($"LineRenderer.SetPosition index {index} out of bounds (positionCount {count})"); return; }
            points[index] = position; Changed();
        }
        public Vector3 GetPosition(int index) => (uint)index < (uint)count ? points[index] : Vector3.zero;
        public void SetPositions(Vector3[] positions)
        {
            if (positions == null) return;
            int n = Math.Min(positions.Length, count);
            Array.Copy(positions, points, n);
            Changed();
        }
        public void SetPositions(ReadOnlySpan<Vector3> positions)
        {
            int n = Math.Min(positions.Length, count);
            positions.Slice(0, n).CopyTo(points);
            Changed();
        }
        public int GetPositions(Vector3[] positions)
        {
            if (positions == null) return 0;
            int n = Math.Min(positions.Length, count);
            Array.Copy(points, positions, n);
            return n;
        }
        public ReadOnlySpan<Vector3> Positions => new ReadOnlySpan<Vector3>(points, 0, count);

        public AnimationCurve widthCurve { get => width; set { width = value ?? new AnimationCurve(new Keyframe(0f, 1f)); Changed(); } }
        public float widthMultiplier { get => widthMul; set { widthMul = value; Changed(); } }
        public float startWidth
        {
            get => (width.length > 0 ? width.Evaluate(0f) : 1f) * widthMul;
            set { SetCurveEnd(true, widthMul != 0 ? value / widthMul : value); }
        }
        public float endWidth
        {
            get => (width.length > 0 ? width.Evaluate(1f) : 1f) * widthMul;
            set { SetCurveEnd(false, widthMul != 0 ? value / widthMul : value); }
        }
        void SetCurveEnd(bool start, float v)
        {
            var keys = width.keys;
            if (keys.Length == 0) keys = new[] { new Keyframe(0f, v) };
            if (keys.Length == 1)
            {
                if (Math.Abs(keys[0].value - v) < 1e-7f) return;
                keys = new[] { new Keyframe(0f, keys[0].value), new Keyframe(1f, keys[0].value) };
            }
            int i = start ? 0 : keys.Length - 1;
            keys[i].value = v;
            width = new AnimationCurve(keys);
            Changed();
        }
        public Gradient colorGradient { get => gradient; set { gradient = value ?? NewWhite(); Changed(); } }
        public Color startColor
        {
            get => gradient.Evaluate(0f);
            set => SetGradientEnd(true, value);
        }
        public Color endColor
        {
            get => gradient.Evaluate(1f);
            set => SetGradientEnd(false, value);
        }
        void SetGradientEnd(bool start, Color c)
        {
            var ck = gradient.colorKeys; var ak = gradient.alphaKeys;
            if (ck.Length == 0) ck = new[] { new GradientColorKey(c, 0f), new GradientColorKey(c, 1f) };
            if (ak.Length == 0) ak = new[] { new GradientAlphaKey(c.a, 0f), new GradientAlphaKey(c.a, 1f) };
            if (ck.Length == 1) ck = new[] { ck[0], new GradientColorKey(ck[0].color, 1f) };
            if (ak.Length == 1) ak = new[] { ak[0], new GradientAlphaKey(ak[0].alpha, 1f) };
            int ci = start ? 0 : ck.Length - 1, ai = start ? 0 : ak.Length - 1;
            ck[ci].color = new Color(c.r, c.g, c.b, 1f);
            ak[ai].alpha = c.a;
            gradient.SetKeys(ck, ak);
            Changed();
        }
        bool loopFlag, worldSpace = true, lighting;
        LineAlignment align = LineAlignment.View;
        int caps, corners;
        LineTextureMode texMode = LineTextureMode.Stretch;
        Vector2 texScale = Vector2.one;
        public bool loop { get => loopFlag; set { loopFlag = value; Changed(); } }
        public bool useWorldSpace { get => worldSpace; set { worldSpace = value; Changed(); } }
        public LineAlignment alignment { get => align; set { align = value; Changed(); } }
        public int numCapVertices { get => caps; set { caps = Math.Max(0, value); Changed(); } }
        public int numCornerVertices { get => corners; set { corners = Math.Max(0, value); Changed(); } }
        public LineTextureMode textureMode { get => texMode; set { texMode = value; Changed(); } }
        public Vector2 textureScale { get => texScale; set { texScale = value; Changed(); } }
        public bool generateLightingData { get => lighting; set { lighting = value; Changed(); } }
        public float shadowBias { get; set; } = 0.5f;
        public SpriteMaskInteraction maskInteraction { get; set; }
        public bool applyActiveColorSpace { get; set; } = true;

        internal override bool BoundsAreWorld => true;
        internal override Bounds ComputeLocalBounds()
        {
            if (count == 0) return default;
            var m = worldSpace ? Matrix4x4.identity : transform.localToWorldMatrix;
            var b = new Bounds(m.MultiplyPoint3x4(points[0]), Vector3.zero);
            for (int i = 1; i < count; i++) b.Encapsulate(m.MultiplyPoint3x4(points[i]));
            float w = Math.Max(Math.Abs(startWidth), Math.Abs(endWidth));
            if (width != null) for (int i = 0; i < width.length; i++) w = Math.Max(w, Math.Abs(width[i].value * widthMul));
            b.Expand(w);
            return b;
        }
        internal override void CopyExtra(Renderer target, Cloner.Map map)
        {
            var l = (LineRenderer)target;
            l.builder = null;
            l.points = (Vector3[])points.Clone();
            l.width = new AnimationCurve(width.keys);
            var g = new Gradient(); g.SetKeys(gradient.colorKeys, gradient.alphaKeys); g.mode = gradient.mode; l.gradient = g;
        }

        Vector3[] worldScratch = new Vector3[8];
        /// <summary>Fills `target` with the line's ribbon in world space for a camera. Allocation-free once warm.</summary>
        public void BuildMesh(Mesh target, Vector3 cameraPosition, Vector3 cameraForward)
        {
            builder ??= new LineMeshBuilder();
            if (worldScratch.Length < count) worldScratch = new Vector3[Math.Max(count, worldScratch.Length * 2)];
            var t = transform;
            if (worldSpace) Array.Copy(points, worldScratch, count);
            else { var m = t.localToWorldMatrix; for (int i = 0; i < count; i++) worldScratch[i] = m.MultiplyPoint3x4(points[i]); }
            float scale = 1f;
            if (!worldSpace) { var ls = t.lossyScale; scale = (Math.Abs(ls.x) + Math.Abs(ls.y)) * 0.5f; }
            var s = new LineMeshBuilder.Settings
            {
                widthCurve = width, widthMultiplier = widthMul * scale, colorGradient = gradient, loop = loopFlag, alignment = align,
                alignmentNormal = t.forward, numCapVertices = caps, numCornerVertices = corners, textureMode = texMode,
                textureScale = texScale, generateLightingData = lighting,
            };
            lastBounds = builder.Build(target, new ReadOnlySpan<Vector3>(worldScratch, 0, count), s, cameraPosition, cameraForward);
        }
        public void BakeMesh(Mesh mesh, bool useTransform = false) => BakeMesh(mesh, Camera.main, useTransform);
        public void BakeMesh(Mesh mesh, Camera camera, bool useTransform = false)
        {
            var cp = camera != null ? camera.transform.position : Vector3.zero;
            var cf = camera != null ? camera.transform.forward : Vector3.forward;
            BuildMesh(mesh, cp, cf);
            if (!useTransform && mesh != null)
            {
                // Unity bakes in the renderer's local space unless useTransform
                var inv = transform.worldToLocalMatrix;
                var v = mesh.vertices;
                for (int i = 0; i < v.Length; i++) v[i] = inv.MultiplyPoint3x4(v[i]);
                mesh.vertices = v;
                mesh.RecalculateBounds();
            }
        }
        public void Simplify(float tolerance)
        {
            if (count < 3) return;
            var keep = new List<Vector3>(count) { points[0] };
            for (int i = 1; i < count - 1; i++)
            {
                var a = keep[keep.Count - 1]; var b = points[i + 1];
                var d = (b - a).normalized;
                var off = points[i] - a;
                if ((off - d * Vector3.Dot(off, d)).magnitude > tolerance) keep.Add(points[i]);
            }
            keep.Add(points[count - 1]);
            positionCount = keep.Count;
            for (int i = 0; i < keep.Count; i++) points[i] = keep[i];
            Changed();
        }
    }

    /// <summary>A trail: positions recorded behind a moving transform, fading out after `time` seconds.
    /// Recorded in GraphicsSystems' late update; drawn like a LineRenderer (BuildMesh, world space).</summary>
    public sealed class TrailRenderer : Renderer
    {
        struct Point { public Vector3 p; public float t; }
        Point[] trail = new Point[32];
        int trailCount;
        LineMeshBuilder builder;
        Vector3[] scratch = new Vector3[32];
        public float time { get; set; } = 5f;
        public float minVertexDistance { get; set; } = 0.1f;
        public bool autodestruct { get; set; }
        public bool emitting { get; set; } = true;
        public AnimationCurve widthCurve { get; set; } = new AnimationCurve(new Keyframe(0f, 1f));
        public float widthMultiplier { get; set; } = 1f;
        public float startWidth { get => widthCurve.Evaluate(0f) * widthMultiplier; set => widthCurve = new AnimationCurve(new Keyframe(0f, value), new Keyframe(1f, endWidth)); }
        public float endWidth { get => widthCurve.Evaluate(1f) * widthMultiplier; set => widthCurve = new AnimationCurve(new Keyframe(0f, startWidth), new Keyframe(1f, value)); }
        public Gradient colorGradient { get; set; } = new Gradient();
        public Color startColor { get => colorGradient.Evaluate(0f); set { var g = new Gradient(); g.SetKeys(new[] { new GradientColorKey(value, 0f), new GradientColorKey(endColor, 1f) }, new[] { new GradientAlphaKey(value.a, 0f), new GradientAlphaKey(endColor.a, 1f) }); colorGradient = g; } }
        public Color endColor { get => colorGradient.Evaluate(1f); set { var g = new Gradient(); g.SetKeys(new[] { new GradientColorKey(startColor, 0f), new GradientColorKey(value, 1f) }, new[] { new GradientAlphaKey(startColor.a, 0f), new GradientAlphaKey(value.a, 1f) }); colorGradient = g; } }
        public LineAlignment alignment { get; set; }
        public int numCapVertices { get; set; }
        public int numCornerVertices { get; set; }
        public LineTextureMode textureMode { get; set; }
        public Vector2 textureScale { get; set; } = Vector2.one;
        public bool generateLightingData { get; set; }
        public float shadowBias { get; set; }
        public int positionCount => trailCount;
        public Vector3 GetPosition(int index) => trail[index].p;
        public int GetPositions(Vector3[] positions) { int n = Math.Min(positions.Length, trailCount); for (int i = 0; i < n; i++) positions[i] = trail[i].p; return n; }
        public void Clear() => trailCount = 0;
        public void AddPosition(Vector3 position) => Push(position);
        public void AddPositions(Vector3[] positions) { foreach (var p in positions) Push(p); }
        public void SetPosition(int index, Vector3 position) { if ((uint)index < (uint)trailCount) trail[index].p = position; }

        internal override void OnEngineEnable() { base.OnEngineEnable(); GraphicsSystems.Trails.Add(this); }
        internal override void OnEngineDisable() { base.OnEngineDisable(); GraphicsSystems.Trails.Remove(this); }
        internal override bool BoundsAreWorld => true;
        internal override Bounds ComputeLocalBounds()
        {
            if (trailCount == 0) return new Bounds(transform.position, Vector3.zero);
            var b = new Bounds(trail[0].p, Vector3.zero);
            for (int i = 1; i < trailCount; i++) b.Encapsulate(trail[i].p);
            b.Expand(Math.Max(startWidth, endWidth));
            return b;
        }
        internal override void CopyExtra(Renderer target, Cloner.Map map) { var t = (TrailRenderer)target; t.trail = new Point[32]; t.trailCount = 0; t.builder = null; t.scratch = new Vector3[32]; }

        void Push(Vector3 p)
        {
            if (trailCount == trail.Length) Array.Resize(ref trail, trail.Length * 2);
            trail[trailCount++] = new Point { p = p, t = Time.time };
        }
        /// <summary>Records the head and ages the tail (GraphicsSystems calls it once a frame).</summary>
        internal void Tick()
        {
            float now = Time.time;
            int drop = 0;
            while (drop < trailCount && now - trail[drop].t > time) drop++;
            if (drop > 0) { Array.Copy(trail, drop, trail, 0, trailCount - drop); trailCount -= drop; }
            if (emitting)
            {
                var head = transform.position;
                if (trailCount == 0 || (head - trail[trailCount - 1].p).sqrMagnitude >= minVertexDistance * minVertexDistance) Push(head);
            }
            if (autodestruct && trailCount == 0 && !emitting) Destroy(gameObject);
        }

        public void BuildMesh(Mesh target, Vector3 cameraPosition, Vector3 cameraForward)
        {
            builder ??= new LineMeshBuilder();
            int n = trailCount + (emitting ? 1 : 0);
            if (scratch.Length < n) scratch = new Vector3[Math.Max(n, scratch.Length * 2)];
            // newest first so the curve's 0 is at the head, like Unity
            int k = 0;
            if (emitting) scratch[k++] = transform.position;
            for (int i = trailCount - 1; i >= 0; i--) scratch[k++] = trail[i].p;
            var s = new LineMeshBuilder.Settings
            {
                widthCurve = widthCurve, widthMultiplier = widthMultiplier, colorGradient = colorGradient, alignment = alignment,
                alignmentNormal = transform.forward, numCapVertices = numCapVertices, numCornerVertices = numCornerVertices,
                textureMode = textureMode, textureScale = textureScale, generateLightingData = generateLightingData,
            };
            builder.Build(target, new ReadOnlySpan<Vector3>(scratch, 0, k), s, cameraPosition, cameraForward);
        }
    }
}
