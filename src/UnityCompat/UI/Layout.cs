using Kettle;
using System;
using System.Collections.Generic;
using Kettle.Compat;
using UnityEngine.EventSystems;

namespace UnityEngine
{
    public enum TextAnchor { UpperLeft = 0, UpperCenter = 1, UpperRight = 2, MiddleLeft = 3, MiddleCenter = 4, MiddleRight = 5, LowerLeft = 6, LowerCenter = 7, LowerRight = 8 }

    [Flags]
    public enum DrivenTransformProperties
    {
        None = 0, All = -1, AnchoredPositionX = 2, AnchoredPositionY = 4, AnchoredPositionZ = 8, Rotation = 16,
        ScaleX = 32, ScaleY = 64, ScaleZ = 128, AnchorMinX = 256, AnchorMinY = 512, AnchorMaxX = 1024, AnchorMaxY = 2048,
        SizeDeltaX = 4096, SizeDeltaY = 8192, PivotX = 16384, PivotY = 32768,
        AnchoredPosition = 6, AnchoredPosition3D = 14, Scale = 224, AnchorMin = 768, AnchorMax = 3072, Anchors = 3840, SizeDelta = 12288, Pivot = 49152,
    }

    /// <summary>Editor-only bookkeeping in Unity; nothing to do at runtime.</summary>
    public struct DrivenRectTransformTracker
    {
        public static void StopRecordingUndo() { }
        public static void StartRecordingUndo() { }
        public void Add(Object driver, RectTransform rectTransform, DrivenTransformProperties drivenProperties) { }
        public void Clear() { }
        [Obsolete] public void Clear(bool revertValues) { }
    }
}

namespace UnityEngine.UI
{
    public interface ILayoutElement
    {
        void CalculateLayoutInputHorizontal();
        void CalculateLayoutInputVertical();
        float minWidth { get; }
        float preferredWidth { get; }
        float flexibleWidth { get; }
        float minHeight { get; }
        float preferredHeight { get; }
        float flexibleHeight { get; }
        int layoutPriority { get; }
    }
    public interface ILayoutController { void SetLayoutHorizontal(); void SetLayoutVertical(); }
    public interface ILayoutGroup : ILayoutController { }
    public interface ILayoutSelfController : ILayoutController { }
    public interface ILayoutIgnorer { bool ignoreLayout { get; } }

    // ------------------------------------------------------------------ CanvasUpdateRegistry
    /// <summary>Layout and graphic rebuild queues, flushed by UIWorld before each render (and by ForceUpdateCanvases).</summary>
    public class CanvasUpdateRegistry
    {
        static readonly CanvasUpdateRegistry s_Instance = new CanvasUpdateRegistry();
        public static CanvasUpdateRegistry instance => s_Instance;

        static bool s_PerformingLayout, s_PerformingGraphics;
        static readonly List<ICanvasElement> s_Layout = new List<ICanvasElement>();
        static readonly HashSet<ICanvasElement> s_LayoutSet = new HashSet<ICanvasElement>();
        static readonly List<ICanvasElement> s_Graphic = new List<ICanvasElement>();
        static readonly HashSet<ICanvasElement> s_GraphicSet = new HashSet<ICanvasElement>();
        static readonly List<ICanvasElement> s_Scratch = new List<ICanvasElement>();
        static readonly Comparison<ICanvasElement> s_SortLayout = (a, b) => ParentCount(a.transform).CompareTo(ParentCount(b.transform));
        internal static readonly List<RectMask2D> s_Clippers = new List<RectMask2D>();

        public static void RegisterCanvasElementForLayoutRebuild(ICanvasElement element) => TryRegisterCanvasElementForLayoutRebuild(element);
        public static bool TryRegisterCanvasElementForLayoutRebuild(ICanvasElement element)
        {
            if (element == null || !s_LayoutSet.Add(element)) return false;
            s_Layout.Add(element);
            return true;
        }
        public static void RegisterCanvasElementForGraphicRebuild(ICanvasElement element) => TryRegisterCanvasElementForGraphicRebuild(element);
        public static bool TryRegisterCanvasElementForGraphicRebuild(ICanvasElement element)
        {
            if (element == null || !s_GraphicSet.Add(element)) return false;
            s_Graphic.Add(element);
            return true;
        }
        public static void UnRegisterCanvasElementForRebuild(ICanvasElement element)
        {
            if (element == null) return;
            if (s_LayoutSet.Remove(element)) s_Layout.Remove(element);
            if (s_GraphicSet.Remove(element)) s_Graphic.Remove(element);
        }
        public static void DisableCanvasElementForRebuild(ICanvasElement element) => UnRegisterCanvasElementForRebuild(element);
        public static bool IsRebuildingLayout() => s_PerformingLayout;
        public static bool IsRebuildingGraphics() => s_PerformingGraphics;

        static int ParentCount(Transform t)
        {
            if (t == null) return 0;
            int n = 0;
            for (var p = t.parentRef; p != null; p = p.parentRef) n++;
            return n;
        }

        static bool Valid(ICanvasElement e)
        {
            if (e == null || e.IsDestroyed()) return false;
            if (e is Object o && !o) return false;
            return true;
        }

