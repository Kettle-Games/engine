using Kettle;
using System;
using System.Collections.Generic;
using Kettle.Compat;
using UnityEngine.EventSystems;

namespace UnityEngine
{
    /// <summary>Screen ↔ RectTransform conversions. Screen points are pixels, origin bottom-left; a null camera means overlay.</summary>
    public static class RectTransformUtility
    {
        static readonly Vector3[] s_Corners = new Vector3[4];

        public static bool RectangleContainsScreenPoint(RectTransform rect, Vector2 screenPoint) => RectangleContainsScreenPoint(rect, screenPoint, null);
        public static bool RectangleContainsScreenPoint(RectTransform rect, Vector2 screenPoint, Camera cam) => RectangleContainsScreenPoint(rect, screenPoint, cam, Vector4.zero);
        public static bool RectangleContainsScreenPoint(RectTransform rect, Vector2 screenPoint, Camera cam, Vector4 offset)
        {
            if (rect == null) return false;
            if (!ScreenPointToLocalPointInRectangle(rect, screenPoint, cam, out var local)) return false;
            var r = rect.rect;
            // offset: x left, y bottom, z right, w top (positive shrinks, like Graphic.raycastPadding)
            return local.x >= r.xMin + offset.x && local.x <= r.xMax - offset.z && local.y >= r.yMin + offset.y && local.y <= r.yMax - offset.w;
        }

        public static Ray ScreenPointToRay(Camera cam, Vector2 screenPos)
        {
            if (cam != null) return UIBridge.ScreenPointToRay(cam, screenPos);
            var pos = new Vector3(screenPos.x, screenPos.y, -100f);
            return new Ray(pos, Vector3.forward);
        }

        public static bool ScreenPointToWorldPointInRectangle(RectTransform rect, Vector2 screenPoint, Camera cam, out Vector3 worldPoint)
        {
            worldPoint = Vector2.zero;
            if (rect == null) return false;
            var ray = ScreenPointToRay(cam, screenPoint);
            var normal = rect.rotation * Vector3.back;
            var plane = new Plane(normal, rect.position);
            float denom = Vector3.Dot(normal, ray.direction);
            if (Mathf.Abs(denom) < 1e-8f) return false;
            float dist = Vector3.Dot(normal, rect.position - ray.origin) / denom;
            if (dist < 0 && cam != null) return false;
            worldPoint = ray.origin + ray.direction * dist;
            return true;
        }

        public static bool ScreenPointToLocalPointInRectangle(RectTransform rect, Vector2 screenPoint, Camera cam, out Vector2 localPoint)
        {
            localPoint = Vector2.zero;
            if (!ScreenPointToWorldPointInRectangle(rect, screenPoint, cam, out var world)) return false;
            localPoint = rect.InverseTransformPoint(world);
            return true;
        }

        public static Vector2 WorldToScreenPoint(Camera cam, Vector3 worldPoint)
        {
            if (cam == null) return new Vector2(worldPoint.x, worldPoint.y);
            return UIBridge.WorldToScreenPoint(cam, worldPoint);
        }

        public static Bounds CalculateRelativeRectTransformBounds(Transform root, Transform child)
        {
            var rects = child.GetComponentsInChildren<RectTransform>(false);
            if (rects.Length == 0) return new Bounds(Vector3.zero, Vector3.zero);
            var vMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            var vMax = new Vector3(float.MinValue, float.MinValue, float.MinValue);
            var toLocal = root.worldToLocalMatrix;
            foreach (var r in rects)
            {
                r.GetWorldCorners(s_Corners);
                for (int j = 0; j < 4; j++)
                {
                    var v = toLocal.MultiplyPoint3x4(s_Corners[j]);
                    vMin = Vector3.Min(v, vMin); vMax = Vector3.Max(v, vMax);
                }
            }
            var b = new Bounds(vMin, Vector3.zero);
            b.Encapsulate(vMax);
            return b;
        }
        public static Bounds CalculateRelativeRectTransformBounds(Transform trans) => CalculateRelativeRectTransformBounds(trans, trans);

