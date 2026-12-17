using UnityEngine;
using System;
using System.Collections.Generic;
using Kettle;
using Kettle.Compat;
using UnityEngine.Rendering;

namespace Kettle.Compat
{
    /// <summary>Camera matrix math on explicit view/projection matrices (so a camera can have N views, e.g. XR stereo).
    /// Unity conventions: view space looks down −Z; projection is OpenGL-style (clip z in −w..w); viewport (0,0) is bottom-left.</summary>
    public static class CameraMath
    {
        /// <summary>Unity's worldToCameraMatrix for a camera pose: inverse(TRS(pos, rot, 1)) with Z flipped.</summary>
        public static Matrix4x4 ViewMatrix(Vector3 position, Quaternion rotation)
            => Matrix4x4.Scale(new Vector3(1, 1, -1)) * Matrix4x4.TRS(position, rotation, Vector3.one).inverse;

        public static Matrix4x4 Projection(bool orthographic, float fieldOfView, float orthographicSize, float aspect, float near, float far)
            => orthographic
                ? Matrix4x4.Ortho(-orthographicSize * aspect, orthographicSize * aspect, -orthographicSize, orthographicSize, near, far)
                : Matrix4x4.Perspective(fieldOfView, aspect, near, far);

        /// <summary>An asymmetric projection from four half-angles in radians (OpenXR's XrFovf: left/down negative).</summary>
        public static Matrix4x4 ProjectionFromAngles(float angleLeft, float angleRight, float angleUp, float angleDown, float near, float far)
            => Matrix4x4.Frustum(Mathf.Tan(angleLeft) * near, Mathf.Tan(angleRight) * near, Mathf.Tan(angleDown) * near, Mathf.Tan(angleUp) * near, near, far);

        /// <summary>World point → viewport (x, y in 0..1 from bottom-left; z = distance in front of the camera in world units).</summary>
        public static Vector3 WorldToViewport(in Matrix4x4 view, in Matrix4x4 proj, Vector3 world)
        {
            var v = view.MultiplyPoint3x4(world);
            var clip = proj * new Vector4(v.x, v.y, v.z, 1f);
            float w = clip.w;
            if (Math.Abs(w) < 1e-20f) w = 1e-20f;
            return new Vector3(clip.x / w * 0.5f + 0.5f, clip.y / w * 0.5f + 0.5f, -v.z);
        }

        /// <summary>Viewport point (z = distance from the camera plane) → world.</summary>
        public static Vector3 ViewportToWorld(in Matrix4x4 view, in Matrix4x4 proj, Vector3 viewport)
        {
            var invProj = proj.inverse;
            float nx = viewport.x * 2f - 1f, ny = viewport.y * 2f - 1f;
            var a = Unproject(invProj, nx, ny, -1f);
            var b = Unproject(invProj, nx, ny, 1f);
            // point on the segment whose view-space depth (−z) equals viewport.z
            float da = -a.z, db = -b.z;
            float t = Math.Abs(db - da) > 1e-20f ? (viewport.z - da) / (db - da) : 0f;
            var pv = a + (b - a) * t;
            return view.inverse.MultiplyPoint3x4(pv);
        }

        /// <summary>A ray through a viewport point, starting on the near plane.</summary>
        public static Ray ViewportRay(in Matrix4x4 view, in Matrix4x4 proj, Vector2 viewport)
        {
            var invProj = proj.inverse;
            var invView = view.inverse;
            float nx = viewport.x * 2f - 1f, ny = viewport.y * 2f - 1f;
            var a = invView.MultiplyPoint3x4(Unproject(invProj, nx, ny, -1f));
            var b = invView.MultiplyPoint3x4(Unproject(invProj, nx, ny, 1f));
            return new Ray(a, (b - a).normalized);
        }

        static Vector3 Unproject(in Matrix4x4 invProj, float x, float y, float z)
        {
            var p = invProj * new Vector4(x, y, z, 1f);
            float w = Math.Abs(p.w) < 1e-20f ? 1e-20f : p.w;
            return new Vector3(p.x / w, p.y / w, p.z / w);
        }