        internal static void PerformUpdate()
        {
            if (s_PerformingLayout || s_PerformingGraphics) return;
            if (s_Layout.Count > 0)
            {
                s_PerformingLayout = true;
                try
                {
                    // elements queued while rebuilding are handled in further rounds (bounded)
                    for (int round = 0; round < 4 && s_Layout.Count > 0; round++)
                    {
                        s_Scratch.Clear(); s_Scratch.AddRange(s_Layout);
                        s_Layout.Clear(); s_LayoutSet.Clear();
                        for (int i = s_Scratch.Count - 1; i >= 0; i--) if (!Valid(s_Scratch[i])) s_Scratch.RemoveAt(i);
                        s_Scratch.Sort(s_SortLayout);
                        for (int u = (int)CanvasUpdate.Prelayout; u <= (int)CanvasUpdate.PostLayout; u++)
                            for (int i = 0; i < s_Scratch.Count; i++)
                            {
                                try { s_Scratch[i].Rebuild((CanvasUpdate)u); }
                                catch (Exception e) { Log.Exception(e, "layout rebuild of " + SafeName(s_Scratch[i])); }
                            }
                        for (int i = 0; i < s_Scratch.Count; i++) s_Scratch[i].LayoutComplete();
                    }
                }
                finally { s_PerformingLayout = false; s_Scratch.Clear(); }
            }

            for (int i = 0; i < s_Clippers.Count; i++)
                if (s_Clippers[i] != null) s_Clippers[i].PerformClipping();

            if (s_Graphic.Count > 0)
            {
                s_PerformingGraphics = true;
                try
                {
                    s_Scratch.Clear(); s_Scratch.AddRange(s_Graphic);
                    s_Graphic.Clear(); s_GraphicSet.Clear();
                    for (int u = (int)CanvasUpdate.PreRender; u <= (int)CanvasUpdate.LatePreRender; u++)
                        for (int i = 0; i < s_Scratch.Count; i++)
                        {
                            var e = s_Scratch[i];
                            if (!Valid(e)) continue;
                            try { e.Rebuild((CanvasUpdate)u); }
                            catch (Exception ex) { Log.Exception(ex, "graphic rebuild of " + SafeName(e)); }
                        }
                    for (int i = 0; i < s_Scratch.Count; i++) if (Valid(s_Scratch[i])) s_Scratch[i].GraphicUpdateComplete();
                }
                finally { s_PerformingGraphics = false; s_Scratch.Clear(); }
            }
        }

        static string SafeName(ICanvasElement e) { try { return e.transform != null ? e.transform.name : e.ToString(); } catch { return "?"; } }
    }

    // ------------------------------------------------------------------ LayoutRebuilder
    public class LayoutRebuilder : ICanvasElement
    {
        RectTransform m_ToRebuild;
        static readonly Dictionary<RectTransform, LayoutRebuilder> s_ByRoot = new Dictionary<RectTransform, LayoutRebuilder>();
        static readonly Stack<LayoutRebuilder> s_Pool = new Stack<LayoutRebuilder>();
        static readonly Stack<List<Component>> s_ListPool = new Stack<List<Component>>();

        public Transform transform => m_ToRebuild;
        public bool IsDestroyed() => m_ToRebuild == null;
        public override int GetHashCode() => m_ToRebuild != null ? m_ToRebuild.GetHashCode() : 0;
        public override bool Equals(object obj) => obj is LayoutRebuilder lr && ReferenceEquals(lr.m_ToRebuild, m_ToRebuild);
        public override string ToString() => "(Layout Rebuilder for) " + m_ToRebuild;

        static List<Component> RentList() => s_ListPool.Count > 0 ? s_ListPool.Pop() : new List<Component>(8);
        static void ReturnList(List<Component> l) { l.Clear(); s_ListPool.Push(l); }

        public static void ForceRebuildLayoutImmediate(RectTransform layoutRoot)
        {
            if (layoutRoot == null) return;
            var r = new LayoutRebuilder { m_ToRebuild = layoutRoot };
            r.Rebuild(CanvasUpdate.Layout);
        }

        public void Rebuild(CanvasUpdate executing)
        {
            if (executing != CanvasUpdate.Layout || m_ToRebuild == null) return;
            PerformLayoutCalculation(m_ToRebuild, 0);
            PerformLayoutControl(m_ToRebuild, 0);
            PerformLayoutCalculation(m_ToRebuild, 1);
            PerformLayoutControl(m_ToRebuild, 1);
        }

        static void PerformLayoutControl(RectTransform rect, int axis)
        {
            if (rect == null) return;
            var comps = RentList();
            try
            {
                GetActive<ILayoutController>(rect, comps);
                if (comps.Count == 0) return;
                // self-controllers first (they size the rect), then the groups (they place the children)
                for (int i = 0; i < comps.Count; i++)
                    if (comps[i] is ILayoutSelfController sc) { if (axis == 0) sc.SetLayoutHorizontal(); else sc.SetLayoutVertical(); }
                for (int i = 0; i < comps.Count; i++)
                    if (!(comps[i] is ILayoutSelfController) && comps[i] is ILayoutController c) { if (axis == 0) c.SetLayoutHorizontal(); else c.SetLayoutVertical(); }
                var ch = rect.children;
                for (int i = 0; i < ch.Count; i++) PerformLayoutControl(ch[i] as RectTransform, axis);
            }
            finally { ReturnList(comps); }
        }

        static void PerformLayoutCalculation(RectTransform rect, int axis)
        {
            if (rect == null) return;
            var comps = RentList();
            try
            {
                GetActive<ILayoutElement>(rect, comps);
                if (comps.Count > 0 || HasActive<ILayoutGroup>(rect))
                {
                    // children first: a group sums its children's sizes
                    if (HasActive<ILayoutGroup>(rect))
                    {
                        var ch = rect.children;
                        for (int i = 0; i < ch.Count; i++) PerformLayoutCalculation(ch[i] as RectTransform, axis);
                    }
                    for (int i = 0; i < comps.Count; i++)
                    {
                        var e = (ILayoutElement)comps[i];
                        if (axis == 0) e.CalculateLayoutInputHorizontal(); else e.CalculateLayoutInputVertical();
                    }
                }
            }
            finally { ReturnList(comps); }
        }

