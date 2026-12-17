using Kettle;
using System;
using System.Collections.Generic;
using Kettle.Compat;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace UnityEngine
{
    /// <summary>
    /// Unity's anchor math. The serialized values (anchors, anchoredPosition, sizeDelta, pivot) are the truth;
    /// <c>localPosition.xy</c> is derived from them and the parent's rect: pivot point =
    /// lerp(parentRect.min + anchorMin·parentSize, parentRect.min + anchorMax·parentSize, pivot) + anchoredPosition.
    /// A write to localPosition/position through Transform is picked up lazily (anchoredPosition re-derived).
    /// A root RectTransform under a Canvas is sized and placed by the Canvas.
    /// </summary>
    public partial class RectTransform
    {
        public enum Edge { Left = 0, Right = 1, Top = 2, Bottom = 3 }
        public enum Axis { Horizontal = 0, Vertical = 1 }

        [SerializeField] internal Vector2 m_AnchorMin = new Vector2(0.5f, 0.5f);
        [SerializeField] internal Vector2 m_AnchorMax = new Vector2(0.5f, 0.5f);
        [SerializeField] internal Vector2 m_AnchoredPosition;
        [SerializeField] internal Vector2 m_SizeDelta = new Vector2(100f, 100f);
        [SerializeField] internal Vector2 m_Pivot = new Vector2(0.5f, 0.5f);

        /// <summary>Anchor reference point (parent space) at the last apply, and the local xy we wrote then.</summary>
        Vector2 appliedAnchorPivot, appliedLocalXY;
        Vector2 appliedSize = new Vector2(float.NaN, float.NaN);
        bool applied;
        /// <summary>Set when a Canvas drives this root (its size/position are the canvas's).</summary>
        internal bool drivenByCanvas;

        public delegate void ReapplyDrivenProperties(RectTransform driven);
        public static event ReapplyDrivenProperties reapplyDrivenProperties;

        // ------------------------------------------------------------ core math
        internal Rect ParentRect()
        {
            var p = parentRef as RectTransform;
            return p != null ? p.rect : default;
        }

        Vector2 SizeFor(in Rect parent) => new Vector2(
            (m_AnchorMax.x - m_AnchorMin.x) * parent.width + m_SizeDelta.x,
            (m_AnchorMax.y - m_AnchorMin.y) * parent.height + m_SizeDelta.y);

        Vector2 AnchorPivotFor(in Rect parent)
        {
            float minX = parent.x + m_AnchorMin.x * parent.width, maxX = parent.x + m_AnchorMax.x * parent.width;
            float minY = parent.y + m_AnchorMin.y * parent.height, maxY = parent.y + m_AnchorMax.y * parent.height;
            return new Vector2(minX + (maxX - minX) * m_Pivot.x, minY + (maxY - minY) * m_Pivot.y);
        }

        /// <summary>Re-derives anchoredPosition if someone moved us through Transform.localPosition/position.</summary>
        void SyncFromTransform()
        {
            if (!applied) return;
            if (localPos.x != appliedLocalXY.x || localPos.y != appliedLocalXY.y)
            {
                m_AnchoredPosition = new Vector2(localPos.x, localPos.y) - appliedAnchorPivot;
                appliedLocalXY = new Vector2(localPos.x, localPos.y);
            }
        }

        /// <summary>Serialized fields were written directly (scene/prefab load). The hierarchy isn't linked yet, so
        /// placing now would use the wrong parent rect: queue it, and place parents before children once linked
        /// (when the hierarchy activates, or before the UI is built).</summary>
        internal void AfterLoad()
        {
            applied = false;
            appliedSize = new Vector2(float.NaN, float.NaN);
            QueuePlacement(this);
        }

        static readonly List<RectTransform> pendingPlacement = new List<RectTransform>();
        static readonly List<(int depth, RectTransform rt)> placeScratch = new List<(int, RectTransform)>();
        static bool placing;

        static void QueuePlacement(RectTransform rt) { pendingPlacement.Add(rt); UIWorld.MarkHierarchyDirty(); }

        /// <summary>Places every loaded/cloned RectTransform not placed yet, parents first.</summary>
        internal static void PlacePending()
        {
            if (pendingPlacement.Count == 0 || placing) return;
            placing = true;
            try
            {
                placeScratch.Clear();
                for (int i = 0; i < pendingPlacement.Count; i++)
                {
                    var rt = pendingPlacement[i];
                    if (rt == null || rt.destroyed || rt.applied) continue;
                    int depth = 0;
                    for (var p = rt.parentRef; p != null; p = p.parentRef) depth++;
                    placeScratch.Add((depth, rt));
                }
                pendingPlacement.Clear();
                placeScratch.Sort((a, b) => a.depth.CompareTo(b.depth));
                for (int i = 0; i < placeScratch.Count; i++)
                {
                    var rt = placeScratch[i].rt;
                    if (rt.applied) continue; // placed by its parent's cascade
                    rt.appliedSize = new Vector2(float.NaN, float.NaN);
                    rt.lastParent = rt.parentRef;
                    rt.Apply();
                }
                placeScratch.Clear();
            }
            finally { placing = false; }
        }

        internal override void OnEngineEnable() => PlacePending();

        /// <summary>Writes localPosition from the anchors; if the size changed, children follow and listeners hear about it.</summary>

        internal void Apply()
        {
            if (drivenByCanvas) { applied = true; appliedLocalXY = new Vector2(localPos.x, localPos.y); NotifySize(); return; }
            var pr = ParentRect();
            var ap = AnchorPivotFor(pr);
            var xy = ap + m_AnchoredPosition;
            appliedAnchorPivot = ap;
            applied = true;
            if (localPos.x != xy.x || localPos.y != xy.y)
            {
                localPos = new Vector3(xy.x, xy.y, localPos.z);
                MarkDirty();
            }
            appliedLocalXY = xy;
            NotifySize();
        }

        void NotifySize()
        {
            var size = rect.size;
            if (size == appliedSize) return;
            appliedSize = size;
            var ch = children;
            for (int i = 0; i < ch.Count; i++)
                if (ch[i] is RectTransform crt) { crt.SyncFromTransform(); crt.Apply(); }
            SendDimensionsChanged();
        }

        static readonly List<Component> dimScratch = new List<Component>();
        internal void SendDimensionsChanged()
        {
            UIWorld.MarkHierarchyDirty();
            var g = go;
            if (g == null || !g.activeInHierarchy) return;
            // components may add/remove components in the handler: iterate a snapshot by index
            int start = dimScratch.Count;
            var comps = g.components;
            for (int i = 0; i < comps.Count; i++) dimScratch.Add(comps[i]);
            int end = dimScratch.Count;
            for (int i = start; i < end; i++)
            {
                var c = dimScratch[i];
                if (c is UIBehaviour ub) { if (ub.enabledCalled) { try { ub.SendRectTransformDimensionsChange(); } catch (Exception e) { Log.Exception(e, c.GetType().Name + ".OnRectTransformDimensionsChange"); } } }
                else if (c is MonoBehaviour mb && mb.enabledCalled && mb.messages?.OnRectTransformDimensionsChange != null)
                    Lifecycle.Call(mb, mb.messages.OnRectTransformDimensionsChange);
            }
            dimScratch.RemoveRange(start, end - start);
        }

        /// <summary>A property changed: re-place. Layout hears about size changes through OnRectTransformDimensionsChange
        /// (Graphic, LayoutGroup, ContentSizeFitter mark themselves), as in Unity.</summary>
        void Changed() => Apply();

        [NonSerialized] Transform lastParent;

        // ------------------------------------------------------------ hooks from Transform
        internal override void OnEngineParentChanged()
        {
            // SetParent(p, worldPositionStays: true) rewrote localPos: keep that place; otherwise keep anchoredPosition.
            if (applied && (localPos.x != appliedLocalXY.x || localPos.y != appliedLocalXY.y))
            {
                var ap = AnchorPivotFor(ParentRect());
                m_AnchoredPosition = new Vector2(localPos.x, localPos.y) - ap;
            }
            drivenByCanvas = false;
            appliedSize = new Vector2(float.NaN, float.NaN);
            Apply();
            UIWorld.OnHierarchyChanged(this);
            LayoutRebuilder.MarkLayoutForRebuild(this);
            // both the old and the new parent lost/gained a child (Unity: OnTransformChildrenChanged on each)
            if (lastParent is RectTransform old && !old.destroyed && !ReferenceEquals(old, parentRef)) LayoutRebuilder.MarkLayoutForRebuild(old);
            if (parentRef is RectTransform prt) LayoutRebuilder.MarkLayoutForRebuild(prt);
            lastParent = parentRef;
        }

        internal override void OnEngineChildrenChanged()
        {
            UIWorld.MarkHierarchyDirty();
            LayoutRebuilder.MarkLayoutForRebuild(this);
        }

        internal override void CopyEngineState(Transform target)
        {
            if (!(target is RectTransform t)) return;
            t.m_AnchorMin = m_AnchorMin; t.m_AnchorMax = m_AnchorMax; t.m_AnchoredPosition = m_AnchoredPosition;
            t.m_SizeDelta = m_SizeDelta; t.m_Pivot = m_Pivot;
            t.applied = false;
            t.appliedSize = new Vector2(float.NaN, float.NaN);
            QueuePlacement(t);
        }

        // ------------------------------------------------------------ public API
        public Rect rect
        {
            get
            {
                Vector2 size = drivenByCanvas ? m_SizeDelta : SizeFor(ParentRect());
                return new Rect(-m_Pivot.x * size.x, -m_Pivot.y * size.y, size.x, size.y);
            }
        }

        public Vector2 anchorMin { get => m_AnchorMin; set { if (m_AnchorMin == value) return; SyncFromTransform(); m_AnchorMin = value; Changed(); } }
        public Vector2 anchorMax { get => m_AnchorMax; set { if (m_AnchorMax == value) return; SyncFromTransform(); m_AnchorMax = value; Changed(); } }
        public Vector2 anchoredPosition
        {
            get { SyncFromTransform(); return m_AnchoredPosition; }
            set { SyncFromTransform(); if (m_AnchoredPosition == value) return; m_AnchoredPosition = value; Apply(); }
        }
        public Vector3 anchoredPosition3D
        {
            get { SyncFromTransform(); return new Vector3(m_AnchoredPosition.x, m_AnchoredPosition.y, localPos.z); }
            set
            {
                SyncFromTransform();
                if (localPos.z != value.z) { localPos = new Vector3(localPos.x, localPos.y, value.z); MarkDirty(); }
                m_AnchoredPosition = new Vector2(value.x, value.y);
                Apply();
            }
        }
        public Vector2 sizeDelta { get => m_SizeDelta; set { if (m_SizeDelta == value) return; SyncFromTransform(); m_SizeDelta = value; Changed(); } }
        public Vector2 pivot { get => m_Pivot; set { if (m_Pivot == value) return; SyncFromTransform(); m_Pivot = value; Changed(); } }

        public Vector2 offsetMin
        {
            get { SyncFromTransform(); return m_AnchoredPosition - Vector2.Scale(m_SizeDelta, m_Pivot); }
            set
            {
                SyncFromTransform();
                var offset = value - (m_AnchoredPosition - Vector2.Scale(m_SizeDelta, m_Pivot));
                if (offset == Vector2.zero) return;
                m_SizeDelta -= offset;
                m_AnchoredPosition += Vector2.Scale(offset, Vector2.one - m_Pivot);
                Changed();
            }
        }
        public Vector2 offsetMax
        {
            get { SyncFromTransform(); return m_AnchoredPosition + Vector2.Scale(m_SizeDelta, Vector2.one - m_Pivot); }
            set
            {
                SyncFromTransform();
                var offset = value - (m_AnchoredPosition + Vector2.Scale(m_SizeDelta, Vector2.one - m_Pivot));
                if (offset == Vector2.zero) return;
                m_SizeDelta += offset;
                m_AnchoredPosition += Vector2.Scale(offset, m_Pivot);
                Changed();
            }
        }

        public Object drivenByObject { get; internal set; }

        public void ForceUpdateRectTransforms()
        {
            SyncFromTransform();
            Apply();
        }

        public void GetLocalCorners(Vector3[] fourCornersArray)
        {
            if (fourCornersArray == null || fourCornersArray.Length < 4) { Debug.LogError("Calling GetLocalCorners with an array that is null or has less than 4 elements."); return; }
            var r = rect;
            fourCornersArray[0] = new Vector3(r.x, r.y, 0f);
            fourCornersArray[1] = new Vector3(r.x, r.yMax, 0f);
            fourCornersArray[2] = new Vector3(r.xMax, r.yMax, 0f);
            fourCornersArray[3] = new Vector3(r.xMax, r.y, 0f);
        }

        public void GetWorldCorners(Vector3[] fourCornersArray)
        {
            if (fourCornersArray == null || fourCornersArray.Length < 4) { Debug.LogError("Calling GetWorldCorners with an array that is null or has less than 4 elements."); return; }
            GetLocalCorners(fourCornersArray);
            var m = localToWorldMatrix;
            for (int i = 0; i < 4; i++) fourCornersArray[i] = m.MultiplyPoint(fourCornersArray[i]);
        }

        public void SetInsetAndSizeFromParentEdge(Edge edge, float inset, float size)
        {
            SyncFromTransform();
            int axis = (edge == Edge.Top || edge == Edge.Bottom) ? 1 : 0;
            bool end = edge == Edge.Top || edge == Edge.Right;
            float anchorValue = end ? 1f : 0f;
            var amin = m_AnchorMin; amin[axis] = anchorValue; m_AnchorMin = amin;
            var amax = m_AnchorMax; amax[axis] = anchorValue; m_AnchorMax = amax;
            var sd = m_SizeDelta; sd[axis] = size; m_SizeDelta = sd;
            var pos = m_AnchoredPosition;
            pos[axis] = end ? -inset - size * (1f - m_Pivot[axis]) : inset + size * m_Pivot[axis];
            m_AnchoredPosition = pos;
            Changed();
        }

        public void SetSizeWithCurrentAnchors(Axis axis, float size)
        {
            SyncFromTransform();
            int i = (int)axis;
            var sd = m_SizeDelta;
            sd[i] = size - GetParentSize()[i] * (m_AnchorMax[i] - m_AnchorMin[i]);
            m_SizeDelta = sd;
            Changed();
        }

        Vector2 GetParentSize() => ParentRect().size;

        // ------------------------------------------------------------ Canvas driving
        /// <summary>Canvas root: size in canvas units, placed with its pivot at <paramref name="localPosition"/>.</summary>
        internal void DriveAsCanvasRoot(Vector2 size, Vector3 localPosition, Vector3 scale, Quaternion rotation)
        {
            drivenByCanvas = true;
            bool changed = false;
            if (m_SizeDelta != size) { m_SizeDelta = size; }
            m_AnchorMin = Vector2.zero; m_AnchorMax = Vector2.zero;
            m_AnchoredPosition = new Vector2(localPosition.x, localPosition.y);
            if (localPos != localPosition) { localPos = localPosition; changed = true; }
            if (localScl != scale) { localScl = scale; changed = true; }
            if (localRot != rotation) { localRot = rotation; changed = true; }
            if (changed) MarkDirty();
            applied = true;
            appliedLocalXY = new Vector2(localPos.x, localPos.y);
            NotifySize();
        }
        internal void ReleaseCanvasDrive() { drivenByCanvas = false; }
        internal static void RaiseReapply(RectTransform rt) => reapplyDrivenProperties?.Invoke(rt);

        internal Matrix4x4 LocalToAncestor(Transform ancestor)
        {
            var m = Matrix4x4.identity;
            for (Transform t = this; t != null && t != ancestor; t = t.parentRef)
                m = Matrix4x4.TRS(t.localPos, t.localRot, t.localScl) * m;
            return m;
        }
    }
}
