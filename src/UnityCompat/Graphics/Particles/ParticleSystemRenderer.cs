using UnityEngine;
using System;
using System.Collections.Generic;
using Kettle;
using Kettle.Compat;
using UnityEngine.Rendering;

namespace UnityEngine
{
    /// <summary>Draws the sibling ParticleSystem. The renderer calls <see cref="BuildMesh"/> per camera and draws the result (world
    /// space, identity transform) with this renderer's material. Quads: 4 verts each, uv0 = corner (0..1), colour = particle colour.</summary>
    public sealed class ParticleSystemRenderer : Renderer
    {
        ParticleSystem system;
        readonly List<Vector3> pos = new List<Vector3>(256);
        readonly List<Vector3> nrm = new List<Vector3>(256);
        readonly List<Color> col = new List<Color>(256);
        readonly List<Vector2> uv = new List<Vector2>(256);
        readonly List<int> idx = new List<int>(384);
        float[] keys = new float[64];
        int[] order = new int[64];

        public ParticleSystemRenderMode renderMode { get; set; } = ParticleSystemRenderMode.Billboard;
        public ParticleSystemSortMode sortMode { get; set; } = ParticleSystemSortMode.None;
        public ParticleSystemRenderSpace alignment { get; set; } = ParticleSystemRenderSpace.View;
        public float sortingFudge { get; set; }
        public float minParticleSize { get; set; }
        public float maxParticleSize { get; set; } = 0.5f;
        public float lengthScale { get; set; } = 2f;
        public float velocityScale { get; set; }
        public float cameraVelocityScale { get; set; }
        public float normalDirection { get; set; } = 1f;
        public float shadowBias { get; set; }
        public Vector3 pivot { get; set; }
        public Vector3 flip { get; set; }
        public bool allowRoll { get; set; } = true;
        public bool enableGPUInstancing { get; set; } = true;
        public bool applyActiveColorSpace { get; set; } = true;
        public SpriteMaskInteraction maskInteraction { get; set; }
        public Material trailMaterial { get; set; }
        public Mesh mesh { get; set; }
        public int meshCount => mesh != null ? 1 : 0;
        public int activeVertexStreamsCount => 3;
        public bool supportsMeshInstancing => false;
        public ParticleSystemMeshDistribution meshDistribution { get; set; }
        public void SetMeshes(Mesh[] meshes) { mesh = meshes != null && meshes.Length > 0 ? meshes[0] : null; }
        public void SetMeshes(Mesh[] meshes, int size) => SetMeshes(meshes);
        public int GetMeshes(Mesh[] meshes) { if (meshes == null || meshes.Length == 0 || mesh == null) return 0; meshes[0] = mesh; return 1; }
        public void SetActiveVertexStreams(List<ParticleSystemVertexStream> streams) { }
        public void GetActiveVertexStreams(List<ParticleSystemVertexStream> streams) { streams.Clear(); streams.Add(ParticleSystemVertexStream.Position); streams.Add(ParticleSystemVertexStream.Color); streams.Add(ParticleSystemVertexStream.UV); }
        public void SetActiveTrailVertexStreams(List<ParticleSystemVertexStream> streams) { }
        public void GetActiveTrailVertexStreams(List<ParticleSystemVertexStream> streams) => streams.Clear();
        public void BakeMesh(Mesh mesh, bool useTransform = false) => BakeMesh(mesh, Camera.main, useTransform);
        public void BakeMesh(Mesh mesh, Camera camera, bool useTransform = false)
        {
            if (camera == null) return;
            var ct = camera.transform;
            BuildMesh(mesh, ct.position, ct.forward, ct.up);
        }
        public void BakeTrailsMesh(Mesh mesh, bool useTransform = false) => mesh?.Clear();

        public ParticleSystem System => system != null ? system : (system = GetComponent<ParticleSystem>());

        internal override bool BoundsAreWorld => true;
        internal override Bounds ComputeLocalBounds() => System != null ? System.WorldBounds : new Bounds(transform.position, Vector3.zero);
        internal override void CopyExtra(Renderer target, Cloner.Map map)
        {
            var r = (ParticleSystemRenderer)target;
            r.system = null;
            r.keys = new float[64]; r.order = new int[64];
        }