        internal static void GetActive<T>(RectTransform rect, List<Component> into)
        {
            into.Clear();
            if (rect.go == null || !rect.go.activeInHierarchy) return;
            var comps = rect.go.components;
            for (int i = 0; i < comps.Count; i++)
            {
                var c = comps[i];
                if (!(c is T)) continue;
                if (c is Behaviour b && !b.isActiveAndEnabled) continue;
                into.Add(c);
            }
        }
        internal static bool HasActive<T>(RectTransform rect)
        {
            if (rect == null || rect.go == null || !rect.go.activeInHierarchy) return false;
            var comps = rect.go.components;
            for (int i = 0; i < comps.Count; i++)
            {
                var c = comps[i];
                if (c is T && (!(c is Behaviour b) || b.isActiveAndEnabled)) return true;
            }
            return false;
        }

        public static void MarkLayoutForRebuild(RectTransform rect)
        {
            if (rect == null || rect.go == null) return;
            var layoutRoot = rect;
            while (true)
            {
                var parent = layoutRoot.parentRef as RectTransform;
                if (!HasActive<ILayoutGroup>(parent)) break;
                layoutRoot = parent;
            }
            if (ReferenceEquals(layoutRoot, rect) && !HasActive<ILayoutController>(rect)) return;
            MarkLayoutRootForRebuild(layoutRoot);
        }

        static void MarkLayoutRootForRebuild(RectTransform controller)
        {
            if (controller == null) return;
            if (!s_ByRoot.TryGetValue(controller, out var rebuilder))
            {
                rebuilder = s_Pool.Count > 0 ? s_Pool.Pop() : new LayoutRebuilder();
                rebuilder.m_ToRebuild = controller;
                s_ByRoot[controller] = rebuilder;
            }
            CanvasUpdateRegistry.TryRegisterCanvasElementForLayoutRebuild(rebuilder);
        }

        public void LayoutComplete()
        {
            if (m_ToRebuild != null && s_ByRoot.TryGetValue(m_ToRebuild, out var r) && ReferenceEquals(r, this)) s_ByRoot.Remove(m_ToRebuild);
            m_ToRebuild = null;
            s_Pool.Push(this);
        }
        public void GraphicUpdateComplete() { }
    }

    // ------------------------------------------------------------------ LayoutUtility
    public static class LayoutUtility
    {
        static readonly List<Component> s_List = new List<Component>();

        public static float GetMinSize(RectTransform rect, int axis) => axis == 0 ? GetMinWidth(rect) : GetMinHeight(rect);
        public static float GetPreferredSize(RectTransform rect, int axis) => axis == 0 ? GetPreferredWidth(rect) : GetPreferredHeight(rect);
        public static float GetFlexibleSize(RectTransform rect, int axis) => axis == 0 ? GetFlexibleWidth(rect) : GetFlexibleHeight(rect);
        public static float GetMinWidth(RectTransform rect) => GetLayoutProperty(rect, 0, 0, out _);
        public static float GetPreferredWidth(RectTransform rect) => Mathf.Max(GetLayoutProperty(rect, 0, 0, out _), GetLayoutProperty(rect, 1, 0, out _));
        public static float GetFlexibleWidth(RectTransform rect) => GetLayoutProperty(rect, 2, 0, out _);
        public static float GetMinHeight(RectTransform rect) => GetLayoutProperty(rect, 3, 0, out _);
        public static float GetPreferredHeight(RectTransform rect) => Mathf.Max(GetLayoutProperty(rect, 3, 0, out _), GetLayoutProperty(rect, 4, 0, out _));
        public static float GetFlexibleHeight(RectTransform rect) => GetLayoutProperty(rect, 5, 0, out _);

        public static float GetLayoutProperty(RectTransform rect, Func<ILayoutElement, float> property, float defaultValue)
            => GetLayoutProperty(rect, property, defaultValue, out _);
        public static float GetLayoutProperty(RectTransform rect, Func<ILayoutElement, float> property, float defaultValue, out ILayoutElement source)
        {
            source = null;
            if (rect == null) return 0;
            float min = defaultValue; int maxPriority = int.MinValue;
            var comps = rect.go.components;
            for (int i = 0; i < comps.Count; i++)
            {
                if (!(comps[i] is ILayoutElement e)) continue;
                if (comps[i] is Behaviour b && !b.isActiveAndEnabled) continue;
                int priority = e.layoutPriority;
                if (priority < maxPriority) continue;
                float prop = property(e);
                if (prop < 0) continue;
                if (priority > maxPriority) { min = prop; maxPriority = priority; source = e; }
                else if (prop > min) { min = prop; source = e; }
            }
            return min;
        }

        /// <summary>Allocation-free version for the six standard properties.</summary>
        static float GetLayoutProperty(RectTransform rect, int which, float defaultValue, out ILayoutElement source)
        {
            source = null;
            if (rect == null || rect.go == null) return 0;
            float min = defaultValue; int maxPriority = int.MinValue;
            var comps = rect.go.components;
            for (int i = 0; i < comps.Count; i++)
            {
                if (!(comps[i] is ILayoutElement e)) continue;
                if (comps[i] is Behaviour b && !b.isActiveAndEnabled) continue;
                int priority = e.layoutPriority;
                if (priority < maxPriority) continue;
                float prop = which switch
                {
                    0 => e.minWidth, 1 => e.preferredWidth, 2 => e.flexibleWidth,
                    3 => e.minHeight, 4 => e.preferredHeight, _ => e.flexibleHeight,
                };
                if (prop < 0) continue;
                if (priority > maxPriority) { min = prop; maxPriority = priority; source = e; }
                else if (prop > min) { min = prop; source = e; }
            }
            return min;
        }
    }