        /// <summary>Six frustum planes (left, right, bottom, top, near, far) of a world→clip matrix, normals pointing inward.</summary>
        public static void FrustumPlanes(in Matrix4x4 worldToClip, Plane[] planes)
        {
            var m = worldToClip;
            SetPlane(ref planes[0], m.m30 + m.m00, m.m31 + m.m01, m.m32 + m.m02, m.m33 + m.m03);
            SetPlane(ref planes[1], m.m30 - m.m00, m.m31 - m.m01, m.m32 - m.m02, m.m33 - m.m03);
            SetPlane(ref planes[2], m.m30 + m.m10, m.m31 + m.m11, m.m32 + m.m12, m.m33 + m.m13);
            SetPlane(ref planes[3], m.m30 - m.m10, m.m31 - m.m11, m.m32 - m.m12, m.m33 - m.m13);
            SetPlane(ref planes[4], m.m30 + m.m20, m.m31 + m.m21, m.m32 + m.m22, m.m33 + m.m23);
            SetPlane(ref planes[5], m.m30 - m.m20, m.m31 - m.m21, m.m32 - m.m22, m.m33 - m.m23);
        }
        static void SetPlane(ref Plane p, float a, float b, float c, float d)
        {
            var n = new Vector3(a, b, c);
            float len = n.magnitude;
            if (len < 1e-20f) len = 1e-20f;
            p = new Plane(n / len, d / len);
        }

        /// <summary>True when the AABB is at least partly inside the planes.</summary>
        public static bool TestAABB(Plane[] planes, in Bounds b)
        {
            var c = b.center; var e = b.extents;
            for (int i = 0; i < planes.Length; i++)
            {
                var n = planes[i].normal;
                float r = e.x * Math.Abs(n.x) + e.y * Math.Abs(n.y) + e.z * Math.Abs(n.z);
                if (Vector3.Dot(n, c) + planes[i].distance + r < 0) return false;
            }
            return true;
        }
    }
}

namespace UnityEngine
{
    /// <summary>Everything the renderer needs to draw a view. Registered in RenderWorld.Cameras while enabled.
    /// The matrix math lives in <see cref="CameraMath"/> so several views per camera are possible later.</summary>
    public sealed partial class Camera : Behaviour
    {
        public delegate void CameraCallback(Camera cam);
        public static CameraCallback onPreCull, onPreRender, onPostRender;
        /// <summary>Set by the renderer: renders one camera now (Camera.Render()).</summary>
        public static Action<Camera> RenderHook;

        float fov = 60f, near = 0.3f, far = 1000f, orthoSize = 5f, depthValue;
        bool ortho;
        float? aspectOverride;
        Matrix4x4? projOverride, viewOverride, cullingOverride, nonJitteredOverride;
        Rect viewportRect = new Rect(0, 0, 1, 1);
        RenderTexture target;
        /// <summary>The renderer's per-camera cache (history buffers, targets...).</summary>
        public object RendererData;

        internal override void OnEngineEnable() => RenderWorld.AddCamera(this);
        internal override void OnEngineDisable() => RenderWorld.RemoveCamera(this);
        internal override void CopyTo(Component t, Cloner.Map map) { base.CopyTo(t, map); ((Camera)t).RendererData = null; }

        public float fieldOfView { get => fov; set => fov = Mathf.Clamp(value, 1e-5f, 179f); }
        public float nearClipPlane { get => near; set => near = value; }
        public float farClipPlane { get => far; set => far = value; }
        public bool orthographic { get => ortho; set => ortho = value; }
        public float orthographicSize { get => orthoSize; set => orthoSize = value; }
        public float depth { get => depthValue; set { depthValue = value; RenderWorld.CamerasDirty = true; } }
        public CameraClearFlags clearFlags { get; set; } = CameraClearFlags.Skybox;
        public Color backgroundColor { get; set; } = new Color(0.19215687f, 0.3019608f, 0.4745098f, 0f);
        public int cullingMask { get; set; } = -1;
        public int eventMask { get; set; } = -1;
        public CameraType cameraType { get; set; } = CameraType.Game;
        public bool allowHDR { get; set; } = true;
        public bool allowMSAA { get; set; } = true;
        public bool allowDynamicResolution { get; set; }
        public bool useOcclusionCulling { get; set; } = true;
        public bool forceIntoRenderTexture { get; set; }
        public DepthTextureMode depthTextureMode { get; set; }
        public bool clearStencilAfterLightingPass { get; set; }
        public RenderingPath renderingPath { get; set; } = RenderingPath.UsePlayerSettings;
        public RenderingPath actualRenderingPath => RenderingPath.Forward;
        public OpaqueSortMode opaqueSortMode { get; set; }
        public TransparencySortMode transparencySortMode { get; set; }
        public Vector3 transparencySortAxis { get; set; } = Vector3.forward;
        public float[] layerCullDistances { get; set; } = new float[32];
        public bool layerCullSpherical { get; set; }
        public int targetDisplay { get; set; }
        public StereoTargetEyeMask stereoTargetEye { get; set; } = StereoTargetEyeMask.Both;
        public bool stereoEnabled => false;
        public float stereoSeparation { get; set; } = 0.022f;
        public float stereoConvergence { get; set; } = 10f;
        public ulong overrideSceneCullingMask { get; set; }
        public SceneManagement.Scene scene { get; set; }
        public bool usePhysicalProperties { get; set; }
        public Vector2 sensorSize { get; set; } = new Vector2(36, 24);
        public Vector2 lensShift { get; set; }
        public float focalLength
        {
            get => sensorSize.y * 0.5f / Mathf.Tan(fov * 0.5f * Mathf.Deg2Rad);
            set => fov = 2f * Mathf.Atan(sensorSize.y * 0.5f / value) * Mathf.Rad2Deg;
        }
        public GateFitMode gateFit { get; set; } = GateFitMode.Horizontal;
        public bool useJitteredProjectionMatrixForTransparentRendering { get; set; } = true;
        public Matrix4x4 previousViewProjectionMatrix { get; set; } = Matrix4x4.identity;
        public int commandBufferCount => 0;
        public void AddCommandBuffer(CameraEvent evt, CommandBuffer buffer) => Log.NotYet("Camera.AddCommandBuffer");
        public void RemoveCommandBuffer(CameraEvent evt, CommandBuffer buffer) { }
        public void RemoveAllCommandBuffers() { }