        public static void FlipLayoutOnAxis(RectTransform rect, int axis, bool keepPositioning, bool recursive)
        {
            if (rect == null) return;
            if (recursive) for (int i = 0; i < rect.childCount; i++) if (rect.GetChild(i) is RectTransform c) FlipLayoutOnAxis(c, axis, false, true);
            var pivot = rect.pivot; pivot[axis] = 1f - pivot[axis]; rect.pivot = pivot;
            if (keepPositioning) return;
            var ap = rect.anchoredPosition; ap[axis] = -ap[axis]; rect.anchoredPosition = ap;
            var amin = rect.anchorMin; var amax = rect.anchorMax;
            float temp = amin[axis]; amin[axis] = 1 - amax[axis]; amax[axis] = 1 - temp;
            rect.anchorMin = amin; rect.anchorMax = amax;
        }
        public static void FlipLayoutAxes(RectTransform rect, bool keepPositioning, bool recursive)
        {
            if (rect == null) return;
            if (recursive) for (int i = 0; i < rect.childCount; i++) if (rect.GetChild(i) is RectTransform c) FlipLayoutAxes(c, false, true);
            rect.pivot = Swap(rect.pivot);
            rect.sizeDelta = Swap(rect.sizeDelta);
            if (keepPositioning) return;
            rect.anchoredPosition = Swap(rect.anchoredPosition);
            rect.anchorMin = Swap(rect.anchorMin);
            rect.anchorMax = Swap(rect.anchorMax);
        }
        static Vector2 Swap(Vector2 v) => new Vector2(v.y, v.x);

        public static Vector2 PixelAdjustPoint(Vector2 point, Transform elementTransform, Canvas canvas)
        {
            if (canvas == null) return point;
            var world = elementTransform.TransformPoint(point);
            var root = canvas.rootCanvas.transform;
            var local = root.InverseTransformPoint(world);
            float s = canvas.rootCanvas.scaleFactor;
            local.x = Mathf.Round(local.x * s) / s; local.y = Mathf.Round(local.y * s) / s;
            return elementTransform.InverseTransformPoint(root.TransformPoint(local));
        }
        public static Rect PixelAdjustRect(RectTransform rectTransform, Canvas canvas)
        {
            var r = rectTransform.rect;
            if (canvas == null) return r;
            var min = PixelAdjustPoint(r.min, rectTransform, canvas);
            var max = PixelAdjustPoint(r.max, rectTransform, canvas);
            return Rect.MinMaxRect(min.x, min.y, max.x, max.y);
        }
    }
}

namespace UnityEngine.UI
{
    // ------------------------------------------------------------------ CanvasScaler
    [RequireComponent(typeof(Canvas))]
    [ExecuteAlways]
    [DisallowMultipleComponent]
    public class CanvasScaler : UIBehaviour
    {
        public enum ScaleMode { ConstantPixelSize, ScaleWithScreenSize, ConstantPhysicalSize }
        public enum ScreenMatchMode { MatchWidthOrHeight = 0, Expand = 1, Shrink = 2 }
        public enum Unit { Centimeters, Millimeters, Inches, Points, Picas }

        [SerializeField] ScaleMode m_UiScaleMode = ScaleMode.ConstantPixelSize;
        [SerializeField] protected float m_ReferencePixelsPerUnit = 100;
        [SerializeField] protected float m_ScaleFactor = 1;
        [SerializeField] protected Vector2 m_ReferenceResolution = new Vector2(800, 600);
        [SerializeField] protected ScreenMatchMode m_ScreenMatchMode = ScreenMatchMode.MatchWidthOrHeight;
        [Range(0, 1)] [SerializeField] protected float m_MatchWidthOrHeight = 0;
        [SerializeField] protected Unit m_PhysicalUnit = Unit.Points;
        [SerializeField] protected float m_FallbackScreenDPI = 96;
        [SerializeField] protected float m_DefaultSpriteDPI = 96;
        [SerializeField] protected float m_DynamicPixelsPerUnit = 1;
        [SerializeField] protected bool m_PresetInfoIsWorld = false;
        [NonSerialized] Canvas m_Canvas;