    // ------------------------------------------------------------------ LayoutElement
    [ExecuteAlways]
    [RequireComponent(typeof(RectTransform))]
    public class LayoutElement : UIBehaviour, ILayoutElement, ILayoutIgnorer
    {
        [SerializeField] bool m_IgnoreLayout;
        [SerializeField] float m_MinWidth = -1, m_MinHeight = -1, m_PreferredWidth = -1, m_PreferredHeight = -1, m_FlexibleWidth = -1, m_FlexibleHeight = -1;
        [SerializeField] int m_LayoutPriority = 1;

        public virtual bool ignoreLayout { get => m_IgnoreLayout; set { if (m_IgnoreLayout == value) return; m_IgnoreLayout = value; SetDirty(); } }
        public virtual void CalculateLayoutInputHorizontal() { }
        public virtual void CalculateLayoutInputVertical() { }
        public virtual float minWidth { get => m_MinWidth; set { if (m_MinWidth == value) return; m_MinWidth = value; SetDirty(); } }
        public virtual float minHeight { get => m_MinHeight; set { if (m_MinHeight == value) return; m_MinHeight = value; SetDirty(); } }
        public virtual float preferredWidth { get => m_PreferredWidth; set { if (m_PreferredWidth == value) return; m_PreferredWidth = value; SetDirty(); } }
        public virtual float preferredHeight { get => m_PreferredHeight; set { if (m_PreferredHeight == value) return; m_PreferredHeight = value; SetDirty(); } }
        public virtual float flexibleWidth { get => m_FlexibleWidth; set { if (m_FlexibleWidth == value) return; m_FlexibleWidth = value; SetDirty(); } }
        public virtual float flexibleHeight { get => m_FlexibleHeight; set { if (m_FlexibleHeight == value) return; m_FlexibleHeight = value; SetDirty(); } }
        public virtual int layoutPriority { get => m_LayoutPriority; set { if (m_LayoutPriority == value) return; m_LayoutPriority = value; SetDirty(); } }

        protected override void OnEnable() { base.OnEnable(); SetDirty(); }
        protected override void OnTransformParentChanged() { SetDirty(); }
        protected override void OnDisable() { SetDirty(); base.OnDisable(); }
        protected override void OnDidApplyAnimationProperties() { SetDirty(); }
        protected override void OnBeforeTransformParentChanged() { SetDirty(); }
        protected void SetDirty() { if (!IsActive()) return; LayoutRebuilder.MarkLayoutForRebuild(transform as RectTransform); }
    }

    // ------------------------------------------------------------------ LayoutGroup
    [DisallowMultipleComponent]
    [ExecuteAlways]
    [RequireComponent(typeof(RectTransform))]
    public abstract class LayoutGroup : UIBehaviour, ILayoutElement, ILayoutGroup
    {
        [SerializeField] protected RectOffset m_Padding = new RectOffset();
        [SerializeField] protected TextAnchor m_ChildAlignment = TextAnchor.UpperLeft;
        [NonSerialized] RectTransform m_Rect;
        protected DrivenRectTransformTracker m_Tracker;
        Vector2 m_TotalMinSize = Vector2.zero, m_TotalPreferredSize = Vector2.zero, m_TotalFlexibleSize = Vector2.zero;
        [NonSerialized] readonly List<RectTransform> m_RectChildren = new List<RectTransform>();

        public RectOffset padding { get => m_Padding; set { m_Padding = value; SetDirty(); } }
        public TextAnchor childAlignment { get => m_ChildAlignment; set { if (m_ChildAlignment == value) return; m_ChildAlignment = value; SetDirty(); } }
        protected RectTransform rectTransform => m_Rect ??= GetComponent<RectTransform>();
        protected List<RectTransform> rectChildren => m_RectChildren;

        public virtual void CalculateLayoutInputHorizontal()
        {
            m_RectChildren.Clear();
            var ch = rectTransform.children;
            for (int i = 0; i < ch.Count; i++)
            {
                var rect = ch[i] as RectTransform;
                if (rect == null || !rect.go.activeInHierarchy) continue;
                bool ignore = false;
                var comps = rect.go.components;
                for (int c = 0; c < comps.Count; c++)
                    if (comps[c] is ILayoutIgnorer ig && (!(comps[c] is Behaviour b) || b.isActiveAndEnabled) && ig.ignoreLayout) { ignore = true; break; }
                if (!ignore) m_RectChildren.Add(rect);
            }
        }
        public abstract void CalculateLayoutInputVertical();
        public virtual float minWidth => GetTotalMinSize(0);
        public virtual float preferredWidth => GetTotalPreferredSize(0);
        public virtual float flexibleWidth => GetTotalFlexibleSize(0);
        public virtual float minHeight => GetTotalMinSize(1);
        public virtual float preferredHeight => GetTotalPreferredSize(1);
        public virtual float flexibleHeight => GetTotalFlexibleSize(1);
        public virtual int layoutPriority => 0;
        public abstract void SetLayoutHorizontal();
        public abstract void SetLayoutVertical();

        protected LayoutGroup() { m_Padding ??= new RectOffset(); }

        protected override void OnEnable() { base.OnEnable(); SetDirty(); }
        protected override void OnDisable() { LayoutRebuilder.MarkLayoutForRebuild(rectTransform); base.OnDisable(); }
        protected override void OnDidApplyAnimationProperties() { SetDirty(); }

        protected float GetTotalMinSize(int axis) => m_TotalMinSize[axis];
        protected float GetTotalPreferredSize(int axis) => m_TotalPreferredSize[axis];
        protected float GetTotalFlexibleSize(int axis) => m_TotalFlexibleSize[axis];

        protected float GetStartOffset(int axis, float requiredSpaceWithoutPadding)
        {
            float requiredSpace = requiredSpaceWithoutPadding + (axis == 0 ? padding.horizontal : padding.vertical);
            float availableSpace = rectTransform.rect.size[axis];
            float surplusSpace = availableSpace - requiredSpace;
            float alignmentOnAxis = GetAlignmentOnAxis(axis);
            return (axis == 0 ? padding.left : padding.top) + surplusSpace * alignmentOnAxis;
        }
        protected float GetAlignmentOnAxis(int axis) => axis == 0 ? ((int)childAlignment % 3) * 0.5f : ((int)childAlignment / 3) * 0.5f;

