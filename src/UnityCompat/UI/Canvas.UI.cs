using Kettle;
using System;
using System.Collections.Generic;
using Kettle.Compat;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace UnityEngine
{
    public enum RenderMode { ScreenSpaceOverlay = 0, ScreenSpaceCamera = 1, WorldSpace = 2 }

    [Flags]
    public enum AdditionalCanvasShaderChannels { None = 0, TexCoord1 = 1, TexCoord2 = 2, TexCoord3 = 4, Normal = 8, Tangent = 16 }

    public enum StandaloneRenderResize { Enabled = 0, Disabled = 1 }

    /// <summary>
    /// A canvas. Root canvases drive their RectTransform (screen size / scaleFactor for the screen-space modes);
    /// <see cref="UIWorld"/> turns each into a draw list once per frame.
    /// </summary>
    [RequireComponent(typeof(RectTransform))]
    public sealed partial class Canvas
    {
        public delegate void WillRenderCanvases();
        public static event WillRenderCanvases preWillRenderCanvases;
        public static event WillRenderCanvases willRenderCanvases;

        [SerializeField] internal RenderMode m_RenderMode = RenderMode.ScreenSpaceOverlay;
        [SerializeField] internal Camera m_Camera;
        [SerializeField] internal float m_PlaneDistance = 100f;
        [SerializeField] internal bool m_PixelPerfect;
        [SerializeField] internal bool m_OverrideSorting;
        [SerializeField] internal int m_SortingOrder;
        [SerializeField] internal int m_SortingLayerID;
        [SerializeField] internal int m_TargetDisplay;
        [SerializeField] internal AdditionalCanvasShaderChannels m_AdditionalShaderChannelsFlag;
        [SerializeField] internal bool m_VertexColorAlwaysGammaSpace;
        internal float m_ScaleFactor = 1f;
        internal float m_ReferencePixelsPerUnit = 100f;
        internal float m_DynamicPixelsPerUnit = 1f;
        internal int renderOrderValue;

        public RenderMode renderMode { get => m_RenderMode; set { if (m_RenderMode == value) return; m_RenderMode = value; HierarchyChanged(); } }
        public bool isRootCanvas => FindParentCanvas(transform?.parentRef) == null;
        public Rect pixelRect => new Rect(0, 0, UIScreen.Width, UIScreen.Height);
        public float scaleFactor
        {
            get => m_ScaleFactor;
            set
            {
                value = Mathf.Max(0.0001f, value);
                if (m_ScaleFactor == value) return;
                m_ScaleFactor = value;
                if (isRootCanvas) DriveRoot();
            }
        }
        public float referencePixelsPerUnit { get => m_ReferencePixelsPerUnit; set => m_ReferencePixelsPerUnit = value; }
        public bool overridePixelPerfect { get; set; }
        public bool vertexColorAlwaysGammaSpace { get => m_VertexColorAlwaysGammaSpace; set => m_VertexColorAlwaysGammaSpace = value; }
        public bool pixelPerfect { get => m_PixelPerfect; set => m_PixelPerfect = value; }
        public float planeDistance { get => m_PlaneDistance; set => m_PlaneDistance = value; }
        public int renderOrder => renderOrderValue;
        public bool overrideSorting { get => m_OverrideSorting; set { if (m_OverrideSorting == value) return; m_OverrideSorting = value; UIWorld.MarkHierarchyDirty(); } }
        public int sortingOrder { get => m_SortingOrder; set { m_SortingOrder = value; UIWorld.MarkHierarchyDirty(); } }
        public int targetDisplay { get => m_TargetDisplay; set => m_TargetDisplay = value; }
        public int sortingLayerID { get => m_SortingLayerID; set => m_SortingLayerID = value; }
        public int cachedSortingLayerValue => m_SortingLayerID;
        public AdditionalCanvasShaderChannels additionalShaderChannels { get => m_AdditionalShaderChannelsFlag; set => m_AdditionalShaderChannelsFlag = value; }
        public string sortingLayerName { get => "Default"; set { } }
        public Canvas rootCanvas
        {
            get
            {
                Canvas root = this;
                for (var c = FindParentCanvas(transform?.parentRef); c != null; c = FindParentCanvas(c.transform.parentRef)) root = c;
                return root;
            }
        }
        public Vector2 renderingDisplaySize => new Vector2(UIScreen.Width, UIScreen.Height);
        public float normalizedSortingGridSize { get; set; } = 0.1f;
        public Camera worldCamera { get => m_Camera; set { m_Camera = value; } }
        public static Vector2 GetRenderingDisplaySize(int displayIndex) => new Vector2(UIScreen.Width, UIScreen.Height);
        public StandaloneRenderResize updateRectTransformForStandalone { get; set; }

        /// <summary>The camera the canvas draws with: null for overlay (and camera mode without a camera).</summary>
        internal Camera EffectiveCamera => m_RenderMode == RenderMode.ScreenSpaceOverlay ? null : m_Camera;
        internal bool DrawsAsOverlay => m_RenderMode == RenderMode.ScreenSpaceOverlay || (m_RenderMode == RenderMode.ScreenSpaceCamera && m_Camera == null);

        public static void ForceUpdateCanvases() => UIWorld.ForceUpdateCanvases();
        /// <summary>null = the renderer's built-in UI/Default material.</summary>
        public static Material GetDefaultCanvasMaterial() => null;
        public static Material GetETC1SupportedCanvasMaterial() => null;
        [Obsolete] public static Material GetDefaultCanvasTextMaterial() => null;

        internal static void RaiseWillRender()
        {
            preWillRenderCanvases?.Invoke();
        }
        internal static void RaiseWillRenderUser()
        {
            if (willRenderCanvases == null) return;
            try { willRenderCanvases(); }
            catch (Exception e) { Log.Exception(e, "Canvas.willRenderCanvases"); }
        }

        internal static Canvas FindParentCanvas(Transform t)
        {
            for (; t != null; t = t.parentRef)
            {
                var comps = t.go.components;
                for (int i = 0; i < comps.Count; i++)
                    if (comps[i] is Canvas c && c.live) return c;
            }
            return null;
        }
        /// <summary>The nearest enabled canvas on t or its parents.</summary>
        internal static Canvas FindFor(Transform t) => FindParentCanvas(t);

        internal override void OnEngineEnable()
        {
            UIWorld.AddCanvas(this);
            HierarchyChanged();
            if (isRootCanvas) DriveRoot();
        }
        internal override void OnEngineDisable()
        {
            UIWorld.RemoveCanvas(this);
            if (transform is RectTransform rt) rt.ReleaseCanvasDrive();
            HierarchyChanged();
        }
        internal override void OnEngineDestroy() => UIWorld.RemoveCanvas(this);

        void HierarchyChanged()
        {
            UIWorld.MarkHierarchyDirty();
            // tell UIBehaviours below (raycasters etc.)
            if (go != null) SendHierarchyChanged(go.transformRef);
        }
        static void SendHierarchyChanged(Transform t)
        {
            var comps = t.go.components;
            for (int i = 0; i < comps.Count; i++)
                if (comps[i] is UIBehaviour ub && ub.enabledCalled) ub.SendCanvasHierarchyChanged();
            var ch = t.children;
            for (int i = 0; i < ch.Count; i++) SendHierarchyChanged(ch[i]);
        }

        /// <summary>Root canvases: size and place the RectTransform for the render mode (called every frame by UIWorld).</summary>
        internal void DriveRoot()
        {
            if (!(transform is RectTransform rt)) return;
            if (m_RenderMode == RenderMode.WorldSpace) { rt.ReleaseCanvasDrive(); return; }
            float sw = UIScreen.Width, sh = UIScreen.Height;
            float s = m_ScaleFactor;
            var size = new Vector2(sw / s, sh / s);
            rt.m_Pivot = new Vector2(0.5f, 0.5f);
            var cam = m_Camera;
            if (m_RenderMode == RenderMode.ScreenSpaceCamera && cam != null)
            {
                var ct = cam.transform;
                float dist = m_PlaneDistance;
                float frustumH = UIBridge.CameraOrthographic(cam) ? 2f * UIBridge.CameraOrthoSize(cam)
                                : 2f * dist * Mathf.Tan(UIBridge.CameraFov(cam) * 0.5f * Mathf.Deg2Rad);
                var pr = UIBridge.CameraPixelRect(cam);
                float unit = frustumH / Mathf.Max(1f, pr.height) * s;   // world size of one canvas unit
                size = new Vector2(pr.width / s, pr.height / s);
                var worldPos = ct.position + ct.forward * dist;
                var worldRot = ct.rotation;
                var parent = rt.parentRef;
                Vector3 lp = parent == null ? worldPos : parent.InverseTransformPoint(worldPos);
                Quaternion lr = parent == null ? worldRot : Quaternion.Inverse(parent.rotation) * worldRot;
                Vector3 ls = new Vector3(unit, unit, unit);
                if (parent != null) { var ps = parent.lossyScale; ls = new Vector3(unit / NZ(ps.x), unit / NZ(ps.y), unit / NZ(ps.z)); }
                rt.DriveAsCanvasRoot(size, lp, ls, lr);
            }
            else
            {
                var worldPos = new Vector3(sw * 0.5f, sh * 0.5f, 0f);
                var parent = rt.parentRef;
                Vector3 lp = parent == null ? worldPos : parent.InverseTransformPoint(worldPos);
                Quaternion lr = parent == null ? Quaternion.identity : Quaternion.Inverse(parent.rotation);
                Vector3 ls = new Vector3(s, s, s);
                if (parent != null) { var ps = parent.lossyScale; ls = new Vector3(s / NZ(ps.x), s / NZ(ps.y), s / NZ(ps.z)); }
                rt.DriveAsCanvasRoot(size, lp, ls, lr);
            }
        }
        static float NZ(float v) => Mathf.Abs(v) < 1e-8f ? 1e-8f : v;
    }

    /// <summary>Alpha, interactable and raycast blocking for a subtree.</summary>
    [DisallowMultipleComponent]
    public sealed class CanvasGroup : Behaviour, ICanvasRaycastFilter
    {
        [SerializeField] internal float m_Alpha = 1f;
        [SerializeField] internal bool m_Interactable = true;
        [SerializeField] internal bool m_BlocksRaycasts = true;
        [SerializeField] internal bool m_IgnoreParentGroups;

        public float alpha { get => m_Alpha; set { value = Mathf.Clamp01(value); if (m_Alpha == value) return; m_Alpha = value; UIWorld.MarkHierarchyDirty(); } }
        public bool interactable { get => m_Interactable; set { if (m_Interactable == value) return; m_Interactable = value; Changed(); } }
        public bool blocksRaycasts { get => m_BlocksRaycasts; set => m_BlocksRaycasts = value; }
        public bool ignoreParentGroups { get => m_IgnoreParentGroups; set { if (m_IgnoreParentGroups == value) return; m_IgnoreParentGroups = value; Changed(); } }
        public bool IsRaycastLocationValid(Vector2 sp, Camera eventCamera) => m_BlocksRaycasts;

        internal override void OnEngineEnable() => Changed();
        internal override void OnEngineDisable() => Changed();

        void Changed()
        {
            UIWorld.MarkHierarchyDirty();
            if (go == null) return;
            Notify(go.transformRef);
        }
        static void Notify(Transform t)
        {
            var comps = t.go.components;
            for (int i = 0; i < comps.Count; i++)
            {
                if (comps[i] is UIBehaviour ub && ub.enabledCalled) { try { ub.SendCanvasGroupChanged(); } catch (Exception e) { Log.Exception(e, "OnCanvasGroupChanged"); } }
                else if (comps[i] is MonoBehaviour mb && mb.enabledCalled && mb.messages?.OnCanvasGroupChanged != null) Lifecycle.Call(mb, mb.messages.OnCanvasGroupChanged);
            }
            var ch = t.children;
            for (int i = 0; i < ch.Count; i++) Notify(ch[i]);
        }

        /// <summary>Alpha product of the groups from t upward (stopping after an ignoreParentGroups group).</summary>
        internal static float InheritedAlpha(Transform t)
        {
            float a = 1f;
            for (; t != null; t = t.parentRef)
            {
                var comps = t.go.components;
                bool stop = false;
                for (int i = 0; i < comps.Count; i++)
                    if (comps[i] is CanvasGroup g && g.live) { a *= g.m_Alpha; if (g.m_IgnoreParentGroups) stop = true; }
                if (stop) break;
            }
            return a;
        }

        /// <summary>Selectable's check: every group up to (and including) the first ignoreParentGroups one must be interactable.</summary>
        internal static bool AllowsInteraction(Transform t)
        {
            for (; t != null; t = t.parentRef)
            {
                var comps = t.go.components;
                bool stop = false;
                for (int i = 0; i < comps.Count; i++)
                    if (comps[i] is CanvasGroup g && g.live)
                    {
                        if (!g.m_Interactable) return false;
                        if (g.m_IgnoreParentGroups) stop = true;
                    }
                if (stop) break;
            }
            return true;
        }
    }

    /// <summary>
    /// Per-graphic render state (colour, alpha, cull). In Unity it holds the mesh too; here the mesh lives on the
    /// Graphic and UIWorld batches it.
    /// </summary>
    [DisallowMultipleComponent]
    public sealed class CanvasRenderer : Component
    {
        internal Color m_Color = Color.white;
        internal bool m_Cull;
        internal Material m_Material;
        internal Texture m_Texture;
        internal bool m_HasRectClipping;
        internal Rect m_ClipRect;

        public bool hasPopInstruction { get; set; }
        public int materialCount { get; set; } = 1;
        public int popMaterialCount { get; set; }
        public int absoluteDepth => -1;
        public bool hasMoved => false;
        public bool cullTransparentMesh { get; set; }
        public bool hasRectClipping => m_HasRectClipping;
        public int relativeDepth => -1;
        public bool cull { get => m_Cull; set { if (m_Cull == value) return; m_Cull = value; UIWorld.MarkHierarchyDirty(); } }
        public Vector2 clippingSoftness { get; set; }

        public void SetColor(Color color) { if (m_Color == color) return; m_Color = color; UIWorld.MarkHierarchyDirty(); }
        public Color GetColor() => m_Color;
        public void SetAlpha(float alpha) { if (m_Color.a == alpha) return; m_Color.a = alpha; UIWorld.MarkHierarchyDirty(); }
        public float GetAlpha() => m_Color.a;
        public float GetInheritedAlpha() => m_Color.a * CanvasGroup.InheritedAlpha(transform);
        public void EnableRectClipping(Rect rect) { m_HasRectClipping = true; m_ClipRect = rect; }
        public void DisableRectClipping() => m_HasRectClipping = false;
        public void SetMaterial(Material material, int index) => m_Material = material;
        public void SetMaterial(Material material, Texture texture) { m_Material = material; m_Texture = texture; }
        public Material GetMaterial() => m_Material;
        public Material GetMaterial(int index) => m_Material;
        public void SetPopMaterial(Material material, int index) { }
        public Material GetPopMaterial(int index) => null;
        public void SetTexture(Texture texture) => m_Texture = texture;
        public void SetAlphaTexture(Texture texture) { }
        public void SetMesh(Mesh mesh) => Log.NotYet("CanvasRenderer.SetMesh");
        public Mesh GetMesh() => null;
        public void Clear() { UIWorld.MarkHierarchyDirty(); }
    }
}