        public RenderTexture targetTexture { get => target; set => target = value; }
        public RenderTexture activeTexture => target;
        public Rect rect { get => viewportRect; set => viewportRect = value; }

        /// <summary>The size of what the camera renders into (its target texture or the screen), in pixels.</summary>
        public Vector2Int TargetSize => target != null ? new Vector2Int(target.width, target.height) : new Vector2Int(ScreenState.Width, ScreenState.Height);
        public Rect pixelRect
        {
            get
            {
                var s = TargetSize;
                float x0 = Mathf.Clamp01(viewportRect.xMin), y0 = Mathf.Clamp01(viewportRect.yMin);
                float x1 = Mathf.Clamp01(viewportRect.xMax), y1 = Mathf.Clamp01(viewportRect.yMax);
                return new Rect(x0 * s.x, y0 * s.y, (x1 - x0) * s.x, (y1 - y0) * s.y);
            }
            set
            {
                var s = TargetSize;
                viewportRect = new Rect(value.x / Math.Max(1, s.x), value.y / Math.Max(1, s.y), value.width / Math.Max(1, s.x), value.height / Math.Max(1, s.y));
            }
        }
        public int pixelWidth => Math.Max(1, (int)pixelRect.width);
        public int pixelHeight => Math.Max(1, (int)pixelRect.height);
        public int scaledPixelWidth => pixelWidth;
        public int scaledPixelHeight => pixelHeight;
        public float aspect
        {
            get { if (aspectOverride.HasValue) return aspectOverride.Value; var r = pixelRect; return r.height > 0 ? r.width / r.height : 1f; }
            set => aspectOverride = value;
        }
        public void ResetAspect() => aspectOverride = null;

        // ---- matrices ----
        public Matrix4x4 worldToCameraMatrix
        {
            get => viewOverride ?? CameraMath.ViewMatrix(transform.position, transform.rotation);
            set => viewOverride = value;
        }
        public void ResetWorldToCameraMatrix() => viewOverride = null;
        public Matrix4x4 cameraToWorldMatrix => worldToCameraMatrix.inverse;
        public Matrix4x4 projectionMatrix
        {
            get => projOverride ?? CameraMath.Projection(ortho, fov, orthoSize, aspect, near, far);
            set { projOverride = value; }
        }
        public bool hasCustomProjection => projOverride.HasValue;
        public void ResetProjectionMatrix() { projOverride = null; nonJitteredOverride = null; }
        public Matrix4x4 nonJitteredProjectionMatrix
        {
            get => nonJitteredOverride ?? projectionMatrix;
            set => nonJitteredOverride = value;
        }
        public Matrix4x4 cullingMatrix
        {
            get => cullingOverride ?? projectionMatrix * worldToCameraMatrix;
            set => cullingOverride = value;
        }
        public void ResetCullingMatrix() => cullingOverride = null;
        public Matrix4x4 GetStereoViewMatrix(StereoscopicEye eye) => worldToCameraMatrix;
        public Matrix4x4 GetStereoProjectionMatrix(StereoscopicEye eye) => projectionMatrix;
        public Matrix4x4 GetStereoNonJitteredProjectionMatrix(StereoscopicEye eye) => nonJitteredProjectionMatrix;
        public void SetStereoViewMatrix(StereoscopicEye eye, Matrix4x4 m) => Log.NotYet("Camera.SetStereoViewMatrix");
        public void SetStereoProjectionMatrix(StereoscopicEye eye, Matrix4x4 m) => Log.NotYet("Camera.SetStereoProjectionMatrix");
        public void ResetStereoProjectionMatrices() { }
        public void ResetStereoViewMatrices() { }
        public Matrix4x4 GetGPUProjectionMatrix(bool renderIntoTexture) => GL.GetGPUProjectionMatrix(projectionMatrix, renderIntoTexture);