        protected void SetLayoutInputForAxis(float totalMin, float totalPreferred, float totalFlexible, int axis)
        {
            m_TotalMinSize[axis] = totalMin;
            m_TotalPreferredSize[axis] = totalPreferred;
            m_TotalFlexibleSize[axis] = totalFlexible;
        }

        protected void SetChildAlongAxis(RectTransform rect, int axis, float pos) => SetChildAlongAxisWithScale(rect, axis, pos, 1f);
        protected void SetChildAlongAxisWithScale(RectTransform rect, int axis, float pos, float scaleFactor)
        {
            if (rect == null) return;
            SetDrivenAnchors(rect);
            var p = rect.anchoredPosition;
            p[axis] = axis == 0 ? pos + rect.sizeDelta[axis] * rect.pivot[axis] * scaleFactor : -pos - rect.sizeDelta[axis] * (1f - rect.pivot[axis]) * scaleFactor;
            rect.anchoredPosition = p;
        }
        protected void SetChildAlongAxis(RectTransform rect, int axis, float pos, float size) => SetChildAlongAxisWithScale(rect, axis, pos, size, 1f);
        protected void SetChildAlongAxisWithScale(RectTransform rect, int axis, float pos, float size, float scaleFactor)
        {
            if (rect == null) return;
            SetDrivenAnchors(rect);
            var sd = rect.sizeDelta; sd[axis] = size; rect.sizeDelta = sd;
            var p = rect.anchoredPosition;
            p[axis] = axis == 0 ? pos + size * rect.pivot[axis] * scaleFactor : -pos - size * (1f - rect.pivot[axis]) * scaleFactor;
            rect.anchoredPosition = p;
        }
        static void SetDrivenAnchors(RectTransform rect)
        {
            if (rect.anchorMin != Vector2.up) rect.anchorMin = Vector2.up;
            if (rect.anchorMax != Vector2.up) rect.anchorMax = Vector2.up;
        }

        bool isRootLayoutGroup
        {
            get
            {
                var parent = transform.parentRef as RectTransform;
                return parent == null || !LayoutRebuilder.HasActive<ILayoutGroup>(parent);
            }
        }
        protected override void OnRectTransformDimensionsChange()
        {
            base.OnRectTransformDimensionsChange();
            if (isRootLayoutGroup) SetDirty();
        }
        protected virtual void OnTransformChildrenChanged() => SetDirty();

        protected void SetProperty<T>(ref T currentValue, T newValue)
        {
            if ((currentValue == null && newValue == null) || (currentValue != null && currentValue.Equals(newValue))) return;
            currentValue = newValue;
            SetDirty();
        }
        protected void SetDirty()
        {
            if (!IsActive()) return;
            LayoutRebuilder.MarkLayoutForRebuild(rectTransform);
        }
    }

    public abstract class HorizontalOrVerticalLayoutGroup : LayoutGroup
    {
        [SerializeField] protected float m_Spacing = 0;
        [SerializeField] protected bool m_ChildForceExpandWidth = true;
        [SerializeField] protected bool m_ChildForceExpandHeight = true;
        [SerializeField] protected bool m_ChildControlWidth = true;
        [SerializeField] protected bool m_ChildControlHeight = true;
        [SerializeField] protected bool m_ChildScaleWidth = false;
        [SerializeField] protected bool m_ChildScaleHeight = false;
        [SerializeField] protected bool m_ReverseArrangement = false;

        public float spacing { get => m_Spacing; set => SetProperty(ref m_Spacing, value); }
        public bool childForceExpandWidth { get => m_ChildForceExpandWidth; set => SetProperty(ref m_ChildForceExpandWidth, value); }
        public bool childForceExpandHeight { get => m_ChildForceExpandHeight; set => SetProperty(ref m_ChildForceExpandHeight, value); }
        public bool childControlWidth { get => m_ChildControlWidth; set => SetProperty(ref m_ChildControlWidth, value); }
        public bool childControlHeight { get => m_ChildControlHeight; set => SetProperty(ref m_ChildControlHeight, value); }
        public bool childScaleWidth { get => m_ChildScaleWidth; set => SetProperty(ref m_ChildScaleWidth, value); }
        public bool childScaleHeight { get => m_ChildScaleHeight; set => SetProperty(ref m_ChildScaleHeight, value); }
        public bool reverseArrangement { get => m_ReverseArrangement; set => SetProperty(ref m_ReverseArrangement, value); }

        protected void CalcAlongAxis(int axis, bool isVertical)
        {
            float combinedPadding = axis == 0 ? padding.horizontal : padding.vertical;
            bool controlSize = axis == 0 ? m_ChildControlWidth : m_ChildControlHeight;
            bool useScale = axis == 0 ? m_ChildScaleWidth : m_ChildScaleHeight;
            bool childForceExpandSize = axis == 0 ? m_ChildForceExpandWidth : m_ChildForceExpandHeight;
            float totalMin = combinedPadding, totalPreferred = combinedPadding, totalFlexible = 0;
            bool alongOtherAxis = isVertical ^ (axis == 1);
            var rc = rectChildren;
            for (int i = 0; i < rc.Count; i++)
            {
                var child = rc[i];
                GetChildSizes(child, axis, controlSize, childForceExpandSize, out float min, out float preferred, out float flexible);
                if (useScale) { float s = child.localScale[axis]; min *= s; preferred *= s; flexible *= s; }
                if (alongOtherAxis)
                {
                    totalMin = Mathf.Max(min + combinedPadding, totalMin);
                    totalPreferred = Mathf.Max(preferred + combinedPadding, totalPreferred);
                    totalFlexible = Mathf.Max(flexible, totalFlexible);
                }
                else
                {
                    totalMin += min + spacing;
                    totalPreferred += preferred + spacing;
                    totalFlexible += flexible;
                }
            }
            if (!alongOtherAxis && rc.Count > 0) { totalMin -= spacing; totalPreferred -= spacing; }
            totalPreferred = Mathf.Max(totalMin, totalPreferred);
            SetLayoutInputForAxis(totalMin, totalPreferred, totalFlexible, axis);
        }