        /// <summary>Fills `target` with camera-facing quads for the live particles, in world space, sorted per sortMode.
        /// `tanHalfFovY` (optional, &gt;0) enables maxParticleSize clamping (a fraction of the view height). Allocation-free once warm.</summary>
        public void BuildMesh(Mesh target, Vector3 cameraPosition, Vector3 cameraForward, Vector3 cameraUp, float tanHalfFovY = 0f)
        {
            pos.Clear(); nrm.Clear(); col.Clear(); uv.Clear(); idx.Clear();
            var ps = System;
            if (ps == null || target == null || renderMode == ParticleSystemRenderMode.None) { Commit(target); return; }
            var live = ps.Live;
            int n = live.Length;
            var t = ps.transform;
            bool world = ps.SimulatesInWorld;
            var l2w = t.localToWorldMatrix;
            float sizeScale = world ? 1f : ps.ParticleScale();
            if (keys.Length < n) { keys = new float[Math.Max(n, keys.Length * 2)]; order = new int[keys.Length]; }
            for (int i = 0; i < n; i++)
            {
                order[i] = i;
                var wp = world ? live[i].position : l2w.MultiplyPoint3x4(live[i].position);
                switch (sortMode)
                {
                    case ParticleSystemSortMode.Distance: keys[i] = -(wp - cameraPosition).sqrMagnitude; break;
                    case ParticleSystemSortMode.Depth: keys[i] = -Vector3.Dot(wp - cameraPosition, cameraForward); break;
                    case ParticleSystemSortMode.OldestInFront: keys[i] = -live[i].age; break;
                    case ParticleSystemSortMode.YoungestInFront: keys[i] = live[i].age; break;
                    default: keys[i] = i; break;
                }
            }
            if (sortMode != ParticleSystemSortMode.None && n > 1) Array.Sort(keys, order, 0, n);

            var fwd = cameraForward.sqrMagnitude > 0 ? cameraForward.normalized : Vector3.forward;
            var camRight = Vector3.Cross(cameraUp, fwd);
            if (camRight.sqrMagnitude < 1e-8f) camRight = Vector3.right;
            camRight.Normalize();
            var camUp = Vector3.Cross(fwd, camRight);
            for (int k = 0; k < n; k++)
            {
                ref readonly var p = ref live[order[k]];
                var wp = world ? p.position : l2w.MultiplyPoint3x4(p.position);
                float size = ps.SizeOf(p) * sizeScale;
                var toCam = wp - cameraPosition;
                if (tanHalfFovY > 0f)
                {
                    float depth = Math.Max(1e-3f, Vector3.Dot(toCam, fwd));
                    float viewH = 2f * depth * tanHalfFovY;
                    size = Mathf.Clamp(size, minParticleSize * viewH, maxParticleSize * viewH);
                }
                if (size <= 0f) continue;
                var c = ps.ColorOf(p);
                Vector3 right, up, normal;
                switch (renderMode)
                {
                    case ParticleSystemRenderMode.HorizontalBillboard:
                        right = Vector3.right; up = Vector3.forward; normal = Vector3.up; break;
                    case ParticleSystemRenderMode.VerticalBillboard:
                    {
                        var f = new Vector3(fwd.x, 0, fwd.z);
                        if (f.sqrMagnitude < 1e-8f) f = Vector3.forward;
                        f.Normalize();
                        right = Vector3.Cross(Vector3.up, f); up = Vector3.up; normal = -f; break;
                    }
                    case ParticleSystemRenderMode.Stretch:
                    {
                        var v = world ? p.velocity : l2w.MultiplyVector(p.velocity);
                        float sp = v.magnitude;
                        if (sp < 1e-5f) goto default;
                        var dir = v / sp;
                        var side = Vector3.Cross(dir, toCam.sqrMagnitude > 1e-8f ? toCam.normalized : fwd);
                        if (side.sqrMagnitude < 1e-8f) goto default;
                        side.Normalize();
                        float len = size * lengthScale + sp * velocityScale;
                        right = side; up = dir * (len / Math.Max(size, 1e-5f)); normal = -fwd;
                        AddQuad(wp - dir * (len * 0.5f), right * 0.5f * size, dir * (len * 0.5f), -fwd, c);
                        continue;
                    }
                    default:
                        if (alignment == ParticleSystemRenderSpace.Facing && toCam.sqrMagnitude > 1e-8f)
                        {
                            var f = toCam.normalized;
                            var r = Vector3.Cross(camUp, f);
                            if (r.sqrMagnitude < 1e-8f) r = camRight;
                            r.Normalize();
                            right = r; up = Vector3.Cross(f, r); normal = -f;
                        }
                        else if (alignment == ParticleSystemRenderSpace.World) { right = Vector3.right; up = Vector3.up; normal = -Vector3.forward; }
                        else if (alignment == ParticleSystemRenderSpace.Local) { right = t.right; up = t.up; normal = -t.forward; }
                        else { right = camRight; up = camUp; normal = -fwd; }
                        break;
                }
                if (p.rotation != 0f)
                {
                    float a = -p.rotation * Mathf.Deg2Rad; // Unity rotates particles clockwise for positive angles
                    float cs = Mathf.Cos(a), sn = Mathf.Sin(a);
                    var r2 = right * cs + up * sn;
                    var u2 = up * cs - right * sn;
                    right = r2; up = u2;
                }
                float h = size * 0.5f;
                AddQuad(wp, right * h, up * h, normal * normalDirection + (1 - normalDirection) * normal, c);
            }
            Commit(target);
        }

        void AddQuad(Vector3 center, Vector3 halfRight, Vector3 halfUp, Vector3 normal, Color c)
        {
            int b = pos.Count;
            pos.Add(center - halfRight - halfUp); uv.Add(new Vector2(0, 0));
            pos.Add(center - halfRight + halfUp); uv.Add(new Vector2(0, 1));
            pos.Add(center + halfRight + halfUp); uv.Add(new Vector2(1, 1));
            pos.Add(center + halfRight - halfUp); uv.Add(new Vector2(1, 0));
            for (int i = 0; i < 4; i++) { nrm.Add(normal); col.Add(c); }
            // clockwise as seen from the camera (the side the normal points to)
            idx.Add(b); idx.Add(b + 1); idx.Add(b + 2);
            idx.Add(b); idx.Add(b + 2); idx.Add(b + 3);
        }

        void Commit(Mesh target)
        {
            if (target == null) return;
            target.Clear();
            if (pos.Count >= 65535) target.indexFormat = IndexFormat.UInt32;
            target.SetVertices(pos);
            target.SetNormals(nrm);
            target.SetColors(col);
            target.SetUVs(0, uv);
            target.SetTriangles(idx, 0, true);
        }
    }
}