        public float GetGateFittedFieldOfView() => fov;
        public Vector2 GetGateFittedLensShift() => lensShift;
        public static float FocalLengthToFieldOfView(float focalLength, Vector2 sensorSize) => 2f * Mathf.Atan(sensorSize.y * 0.5f / focalLength) * Mathf.Rad2Deg;
        public static float FieldOfViewToFocalLength(float fieldOfView, float sensorSize) => sensorSize * 0.5f / Mathf.Tan(fieldOfView * 0.5f * Mathf.Deg2Rad);
        public static float VerticalToHorizontalFieldOfView(float v, float aspectRatio) => 2f * Mathf.Atan(Mathf.Tan(v * 0.5f * Mathf.Deg2Rad) * aspectRatio) * Mathf.Rad2Deg;
        public static float HorizontalToVerticalFieldOfView(float h, float aspectRatio) => 2f * Mathf.Atan(Mathf.Tan(h * 0.5f * Mathf.Deg2Rad) / aspectRatio) * Mathf.Rad2Deg;

        // ---- conversions ----
        public Vector3 WorldToViewportPoint(Vector3 position) => CameraMath.WorldToViewport(worldToCameraMatrix, projectionMatrix, position);
        public Vector3 WorldToViewportPoint(Vector3 position, MonoOrStereoscopicEye eye) => WorldToViewportPoint(position);
        public Vector3 ViewportToScreenPoint(Vector3 p) { var r = pixelRect; return new Vector3(r.x + p.x * r.width, r.y + p.y * r.height, p.z); }
        public Vector3 ScreenToViewportPoint(Vector3 p) { var r = pixelRect; return new Vector3((p.x - r.x) / Math.Max(1e-6f, r.width), (p.y - r.y) / Math.Max(1e-6f, r.height), p.z); }
        public Vector3 WorldToScreenPoint(Vector3 position) => ViewportToScreenPoint(WorldToViewportPoint(position));
        public Vector3 WorldToScreenPoint(Vector3 position, MonoOrStereoscopicEye eye) => WorldToScreenPoint(position);
        public Vector3 ViewportToWorldPoint(Vector3 position) => CameraMath.ViewportToWorld(worldToCameraMatrix, projectionMatrix, position);
        public Vector3 ViewportToWorldPoint(Vector3 position, MonoOrStereoscopicEye eye) => ViewportToWorldPoint(position);
        public Vector3 ScreenToWorldPoint(Vector3 position) => ViewportToWorldPoint(ScreenToViewportPoint(position));
        public Vector3 ScreenToWorldPoint(Vector3 position, MonoOrStereoscopicEye eye) => ScreenToWorldPoint(position);
        public Ray ViewportPointToRay(Vector3 pos) => CameraMath.ViewportRay(worldToCameraMatrix, projectionMatrix, pos);
        public Ray ViewportPointToRay(Vector3 pos, MonoOrStereoscopicEye eye) => ViewportPointToRay(pos);
        public Ray ScreenPointToRay(Vector3 pos) => ViewportPointToRay(ScreenToViewportPoint(pos));
        public Ray ScreenPointToRay(Vector3 pos, MonoOrStereoscopicEye eye) => ScreenPointToRay(pos);

        public void CalculateFrustumCorners(Rect viewport, float z, MonoOrStereoscopicEye eye, Vector3[] outCorners)
        {
            if (outCorners == null || outCorners.Length < 4) throw new ArgumentException("outCorners needs 4 elements");
            var proj = projectionMatrix;
            var corners = new[] { new Vector2(viewport.xMin, viewport.yMin), new Vector2(viewport.xMin, viewport.yMax), new Vector2(viewport.xMax, viewport.yMax), new Vector2(viewport.xMax, viewport.yMin) };
            for (int i = 0; i < 4; i++)
            {
                // camera-space (Unity's camera local space looks down +Z; outCorners are in that space)
                var vp = CameraMath.ViewportToWorld(Matrix4x4.identity, proj, new Vector3(corners[i].x, corners[i].y, z));
                outCorners[i] = new Vector3(vp.x, vp.y, -vp.z);
            }
        }