        protected void SetChildrenAlongAxis(int axis, bool isVertical)
        {
            float size = rectTransform.rect.size[axis];
            bool controlSize = axis == 0 ? m_ChildControlWidth : m_ChildControlHeight;
            bool useScale = axis == 0 ? m_ChildScaleWidth : m_ChildScaleHeight;
            bool childForceExpandSize = axis == 0 ? m_ChildForceExpandWidth : m_ChildForceExpandHeight;
            float alignmentOnAxis = GetAlignmentOnAxis(axis);
            bool alongOtherAxis = isVertical ^ (axis == 1);
            var rc = rectChildren;
            int start = m_ReverseArrangement ? rc.Count - 1 : 0, end = m_ReverseArrangement ? -1 : rc.Count, step = m_ReverseArrangement ? -1 : 1;
            if (alongOtherAxis)
            {
                float innerSize = size - (axis == 0 ? padding.horizontal : padding.vertical);
                for (int i = start; i != end; i += step)
                {
                    var child = rc[i];
                    GetChildSizes(child, axis, controlSize, childForceExpandSize, out float min, out float preferred, out float flexible);
                    float scaleFactor = useScale ? child.localScale[axis] : 1f;
                    float requiredSpace = Mathf.Clamp(innerSize, min, flexible > 0 ? size : preferred);
                    float startOffset = GetStartOffset(axis, requiredSpace * scaleFactor);
                    if (controlSize) SetChildAlongAxisWithScale(child, axis, startOffset, requiredSpace, scaleFactor);
                    else
                    {
                        float offsetInCell = (requiredSpace - child.sizeDelta[axis]) * alignmentOnAxis;
                        SetChildAlongAxisWithScale(child, axis, startOffset + offsetInCell, scaleFactor);
                    }
                }
            }
            else
            {
                float pos = axis == 0 ? padding.left : padding.top;
                float itemFlexibleMultiplier = 0;
                float surplusSpace = size - GetTotalPreferredSize(axis);
                if (surplusSpace > 0)
                {
                    if (GetTotalFlexibleSize(axis) == 0) pos = GetStartOffset(axis, GetTotalPreferredSize(axis) - (axis == 0 ? padding.horizontal : padding.vertical));
                    else if (GetTotalFlexibleSize(axis) > 0) itemFlexibleMultiplier = surplusSpace / GetTotalFlexibleSize(axis);
                }
                float minMaxLerp = 0;
                if (GetTotalMinSize(axis) != GetTotalPreferredSize(axis))
                    minMaxLerp = Mathf.Clamp01((size - GetTotalMinSize(axis)) / (GetTotalPreferredSize(axis) - GetTotalMinSize(axis)));
                for (int i = start; i != end; i += step)
                {
                    var child = rc[i];
                    GetChildSizes(child, axis, controlSize, childForceExpandSize, out float min, out float preferred, out float flexible);
                    float scaleFactor = useScale ? child.localScale[axis] : 1f;
                    float childSize = Mathf.Lerp(min, preferred, minMaxLerp);
                    childSize += flexible * itemFlexibleMultiplier;
                    if (controlSize) SetChildAlongAxisWithScale(child, axis, pos, childSize, scaleFactor);
                    else
                    {
                        float offsetInCell = (childSize - child.sizeDelta[axis]) * alignmentOnAxis;
                        SetChildAlongAxisWithScale(child, axis, pos + offsetInCell, scaleFactor);
                    }
                    pos += childSize * scaleFactor + spacing;
                }
            }
        }

        void GetChildSizes(RectTransform child, int axis, bool controlSize, bool childForceExpand, out float min, out float preferred, out float flexible)
        {
            if (!controlSize) { min = child.sizeDelta[axis]; preferred = min; flexible = 0; }
            else
            {
                min = LayoutUtility.GetMinSize(child, axis);
                preferred = LayoutUtility.GetPreferredSize(child, axis);
                flexible = LayoutUtility.GetFlexibleSize(child, axis);
            }
            if (childForceExpand) flexible = Mathf.Max(flexible, 1);
        }
    }

    [AddComponentMenu("Layout/Horizontal Layout Group", 150)]
    public class HorizontalLayoutGroup : HorizontalOrVerticalLayoutGroup
    {
        public override void CalculateLayoutInputHorizontal() { base.CalculateLayoutInputHorizontal(); CalcAlongAxis(0, false); }
        public override void CalculateLayoutInputVertical() => CalcAlongAxis(1, false);
        public override void SetLayoutHorizontal() => SetChildrenAlongAxis(0, false);
        public override void SetLayoutVertical() => SetChildrenAlongAxis(1, false);
    }

    [AddComponentMenu("Layout/Vertical Layout Group", 151)]
    public class VerticalLayoutGroup : HorizontalOrVerticalLayoutGroup
    {
        public override void CalculateLayoutInputHorizontal() { base.CalculateLayoutInputHorizontal(); CalcAlongAxis(0, true); }
        public override void CalculateLayoutInputVertical() => CalcAlongAxis(1, true);
        public override void SetLayoutHorizontal() => SetChildrenAlongAxis(0, true);
        public override void SetLayoutVertical() => SetChildrenAlongAxis(1, true);
    }

