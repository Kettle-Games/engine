using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.Rendering;

namespace Kettle.Compat
{
    /// <summary>One immediate draw (Graphics.RenderMesh / RenderMeshInstanced / DrawMesh*) for this frame.
    /// Its matrices are <see cref="RenderWorld.DrawMatrices"/>[MatrixStart .. MatrixStart + Count).</summary>
    public struct ImmediateDraw
    {
        public Mesh Mesh;
        public int SubMesh;
        public Material Material;
        /// <summary>A per-frame copy of the caller's block (null when none).</summary>
        public MaterialPropertyBlock Properties;
        public int MatrixStart, Count;
        public int Layer;
        public uint RenderingLayerMask;
        public ShadowCastingMode ShadowCasting;
        public bool ReceiveShadows;
        /// <summary>Only this camera draws it (null = every camera).</summary>
        public Camera Camera;
        /// <summary>Bounds of all instances in world space, when the caller gave them (HasBounds).</summary>
        public Bounds WorldBounds;
        public bool HasBounds;
        public Transform ProbeAnchor;
        public int Frame;
    }

    /// <summary>A queued GPU operation from Graphics.Blit / CopyTexture etc., executed in order by the renderer
    /// (it drains <see cref="RenderWorld.Commands"/> before rendering cameras and after each render callback).</summary>
    public struct GpuCommand
    {
        public enum Kind { Blit, CopyTexture, ClearRenderTarget }
        public Kind Type;
        public Texture Source;
        public RenderTexture Destination;
        public Material Material;
        public int Pass;
        public Vector2 Scale, Offset;
        public Color ClearColor;
        public MaterialPropertyBlock Properties;
    }

    /// <summary>Everything the renderer draws: live registrations (components add themselves when enabled on an active
    /// GameObject) and this frame's immediate draws. Lists are swap-removed: order is not meaningful.
    /// Single-threaded: only touch from the main thread.</summary>
    public static class RenderWorld
    {
        public static readonly List<Renderer> Renderers = new List<Renderer>(1024);
        public static readonly List<Camera> Cameras = new List<Camera>(8);
        public static readonly List<Light> Lights = new List<Light>(16);
        public static readonly List<Terrain> Terrains = new List<Terrain>(4);
        public static readonly List<LODGroup> LODGroups = new List<LODGroup>(64);
        public static readonly List<ParticleSystem> ParticleSystems = new List<ParticleSystem>(32);
        /// <summary>This frame's Graphics.* draws. The renderer clears them with <see cref="EndFrame"/>.</summary>
        public static readonly List<ImmediateDraw> Draws = new List<ImmediateDraw>(256);
        public static readonly List<GpuCommand> Commands = new List<GpuCommand>(16);
        /// <summary>Pooled matrix storage for <see cref="Draws"/> (grows, never shrinks).</summary>
        public static Matrix4x4[] DrawMatrices = new Matrix4x4[4096];
        public static int DrawMatrixCount;
        /// <summary>Set when a camera's depth changes or cameras come and go (SortedCameras re-sorts).</summary>
        public static bool CamerasDirty = true;

        static readonly List<MaterialPropertyBlock> blockPool = new List<MaterialPropertyBlock>();
        static int blocksUsed;

        internal static void Add(Renderer r)
        {
            if (r.worldIndex >= 0) return;
            r.worldIndex = Renderers.Count;
            Renderers.Add(r);
        }
        internal static void Remove(Renderer r)
        {
            int i = r.worldIndex;
            if (i < 0 || i >= Renderers.Count || Renderers[i] != (object)r) { i = Renderers.IndexOf(r); if (i < 0) { r.worldIndex = -1; return; } }
            int last = Renderers.Count - 1;
            if (i != last) { Renderers[i] = Renderers[last]; Renderers[i].worldIndex = i; }
            Renderers.RemoveAt(last);
            r.worldIndex = -1;
        }
        internal static void AddCamera(Camera c) { if (!Cameras.Contains(c)) { Cameras.Add(c); CamerasDirty = true; } }
        internal static void RemoveCamera(Camera c) { if (Cameras.Remove(c)) CamerasDirty = true; }

        /// <summary>Cameras ordered by depth (stable for equal depth), into `result`.</summary>
        public static void SortedCameras(List<Camera> result)
        {
            result.Clear();
            result.AddRange(Cameras);
            // insertion sort: few cameras, stable, no allocation
            for (int i = 1; i < result.Count; i++)
            {
                var c = result[i]; int j = i - 1;
                while (j >= 0 && result[j].depth > c.depth) { result[j + 1] = result[j]; j--; }
                result[j + 1] = c;
            }
            CamerasDirty = false;
        }