        // ---- rendering ----
        public void Render()
        {
            if (RenderHook != null) RenderHook(this);
            else Log.NotYet("Camera.Render");
        }
        public void RenderWithShader(Shader shader, string replacementTag) => Render();
        public void SetReplacementShader(Shader shader, string replacementTag) => Log.NotYet("Camera.SetReplacementShader");
        public void ResetReplacementShader() { }
        public bool RenderToCubemap(Cubemap cubemap) { Log.NotYet("Camera.RenderToCubemap"); return false; }
        public void CopyFrom(Camera other)
        {
            if (other == null) return;
            fov = other.fov; near = other.near; far = other.far; ortho = other.ortho; orthoSize = other.orthoSize; depthValue = other.depthValue;
            aspectOverride = other.aspectOverride; viewportRect = other.viewportRect; target = other.target;
            clearFlags = other.clearFlags; backgroundColor = other.backgroundColor; cullingMask = other.cullingMask; cameraType = other.cameraType;
            allowHDR = other.allowHDR; allowMSAA = other.allowMSAA;
            if (transform != null && other.transform != null) transform.SetPositionAndRotation(other.transform.position, other.transform.rotation);
        }

        // ---- statics ----
        static Camera current0;
        public static Camera current { get => current0; set => current0 = value; }
        /// <summary>The first enabled camera tagged "MainCamera" (Unity's rule).</summary>
        public static Camera main
        {
            get
            {
                var list = RenderWorld.Cameras;
                for (int i = 0; i < list.Count; i++)
                {
                    var c = list[i];
                    if (c.go != null && c.go.tagValue == "MainCamera") return c;
                }
                return null;
            }
        }
        public static int allCamerasCount => RenderWorld.Cameras.Count;
        public static Camera[] allCameras => RenderWorld.Cameras.ToArray();
        public static int GetAllCameras(Camera[] cameras)
        {
            int n = Math.Min(cameras.Length, RenderWorld.Cameras.Count);
            for (int i = 0; i < n; i++) cameras[i] = RenderWorld.Cameras[i];
            return n;
        }

        public enum StereoscopicEye { Left, Right }
        public enum MonoOrStereoscopicEye { Left, Right, Mono }
        public enum GateFitMode { Vertical = 1, Horizontal = 2, Fill = 3, Overscan = 4, None = 0 }
        public enum FieldOfViewAxis { Vertical, Horizontal }
    }

    public sealed class Cubemap : Texture
    {
        public Cubemap(int width, TextureFormat format, bool mipChain) { widthValue = heightValue = width; }
        public override TextureDimension dimension { get => TextureDimension.Cube; set { } }
    }

    public static class GL
    {
        public const int TRIANGLES = 4, TRIANGLE_STRIP = 5, QUADS = 7, LINES = 1, LINE_STRIP = 2;
        public static bool sRGBWrite { get; set; }
        public static bool invertCulling { get; set; }
        public static bool wireframe { get; set; }
        /// <summary>Unity's GL.GetGPUProjectionMatrix for D3D-style APIs: depth 1..0 (reversed Z) and, into a texture, Y flipped.</summary>
        public static Matrix4x4 GetGPUProjectionMatrix(Matrix4x4 proj, bool renderIntoTexture)
        {
            // z' = 0.5 * (w - z): maps GL's -1..1 to reversed 1..0
            var r = proj;
            r.m20 = 0.5f * (proj.m30 - proj.m20); r.m21 = 0.5f * (proj.m31 - proj.m21);
            r.m22 = 0.5f * (proj.m32 - proj.m22); r.m23 = 0.5f * (proj.m33 - proj.m23);
            if (renderIntoTexture) { r.m10 = -r.m10; r.m11 = -r.m11; r.m12 = -r.m12; r.m13 = -r.m13; }
            return r;
        }
        public static void Clear(bool clearDepth, bool clearColor, Color backgroundColor) => Log.NotYet("GL.Clear");
        public static void Clear(bool clearDepth, bool clearColor, Color backgroundColor, float depth) => Log.NotYet("GL.Clear");
        public static void PushMatrix() { }
        public static void PopMatrix() { }
        public static void LoadOrtho() { }
        public static void LoadIdentity() { }
        public static void LoadProjectionMatrix(Matrix4x4 m) { }
        public static void Begin(int mode) => Log.NotYet("GL immediate mode");
        public static void End() { }
        public static void Vertex3(float x, float y, float z) { }
        public static void Vertex(Vector3 v) { }
        public static void Color(Color c) { }
        public static void TexCoord2(float x, float y) { }
        public static void Viewport(Rect r) { }
        public static void Flush() { }
        public static void IssuePluginEvent(IntPtr callback, int eventID) { }
    }
}