    [AddComponentMenu("Layout/Grid Layout Group", 152)]
    public class GridLayoutGroup : LayoutGroup
    {
        public enum Corner { UpperLeft = 0, UpperRight = 1, LowerLeft = 2, LowerRight = 3 }
        public enum Axis { Horizontal = 0, Vertical = 1 }
        public enum Constraint { Flexible = 0, FixedColumnCount = 1, FixedRowCount = 2 }

        [SerializeField] protected Corner m_StartCorner = Corner.UpperLeft;
        [SerializeField] protected Axis m_StartAxis = Axis.Horizontal;
        [SerializeField] protected Vector2 m_CellSize = new Vector2(100, 100);
        [SerializeField] protected Vector2 m_Spacing = Vector2.zero;
        [SerializeField] protected Constraint m_Constraint = Constraint.Flexible;
        [SerializeField] protected int m_ConstraintCount = 2;

        public Corner startCorner { get => m_StartCorner; set => SetProperty(ref m_StartCorner, value); }
        public Axis startAxis { get => m_StartAxis; set => SetProperty(ref m_StartAxis, value); }
        public Vector2 cellSize { get => m_CellSize; set => SetProperty(ref m_CellSize, value); }
        public Vector2 spacing { get => m_Spacing; set => SetProperty(ref m_Spacing, value); }
        public Constraint constraint { get => m_Constraint; set => SetProperty(ref m_Constraint, value); }
        public int constraintCount { get => m_ConstraintCount; set => SetProperty(ref m_ConstraintCount, Mathf.Max(1, value)); }

        public override void CalculateLayoutInputHorizontal()
        {
            base.CalculateLayoutInputHorizontal();
            int minColumns, preferredColumns;
            int n = rectChildren.Count;
            if (m_Constraint == Constraint.FixedColumnCount) minColumns = preferredColumns = m_ConstraintCount;
            else if (m_Constraint == Constraint.FixedRowCount) minColumns = preferredColumns = Mathf.CeilToInt(n / (float)m_ConstraintCount - 0.001f);
            else { minColumns = 1; preferredColumns = Mathf.CeilToInt(Mathf.Sqrt(n)); }
            SetLayoutInputForAxis(
                padding.horizontal + (cellSize.x + spacing.x) * minColumns - spacing.x,
                padding.horizontal + (cellSize.x + spacing.x) * preferredColumns - spacing.x, -1, 0);
        }

        public override void CalculateLayoutInputVertical()
        {
            int minRows;
            int n = rectChildren.Count;
            if (m_Constraint == Constraint.FixedColumnCount) minRows = Mathf.CeilToInt(n / (float)m_ConstraintCount - 0.001f);
            else if (m_Constraint == Constraint.FixedRowCount) minRows = m_ConstraintCount;
            else
            {
                float width = rectTransform.rect.size.x;
                int cellCountX = Mathf.Max(1, Mathf.FloorToInt((width - padding.horizontal + spacing.x + 0.001f) / (cellSize.x + spacing.x)));
                minRows = Mathf.CeilToInt(n / (float)cellCountX);
            }
            float minSpace = padding.vertical + (cellSize.y + spacing.y) * minRows - spacing.y;
            SetLayoutInputForAxis(minSpace, minSpace, -1, 1);
        }

        public override void SetLayoutHorizontal() => SetCellsAlongAxis(0);
        public override void SetLayoutVertical() => SetCellsAlongAxis(1);

        void SetCellsAlongAxis(int axis)
        {
            var rc = rectChildren;
            int n = rc.Count;
            if (axis == 0)
            {
                for (int i = 0; i < n; i++)
                {
                    var rect = rc[i];
                    rect.anchorMin = Vector2.up; rect.anchorMax = Vector2.up;
                    rect.sizeDelta = cellSize;
                }
                return;
            }
            float width = rectTransform.rect.size.x, height = rectTransform.rect.size.y;
            int cellCountX = 1, cellCountY = 1;
            if (m_Constraint == Constraint.FixedColumnCount)
            {
                cellCountX = m_ConstraintCount;
                if (n > cellCountX) cellCountY = n / cellCountX + (n % cellCountX > 0 ? 1 : 0);
            }
            else if (m_Constraint == Constraint.FixedRowCount)
            {
                cellCountY = m_ConstraintCount;
                if (n > cellCountY) cellCountX = n / cellCountY + (n % cellCountY > 0 ? 1 : 0);
            }
            else
            {
                cellCountX = cellSize.x + spacing.x <= 0 ? int.MaxValue : Mathf.Max(1, Mathf.FloorToInt((width - padding.horizontal + spacing.x + 0.001f) / (cellSize.x + spacing.x)));
                cellCountY = cellSize.y + spacing.y <= 0 ? int.MaxValue : Mathf.Max(1, Mathf.FloorToInt((height - padding.vertical + spacing.y + 0.001f) / (cellSize.y + spacing.y)));
            }
            int cornerX = (int)startCorner % 2, cornerY = (int)startCorner / 2;
            int cellsPerMainAxis, actualCellCountX, actualCellCountY;
            if (startAxis == Axis.Horizontal)
            {
                cellsPerMainAxis = cellCountX;
                actualCellCountX = Mathf.Clamp(cellCountX, 1, n);
                actualCellCountY = Mathf.Clamp(cellCountY, 1, Mathf.CeilToInt(n / (float)cellsPerMainAxis));
            }
            else
            {
                cellsPerMainAxis = cellCountY;
                actualCellCountY = Mathf.Clamp(cellCountY, 1, n);
                actualCellCountX = Mathf.Clamp(cellCountX, 1, Mathf.CeilToInt(n / (float)cellsPerMainAxis));
            }
            var requiredSpace = new Vector2(actualCellCountX * cellSize.x + (actualCellCountX - 1) * spacing.x, actualCellCountY * cellSize.y + (actualCellCountY - 1) * spacing.y);
            var startOffset = new Vector2(GetStartOffset(0, requiredSpace.x), GetStartOffset(1, requiredSpace.y));
            for (int i = 0; i < n; i++)
            {
                int posX, posY;
                if (startAxis == Axis.Horizontal) { posX = i % cellsPerMainAxis; posY = i / cellsPerMainAxis; }
                else { posX = i / cellsPerMainAxis; posY = i % cellsPerMainAxis; }
                if (cornerX == 1) posX = actualCellCountX - 1 - posX;
                if (cornerY == 1) posY = actualCellCountY - 1 - posY;
                SetChildAlongAxis(rc[i], 0, startOffset.x + (cellSize[0] + spacing[0]) * posX, cellSize[0]);
                SetChildAlongAxis(rc[i], 1, startOffset.y + (cellSize[1] + spacing[1]) * posY, cellSize[1]);
            }
        }
    }