        public ScaleMode uiScaleMode { get => m_UiScaleMode; set => m_UiScaleMode = value; }
        public float referencePixelsPerUnit { get => m_ReferencePixelsPerUnit; set => m_ReferencePixelsPerUnit = value; }
        public float scaleFactor { get => m_ScaleFactor; set => m_ScaleFactor = Mathf.Max(0.01f, value); }
        public Vector2 referenceResolution
        {
            get => m_ReferenceResolution;
            set
            {
                m_ReferenceResolution = value;
                const float k = 0.00001f;
                if (m_ReferenceResolution.x > -k && m_ReferenceResolution.x < k) m_ReferenceResolution.x = k * Mathf.Sign(m_ReferenceResolution.x);
                if (m_ReferenceResolution.y > -k && m_ReferenceResolution.y < k) m_ReferenceResolution.y = k * Mathf.Sign(m_ReferenceResolution.y);
            }
        }
        public ScreenMatchMode screenMatchMode { get => m_ScreenMatchMode; set => m_ScreenMatchMode = value; }
        public float matchWidthOrHeight { get => m_MatchWidthOrHeight; set => m_MatchWidthOrHeight = value; }
        public Unit physicalUnit { get => m_PhysicalUnit; set => m_PhysicalUnit = value; }
        public float fallbackScreenDPI { get => m_FallbackScreenDPI; set => m_FallbackScreenDPI = value; }
        public float defaultSpriteDPI { get => m_DefaultSpriteDPI; set => m_DefaultSpriteDPI = Mathf.Max(1, value); }
        public float dynamicPixelsPerUnit { get => m_DynamicPixelsPerUnit; set => m_DynamicPixelsPerUnit = value; }

        Canvas canvasRef => m_Canvas ??= GetComponent<Canvas>();

        protected override void OnEnable() { base.OnEnable(); m_Canvas = GetComponent<Canvas>(); HandleNow(); }
        protected override void OnDisable() { if (canvasRef != null) { canvasRef.scaleFactor = 1; canvasRef.referencePixelsPerUnit = 100; } base.OnDisable(); }
        protected virtual void Update() => HandleNow();

        internal void HandleNow()
        {
            var c = canvasRef;
            if (c == null || !c.isRootCanvas) return;
            if (c.renderMode == RenderMode.WorldSpace) { HandleWorldCanvas(); return; }
            switch (m_UiScaleMode)
            {
                case ScaleMode.ConstantPixelSize: HandleConstantPixelSize(); break;
                case ScaleMode.ScaleWithScreenSize: HandleScaleWithScreenSize(); break;
                case ScaleMode.ConstantPhysicalSize: HandleConstantPhysicalSize(); break;
            }
        }
        protected virtual void Handle() => HandleNow();

        protected virtual void HandleWorldCanvas()
        {
            SetScaleFactor(m_DynamicPixelsPerUnit);
            SetReferencePixelsPerUnit(m_ReferencePixelsPerUnit);
        }
        protected virtual void HandleConstantPixelSize()
        {
            SetScaleFactor(m_ScaleFactor);
            SetReferencePixelsPerUnit(m_ReferencePixelsPerUnit);
        }
        protected virtual void HandleScaleWithScreenSize()
        {
            var screenSize = new Vector2(UIScreen.Width, UIScreen.Height);
            float scale = 0;
            switch (m_ScreenMatchMode)
            {
                case ScreenMatchMode.MatchWidthOrHeight:
                    {
                        float logWidth = Mathf.Log(screenSize.x / m_ReferenceResolution.x, 2);
                        float logHeight = Mathf.Log(screenSize.y / m_ReferenceResolution.y, 2);
                        float logWeightedAverage = Mathf.Lerp(logWidth, logHeight, m_MatchWidthOrHeight);
                        scale = Mathf.Pow(2, logWeightedAverage);
                        break;
                    }
                case ScreenMatchMode.Expand: scale = Mathf.Min(screenSize.x / m_ReferenceResolution.x, screenSize.y / m_ReferenceResolution.y); break;
                case ScreenMatchMode.Shrink: scale = Mathf.Max(screenSize.x / m_ReferenceResolution.x, screenSize.y / m_ReferenceResolution.y); break;
            }
            SetScaleFactor(scale);
            SetReferencePixelsPerUnit(m_ReferencePixelsPerUnit);
        }
        protected virtual void HandleConstantPhysicalSize()
        {
            float dpi = m_FallbackScreenDPI;
            float targetDPI = 1;
            switch (m_PhysicalUnit)
            {
                case Unit.Centimeters: targetDPI = 2.54f; break;
                case Unit.Millimeters: targetDPI = 25.4f; break;
                case Unit.Inches: targetDPI = 1; break;
                case Unit.Points: targetDPI = 72; break;
                case Unit.Picas: targetDPI = 6; break;
            }
            SetScaleFactor(dpi / targetDPI);
            SetReferencePixelsPerUnit(m_ReferencePixelsPerUnit * targetDPI / m_DefaultSpriteDPI);
        }
        protected void SetScaleFactor(float scaleFactor) { if (canvasRef != null && scaleFactor > 0 && !float.IsInfinity(scaleFactor)) canvasRef.scaleFactor = scaleFactor; }
        protected void SetReferencePixelsPerUnit(float rppu) { if (canvasRef != null) canvasRef.referencePixelsPerUnit = rppu; }
    }