        static MaterialPropertyBlock PooledCopy(MaterialPropertyBlock src)
        {
            if (src == null) return null;
            if (blocksUsed == blockPool.Count) blockPool.Add(new MaterialPropertyBlock());
            var b = blockPool[blocksUsed++];
            b.CopyFrom(src);
            return b;
        }

        static int ReserveMatrices(int count)
        {
            int start = DrawMatrixCount;
            if (start + count > DrawMatrices.Length)
            {
                var n = new Matrix4x4[Math.Max(DrawMatrices.Length * 2, start + count)];
                Array.Copy(DrawMatrices, n, start);
                DrawMatrices = n;
            }
            DrawMatrixCount += count;
            return start;
        }

        internal static void Submit(in RenderParams rp, Mesh mesh, int submesh, ReadOnlySpan<Matrix4x4> matrices)
        {
            if (mesh == null || rp.material == null || matrices.Length == 0) return;
            int start = ReserveMatrices(matrices.Length);
            matrices.CopyTo(new Span<Matrix4x4>(DrawMatrices, start, matrices.Length));
            Draws.Add(new ImmediateDraw
            {
                Mesh = mesh, SubMesh = submesh, Material = rp.material, Properties = PooledCopy(rp.matProps),
                MatrixStart = start, Count = matrices.Length, Layer = rp.layer, RenderingLayerMask = rp.renderingLayerMask,
                ShadowCasting = rp.shadowCastingMode, ReceiveShadows = rp.receiveShadows, Camera = rp.camera,
                WorldBounds = rp.worldBounds, HasBounds = rp.worldBounds.extents != Vector3.zero,
                Frame = Time.frameCount,
            });
        }
        internal static void Submit(Mesh mesh, int submesh, Material material, Matrix4x4 matrix, int layer, Camera camera,
            MaterialPropertyBlock props, ShadowCastingMode shadows, bool receiveShadows)
        {
            if (mesh == null || material == null) return;
            int start = ReserveMatrices(1);
            DrawMatrices[start] = matrix;
            Draws.Add(new ImmediateDraw
            {
                Mesh = mesh, SubMesh = submesh, Material = material, Properties = PooledCopy(props), MatrixStart = start, Count = 1,
                Layer = layer, RenderingLayerMask = 1, ShadowCasting = shadows, ReceiveShadows = receiveShadows, Camera = camera, Frame = Time.frameCount,
            });
        }