    // ------------------------------------------------------------------ ContentSizeFitter / AspectRatioFitter
    [ExecuteAlways]
    [RequireComponent(typeof(RectTransform))]
    public class ContentSizeFitter : UIBehaviour, ILayoutSelfController
    {
        public enum FitMode { Unconstrained, MinSize, PreferredSize }
        [SerializeField] protected FitMode m_HorizontalFit = FitMode.Unconstrained;
        [SerializeField] protected FitMode m_VerticalFit = FitMode.Unconstrained;
        [NonSerialized] RectTransform m_Rect;

        public FitMode horizontalFit { get => m_HorizontalFit; set { if (m_HorizontalFit == value) return; m_HorizontalFit = value; SetDirty(); } }
        public FitMode verticalFit { get => m_VerticalFit; set { if (m_VerticalFit == value) return; m_VerticalFit = value; SetDirty(); } }
        RectTransform rectTransform => m_Rect ??= GetComponent<RectTransform>();

        protected override void OnEnable() { base.OnEnable(); SetDirty(); }
        protected override void OnDisable() { LayoutRebuilder.MarkLayoutForRebuild(rectTransform); base.OnDisable(); }
        protected override void OnRectTransformDimensionsChange() => SetDirty();

        void HandleSelfFittingAlongAxis(int axis)
        {
            var fitting = axis == 0 ? horizontalFit : verticalFit;
            if (fitting == FitMode.Unconstrained) return;
            float size = fitting == FitMode.MinSize ? LayoutUtility.GetMinSize(rectTransform, axis) : LayoutUtility.GetPreferredSize(rectTransform, axis);
            if (Mathf.Abs(rectTransform.rect.size[axis] - size) < 1e-4f) return;
            rectTransform.SetSizeWithCurrentAnchors((RectTransform.Axis)axis, size);
        }
        public virtual void SetLayoutHorizontal() => HandleSelfFittingAlongAxis(0);
        public virtual void SetLayoutVertical() => HandleSelfFittingAlongAxis(1);
        protected void SetDirty() { if (!IsActive()) return; LayoutRebuilder.MarkLayoutForRebuild(rectTransform); }
    }

    [ExecuteAlways]
    [RequireComponent(typeof(RectTransform))]
    [DisallowMultipleComponent]
    public class AspectRatioFitter : UIBehaviour, ILayoutSelfController
    {
        public enum AspectMode { None, WidthControlsHeight, HeightControlsWidth, FitInParent, EnvelopeParent }
        [SerializeField] AspectMode m_AspectMode = AspectMode.None;
        [SerializeField] float m_AspectRatio = 1;
        [NonSerialized] RectTransform m_Rect;
        bool m_DelayedSetDirty;

        public AspectMode aspectMode { get => m_AspectMode; set { if (m_AspectMode == value) return; m_AspectMode = value; SetDirty(); } }
        public float aspectRatio { get => m_AspectRatio; set { if (m_AspectRatio == value) return; m_AspectRatio = value; SetDirty(); } }
        RectTransform rectTransform => m_Rect ??= GetComponent<RectTransform>();

        protected override void OnEnable() { base.OnEnable(); SetDirty(); }
        protected override void OnDisable() { LayoutRebuilder.MarkLayoutForRebuild(rectTransform); base.OnDisable(); }
        protected override void OnTransformParentChanged() { base.OnTransformParentChanged(); SetDirty(); }
        protected virtual void Update() { if (m_DelayedSetDirty) { m_DelayedSetDirty = false; SetDirty(); } }
        protected override void OnRectTransformDimensionsChange() => UpdateRect();

        void UpdateRect()
        {
            if (!IsActive()) return;
            var rt = rectTransform;
            switch (m_AspectMode)
            {
                case AspectMode.HeightControlsWidth: rt.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, rt.rect.height * m_AspectRatio); break;
                case AspectMode.WidthControlsHeight: rt.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, rt.rect.width / m_AspectRatio); break;
                case AspectMode.FitInParent:
                case AspectMode.EnvelopeParent:
                    {
                        rt.anchorMin = Vector2.zero; rt.anchorMax = Vector2.one; rt.anchoredPosition = Vector2.zero;
                        var parentSize = (rt.parentRef as RectTransform)?.rect.size ?? Vector2.zero;
                        var size = Vector2.zero;
                        if ((parentSize.y * m_AspectRatio < parentSize.x) ^ (m_AspectMode == AspectMode.FitInParent))
                            size.y = parentSize.x / m_AspectRatio - parentSize.y;
                        else size.x = parentSize.y * m_AspectRatio - parentSize.x;
                        rt.sizeDelta = size;
                        break;
                    }
            }
        }
        public virtual void SetLayoutHorizontal() { }
        public virtual void SetLayoutVertical() { }
        protected void SetDirty() => UpdateRect();
        public bool IsComponentValidOnObject() => true;
        public bool IsAspectModeValid() => true;
    }
}