    // ------------------------------------------------------------------ GraphicRaycaster
    [AddComponentMenu("Event/Graphic Raycaster")]
    [RequireComponent(typeof(Canvas))]
    public class GraphicRaycaster : BaseRaycaster
    {
        public enum BlockingObjects { None = 0, TwoD = 1, ThreeD = 2, All = 3 }

        [SerializeField] bool m_IgnoreReversedGraphics = true;
        [SerializeField] protected BlockingObjects m_BlockingObjects = BlockingObjects.None;
        [SerializeField] protected LayerMask m_BlockingMask = -1;
        [NonSerialized] Canvas m_Canvas;
        [NonSerialized] readonly List<Graphic> m_Hits = new List<Graphic>();
        static readonly Comparison<Graphic> s_DepthDesc = (a, b) => b.depth.CompareTo(a.depth);

        public bool ignoreReversedGraphics { get => m_IgnoreReversedGraphics; set => m_IgnoreReversedGraphics = value; }
        public BlockingObjects blockingObjects { get => m_BlockingObjects; set => m_BlockingObjects = value; }
        public LayerMask blockingMask { get => m_BlockingMask; set => m_BlockingMask = value; }

        Canvas canvas => m_Canvas != null ? m_Canvas : (m_Canvas = GetComponent<Canvas>());

        public override int sortOrderPriority => canvas != null && canvas.DrawsAsOverlay ? canvas.sortingOrder : base.sortOrderPriority;
        public override int renderOrderPriority => canvas != null && canvas.DrawsAsOverlay ? canvas.rootCanvas.renderOrder : base.renderOrderPriority;
        public override Camera eventCamera
        {
            get
            {
                var c = canvas;
                if (c == null || c.DrawsAsOverlay) return null;
                return c.worldCamera != null ? c.worldCamera : UIBridge.MainCamera();
            }
        }

        public override void Raycast(PointerEventData eventData, List<RaycastResult> resultAppendList)
        {
            var c = canvas;
            if (c == null || !c.live) return;
            var drawn = UIWorld.GraphicsDrawnFor(c);
            if (drawn == null || drawn.Count == 0) return;
            var cam = eventCamera;
            var pos = eventData.position;
            if (cam == null)
            {
                if (pos.x < 0 || pos.y < 0 || pos.x > UIScreen.Width || pos.y > UIScreen.Height) return;
            }
            if (m_BlockingObjects != BlockingObjects.None && !c.DrawsAsOverlay) Log.NotYet("GraphicRaycaster.blockingObjects");

            Ray ray = cam != null ? UIBridge.ScreenPointToRay(cam, pos) : default;
            m_Hits.Clear();
            for (int i = 0; i < drawn.Count; i++)
            {
                var g = drawn[i];
                if (g == null || !g.raycastTarget || g.depth == -1) continue;
                if (g.canvas != c) continue;
                var cr = g.canvasRenderer;
                if (cr != null && cr.cull) continue;
                if (!RectTransformUtility.RectangleContainsScreenPoint(g.rectTransform, pos, cam, g.raycastPadding)) continue;
                if (g.Raycast(pos, cam)) m_Hits.Add(g);
            }
            m_Hits.Sort(s_DepthDesc);
            for (int i = 0; i < m_Hits.Count; i++)
            {
                var g = m_Hits[i];
                var gt = g.transform;
                bool append = true;
                if (m_IgnoreReversedGraphics)
                {
                    if (cam == null) append = Vector3.Dot(Vector3.forward, gt.rotation * Vector3.forward) > 0;
                    else
                    {
                        var ct = cam.transform;
                        var camForward = ct.rotation * Vector3.forward * UIBridge.CameraNear(cam);
                        append = Vector3.Dot(gt.position - ct.position - camForward, gt.forward) >= 0;
                    }
                }
                if (!append) continue;
                float distance = 0;
                var fwd = gt.forward;
                if (cam != null && !c.DrawsAsOverlay)
                {
                    distance = Vector3.Dot(fwd, gt.position - ray.origin) / Vector3.Dot(fwd, ray.direction);
                    if (distance < 0) continue;
                }
                resultAppendList.Add(new RaycastResult
                {
                    gameObject = g.gameObject, module = this, distance = distance, screenPosition = pos,
                    index = resultAppendList.Count, depth = g.depth, sortingLayer = c.sortingLayerID, sortingOrder = c.sortingOrder,
                    worldPosition = ray.origin + ray.direction * distance, worldNormal = -fwd,
                });
            }
            m_Hits.Clear();
        }
    }