        // KETTLE_FIND_NEAR="x,y,z,r[,frame]": logs once what is drawn within r metres of a point (renderers by their bounds,
        // immediate and instanced draws by each instance's origin) — "what is that thing?" without the editor
        static readonly float[] findNear = ParseFindNear(out findNearFrame);
        static readonly int findNearFrame;
        static float[] ParseFindNear(out int frame)
        {
            frame = 150;
            var v = Environment.GetEnvironmentVariable("KETTLE_FIND_NEAR");
            if (string.IsNullOrEmpty(v)) return null;
            var parts = v.Split(',');
            var f = new float[4];
            for (int i = 0; i < 4 && i < parts.Length; i++) f[i] = float.Parse(parts[i], System.Globalization.CultureInfo.InvariantCulture);
            if (parts.Length > 4) frame = int.Parse(parts[4]);
            return f;
        }
        static void FindNear()
        {
            var c = new Vector3(findNear[0], findNear[1], findNear[2]); float r = findNear[3];
            var sb = new System.Text.StringBuilder($"find near {c} within {r} m, frame {Time.frameCount}:");
            foreach (var rd in Renderers)
            {
                if (!rd || !rd.enabled || !rd.gameObject.activeInHierarchy) continue;
                var b = rd.bounds;
                if ((b.ClosestPoint(c) - c).magnitude > r) continue;
                var mf = rd.GetComponent<MeshFilter>();
                sb.Append($"\n  renderer '{Path(rd.transform)}' {rd.GetType().Name} mesh '{(mf && mf.sharedMesh ? mf.sharedMesh.name : "?")}' material '{(rd.sharedMaterial ? rd.sharedMaterial.name : "?")}' bounds {b.center} ± {b.extents}");
            }
            foreach (var d in Draws)
                for (int i = 0; i < d.Count; i++)
                {
                    var m = DrawMatrices[d.MatrixStart + i];
                    var o = new Vector3(m.m03, m.m13, m.m23);
                    if ((o - c).magnitude > r) continue;
                    var sc = new Vector3(new Vector3(m.m00, m.m10, m.m20).magnitude, new Vector3(m.m01, m.m11, m.m21).magnitude, new Vector3(m.m02, m.m12, m.m22).magnitude);
                    sb.Append($"\n  draw mesh '{d.Mesh.name}' material '{d.Material.name}' instance {i}/{d.Count} at {o} scale {sc} row3 ({m.m30:0.###},{m.m31:0.###},{m.m32:0.###},{m.m33:0.###}) mesh bounds {d.Mesh.bounds.center} ± {d.Mesh.bounds.extents}");
                }
            var seen = new HashSet<Mesh>();
            foreach (var d in Draws)
            {
                if (!seen.Add(d.Mesh)) continue;
                bool near = false;
                for (int i = 0; i < d.Count && !near; i++) { var m = DrawMatrices[d.MatrixStart + i]; near = (new Vector3(m.m03, m.m13, m.m23) - c).magnitude <= r; }
                if (!near) continue;
                var mesh = d.Mesh;
                sb.Append($"\n  mesh '{mesh.name}': {mesh.vertexCount} verts, {mesh.subMeshCount} submeshes, uv dims [{mesh.UVDimension(0)},{mesh.UVDimension(1)},{mesh.UVDimension(2)},{mesh.UVDimension(3)}]");
                var u1 = mesh.UV(1); var u2 = mesh.UV(2);
                for (int sm = 0; sm < mesh.subMeshCount; sm++)
                {
                    var desc = mesh.GetSubMesh(sm);
                    float maxCorner = 0, cards = 0; Vector4 c0 = default; Vector4 k0 = default;
                    for (int v = desc.firstVertex; v < desc.firstVertex + desc.vertexCount && v < mesh.vertexCount; v++)
                    {
                        if (u1.Length > v && u1[v].w > 0.5f) { cards++; if (cards == 1) { c0 = u1[v]; k0 = u2.Length > v ? u2[v] : default; } }
                        if (u2.Length > v) maxCorner = Math.Max(maxCorner, new Vector2(u2[v].x, u2[v].y).magnitude);
                    }
                    sb.Append($"\n    submesh {sm}: verts {desc.firstVertex}+{desc.vertexCount}, card verts {cards}, max |corner| {maxCorner:0.###}, first card centre {c0} corner {k0}, positions bounds {desc.bounds.center} ± {desc.bounds.extents}");
                }
            }
            Kettle.Log.Info(sb.ToString());
            static string Path(Transform t) { var s = t.name; while (t.parent) { t = t.parent; s = t.name + "/" + s; } return s; }
        }

        /// <summary>The renderer calls this after the frame is drawn: clears the immediate draws (and recycles their storage).</summary>
        public static void EndFrame()
        {
            if (findNear != null && Time.frameCount == findNearFrame) FindNear();
            Draws.Clear();
            DrawMatrixCount = 0;
            blocksUsed = 0;
        }
    }

    /// <summary>The render pipeline callbacks (RenderPipelineManager events), raised by the renderer.</summary>
    public static class RenderCallbacks
    {
        static readonly List<Camera> one = new List<Camera>(1);
        public static void RaiseBeginContextRendering(List<Camera> cameras) => RenderPipelineManager.InvokeBeginContext(cameras);
        public static void RaiseEndContextRendering(List<Camera> cameras) => RenderPipelineManager.InvokeEndContext(cameras);
        public static void RaiseBeginCameraRendering(Camera camera) { Camera.current = camera; RenderPipelineManager.InvokeBeginCamera(camera); Camera.onPreCull?.Invoke(camera); Camera.onPreRender?.Invoke(camera); }
        public static void RaiseEndCameraRendering(Camera camera) { Camera.onPostRender?.Invoke(camera); RenderPipelineManager.InvokeEndCamera(camera); Camera.current = null; }
    }

    /// <summary>The window/screen as the host sees it; the host writes it every frame (or on resize).</summary>
    public static class ScreenState
    {
        public static int Width = 1920, Height = 1080;
        public static float Dpi = 96f;
        public static bool FullScreen;
        public static FullScreenMode FullScreenMode = FullScreenMode.Windowed;
        public static int RefreshRateNumerator = 60, RefreshRateDenominator = 1;
        public static int DisplayWidth = 1920, DisplayHeight = 1080;
        public static Resolution[] Resolutions = { new Resolution { width = 1920, height = 1080, refreshRateRatio = new RefreshRate { numerator = 60, denominator = 1 } } };
        public static Rect SafeArea => new Rect(0, 0, Width, Height);
        /// <summary>Called by Screen.SetResolution / fullScreen changes; the host applies them to the window.</summary>
        public static Action<int, int, FullScreenMode> ResolutionRequested;
    }
}