    // ------------------------------------------------------------------ Mask / RectMask2D
    [AddComponentMenu("UI/Mask", 13)]
    [ExecuteAlways]
    [RequireComponent(typeof(RectTransform))]
    [DisallowMultipleComponent]
    public class Mask : UIBehaviour, ICanvasRaycastFilter, IMaterialModifier
    {
        [NonSerialized] RectTransform m_RectTransform;
        [SerializeField] bool m_ShowMaskGraphic = true;
        [NonSerialized] Graphic m_Graphic;

        public RectTransform rectTransform => m_RectTransform ??= GetComponent<RectTransform>();
        public bool showMaskGraphic { get => m_ShowMaskGraphic; set { if (m_ShowMaskGraphic == value) return; m_ShowMaskGraphic = value; if (graphic != null) graphic.SetMaterialDirty(); } }
        public Graphic graphic => m_Graphic != null ? m_Graphic : (m_Graphic = GetComponent<Graphic>());
        public virtual bool MaskEnabled() => IsActive() && graphic != null;
        [Obsolete] public virtual void OnSiblingGraphicEnabledDisabled() { }
        protected override void OnEnable()
        {
            base.OnEnable();
            if (graphic != null) { graphic.canvasRenderer.hasPopInstruction = true; graphic.SetMaterialDirty(); if (graphic is MaskableGraphic mg) mg.isMaskingGraphic = true; }
        }
        protected override void OnDisable()
        {
            if (graphic != null) { graphic.SetMaterialDirty(); graphic.canvasRenderer.hasPopInstruction = false; if (graphic is MaskableGraphic mg) mg.isMaskingGraphic = false; }
            base.OnDisable();
        }
        public virtual bool IsRaycastLocationValid(Vector2 sp, Camera eventCamera)
        {
            if (!isActiveAndEnabled) return true;
            return RectTransformUtility.RectangleContainsScreenPoint(rectTransform, sp, eventCamera);
        }
        /// <summary>Stencil states are emitted by UIWorld per batch; the material itself is unchanged.</summary>
        public virtual Material GetModifiedMaterial(Material baseMaterial) => baseMaterial;
    }

    [AddComponentMenu("UI/Rect Mask 2D", 14)]
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(RectTransform))]
    public class RectMask2D : UIBehaviour, IClipper, ICanvasRaycastFilter
    {
        [SerializeField] Vector4 m_Padding;
        [SerializeField] Vector2Int m_Softness;
        [NonSerialized] RectTransform m_RectTransform;
        [NonSerialized] internal Rect canvasRectValue;

        public Vector4 padding { get => m_Padding; set { m_Padding = value; } }
        public Vector2Int softness { get => m_Softness; set { m_Softness = new Vector2Int(Mathf.Max(0, value.x), Mathf.Max(0, value.y)); } }
        public Rect canvasRect => canvasRectValue;
        public RectTransform rectTransform => m_RectTransform ??= GetComponent<RectTransform>();

        protected override void OnEnable() { base.OnEnable(); CanvasUpdateRegistry.s_Clippers.Add(this); }
        protected override void OnDisable() { CanvasUpdateRegistry.s_Clippers.Remove(this); base.OnDisable(); }

        public virtual bool IsRaycastLocationValid(Vector2 sp, Camera eventCamera)
        {
            if (!isActiveAndEnabled) return true;
            return RectTransformUtility.RectangleContainsScreenPoint(rectTransform, sp, eventCamera, m_Padding);
        }
        /// <summary>Clipping and culling are computed by UIWorld while it builds the canvas draw.</summary>
        public virtual void PerformClipping() { }
        public void AddClippable(IClippable clippable) { }
        public void RemoveClippable(IClippable clippable) { }
    }
}
