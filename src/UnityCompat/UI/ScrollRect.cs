using Kettle;
using System;
using Kettle.Compat;
using UnityEngine.Events;
using UnityEngine.EventSystems;

namespace UnityEngine.UI
{
    [AddComponentMenu("UI/Scroll Rect", 37)]
    [SelectionBase]
    [ExecuteAlways]
    [DisallowMultipleComponent]
    [RequireComponent(typeof(RectTransform))]
    public class ScrollRect : UIBehaviour, IInitializePotentialDragHandler, IBeginDragHandler, IEndDragHandler, IDragHandler, IScrollHandler, ICanvasElement, ILayoutElement, ILayoutGroup
    {
        public enum MovementType { Unrestricted, Elastic, Clamped }
        public enum ScrollbarVisibility { Permanent, AutoHide, AutoHideAndExpandViewport }
        [Serializable] public class ScrollRectEvent : UnityEvent<Vector2> { }

        [SerializeField] RectTransform m_Content;
        [SerializeField] bool m_Horizontal = true;
        [SerializeField] bool m_Vertical = true;
        [SerializeField] MovementType m_MovementType = MovementType.Elastic;
        [SerializeField] float m_Elasticity = 0.1f;
        [SerializeField] bool m_Inertia = true;
        [SerializeField] float m_DecelerationRate = 0.135f;
        [SerializeField] float m_ScrollSensitivity = 1.0f;
        [SerializeField] RectTransform m_Viewport;
        [SerializeField] Scrollbar m_HorizontalScrollbar;
        [SerializeField] Scrollbar m_VerticalScrollbar;
        [SerializeField] ScrollbarVisibility m_HorizontalScrollbarVisibility;
        [SerializeField] ScrollbarVisibility m_VerticalScrollbarVisibility;
        [SerializeField] float m_HorizontalScrollbarSpacing;
        [SerializeField] float m_VerticalScrollbarSpacing;
        [SerializeField] ScrollRectEvent m_OnValueChanged = new ScrollRectEvent();

        Vector2 m_PointerStartLocalCursor = Vector2.zero;
        protected Vector2 m_ContentStartPosition = Vector2.zero;
        RectTransform m_ViewRect;
        protected Bounds m_ContentBounds;
        Bounds m_ViewBounds;
        Vector2 m_Velocity;
        bool m_Dragging, m_Scrolling;
        Vector2 m_PrevPosition = Vector2.zero;
        Bounds m_PrevContentBounds, m_PrevViewBounds;
        [NonSerialized] bool m_HasRebuiltLayout;
        bool m_HSliderExpand, m_VSliderExpand;
        float m_HSliderHeight, m_VSliderWidth;
        [NonSerialized] RectTransform m_Rect;
        RectTransform m_HorizontalScrollbarRect, m_VerticalScrollbarRect;
        static readonly Vector3[] m_Corners = new Vector3[4];
        readonly UnityAction<float> m_SetH, m_SetV;

        protected ScrollRect()
        {
            m_SetH = SetHorizontalNormalizedPosition;
            m_SetV = SetVerticalNormalizedPosition;
        }

        public RectTransform content { get => m_Content; set => m_Content = value; }
        public bool horizontal { get => m_Horizontal; set => m_Horizontal = value; }
        public bool vertical { get => m_Vertical; set => m_Vertical = value; }
        public MovementType movementType { get => m_MovementType; set => m_MovementType = value; }
        public float elasticity { get => m_Elasticity; set => m_Elasticity = value; }
        public bool inertia { get => m_Inertia; set => m_Inertia = value; }
        public float decelerationRate { get => m_DecelerationRate; set => m_DecelerationRate = value; }
        public float scrollSensitivity { get => m_ScrollSensitivity; set => m_ScrollSensitivity = value; }
        public RectTransform viewport { get => m_Viewport; set { m_Viewport = value; SetDirtyCaching(); } }
        public Scrollbar horizontalScrollbar
        {
            get => m_HorizontalScrollbar;
            set
            {
                if (m_HorizontalScrollbar) m_HorizontalScrollbar.onValueChanged.RemoveListener(m_SetH);
                m_HorizontalScrollbar = value;
                if (m_Horizontal && m_HorizontalScrollbar) m_HorizontalScrollbar.onValueChanged.AddListener(m_SetH);
                SetDirtyCaching();
            }
        }
        public Scrollbar verticalScrollbar
        {
            get => m_VerticalScrollbar;
            set
            {
                if (m_VerticalScrollbar) m_VerticalScrollbar.onValueChanged.RemoveListener(m_SetV);
                m_VerticalScrollbar = value;
                if (m_Vertical && m_VerticalScrollbar) m_VerticalScrollbar.onValueChanged.AddListener(m_SetV);
                SetDirtyCaching();
            }
        }
        public ScrollbarVisibility horizontalScrollbarVisibility { get => m_HorizontalScrollbarVisibility; set { m_HorizontalScrollbarVisibility = value; SetDirtyCaching(); } }
        public ScrollbarVisibility verticalScrollbarVisibility { get => m_VerticalScrollbarVisibility; set { m_VerticalScrollbarVisibility = value; SetDirtyCaching(); } }
        public float horizontalScrollbarSpacing { get => m_HorizontalScrollbarSpacing; set { m_HorizontalScrollbarSpacing = value; SetDirty(); } }
        public float verticalScrollbarSpacing { get => m_VerticalScrollbarSpacing; set { m_VerticalScrollbarSpacing = value; SetDirty(); } }
        public ScrollRectEvent onValueChanged { get => m_OnValueChanged; set => m_OnValueChanged = value; }

        protected RectTransform viewRect
        {
            get
            {
                if (m_ViewRect == null) m_ViewRect = m_Viewport;
                if (m_ViewRect == null) m_ViewRect = (RectTransform)transform;
                return m_ViewRect;
            }
        }
        public Vector2 velocity { get => m_Velocity; set => m_Velocity = value; }
        RectTransform rectTransform => m_Rect ??= (RectTransform)transform;

        public virtual void Rebuild(CanvasUpdate executing)
        {
            if (executing == CanvasUpdate.Prelayout) UpdateCachedData();
            if (executing == CanvasUpdate.PostLayout)
            {
                UpdateBounds();
                UpdateScrollbars(Vector2.zero);
                UpdatePrevData();
                m_HasRebuiltLayout = true;
            }
        }
        public virtual void LayoutComplete() { }
        public virtual void GraphicUpdateComplete() { }

        void UpdateCachedData()
        {
            m_HorizontalScrollbarRect = m_HorizontalScrollbar == null ? null : m_HorizontalScrollbar.transform as RectTransform;
            m_VerticalScrollbarRect = m_VerticalScrollbar == null ? null : m_VerticalScrollbar.transform as RectTransform;
            bool viewIsChild = viewRect.parent == transform;
            bool hScrollbarIsChild = !m_HorizontalScrollbarRect || m_HorizontalScrollbarRect.parent == transform;
            bool vScrollbarIsChild = !m_VerticalScrollbarRect || m_VerticalScrollbarRect.parent == transform;
            bool allAreChildren = viewIsChild && hScrollbarIsChild && vScrollbarIsChild;
            m_HSliderExpand = allAreChildren && m_HorizontalScrollbarRect && horizontalScrollbarVisibility == ScrollbarVisibility.AutoHideAndExpandViewport;
            m_VSliderExpand = allAreChildren && m_VerticalScrollbarRect && verticalScrollbarVisibility == ScrollbarVisibility.AutoHideAndExpandViewport;
            m_HSliderHeight = m_HorizontalScrollbarRect == null ? 0 : m_HorizontalScrollbarRect.rect.height;
            m_VSliderWidth = m_VerticalScrollbarRect == null ? 0 : m_VerticalScrollbarRect.rect.width;
        }

        protected override void OnEnable()
        {
            base.OnEnable();
            if (m_Horizontal && m_HorizontalScrollbar) m_HorizontalScrollbar.onValueChanged.AddListener(m_SetH);
            if (m_Vertical && m_VerticalScrollbar) m_VerticalScrollbar.onValueChanged.AddListener(m_SetV);
            CanvasUpdateRegistry.RegisterCanvasElementForLayoutRebuild(this);
            SetDirty();
        }
        protected override void OnDisable()
        {
            CanvasUpdateRegistry.UnRegisterCanvasElementForRebuild(this);
            if (m_HorizontalScrollbar) m_HorizontalScrollbar.onValueChanged.RemoveListener(m_SetH);
            if (m_VerticalScrollbar) m_VerticalScrollbar.onValueChanged.RemoveListener(m_SetV);
            m_Dragging = false; m_Scrolling = false;
            m_HasRebuiltLayout = false;
            m_Velocity = Vector2.zero;
            LayoutRebuilder.MarkLayoutForRebuild(rectTransform);
            base.OnDisable();
        }

        public override bool IsActive() => base.IsActive() && m_Content != null;

        void EnsureLayoutHasRebuilt()
        {
            if (!m_HasRebuiltLayout && !CanvasUpdateRegistry.IsRebuildingLayout()) Canvas.ForceUpdateCanvases();
        }

        public virtual void StopMovement() => m_Velocity = Vector2.zero;

        public virtual void OnScroll(PointerEventData data)
        {
            if (!IsActive()) return;
            EnsureLayoutHasRebuilt();
            UpdateBounds();
            var delta = data.scrollDelta;
            delta.y *= -1;   // down is positive for scroll events, while in UI system up is positive
            if (vertical && !horizontal)
            {
                if (Mathf.Abs(delta.x) > Mathf.Abs(delta.y)) delta.y = delta.x;
                delta.x = 0;
            }
            if (horizontal && !vertical)
            {
                if (Mathf.Abs(delta.y) > Mathf.Abs(delta.x)) delta.x = delta.y;
                delta.y = 0;
            }
            if (data.IsScrolling()) m_Scrolling = true;
            var position = m_Content.anchoredPosition;
            position += delta * m_ScrollSensitivity;
            if (m_MovementType == MovementType.Clamped) position += CalculateOffset(position - m_Content.anchoredPosition);
            SetContentAnchoredPosition(position);
            UpdateBounds();
        }

        public virtual void OnInitializePotentialDrag(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left) return;
            m_Velocity = Vector2.zero;
        }
        public virtual void OnBeginDrag(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left || !IsActive()) return;
            UpdateBounds();
            m_PointerStartLocalCursor = Vector2.zero;
            RectTransformUtility.ScreenPointToLocalPointInRectangle(viewRect, eventData.position, eventData.pressEventCamera, out m_PointerStartLocalCursor);
            m_ContentStartPosition = m_Content.anchoredPosition;
            m_Dragging = true;
        }
        public virtual void OnEndDrag(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left) return;
            m_Dragging = false;
        }
        public virtual void OnDrag(PointerEventData eventData)
        {
            if (!m_Dragging || eventData.button != PointerEventData.InputButton.Left || !IsActive()) return;
            if (!RectTransformUtility.ScreenPointToLocalPointInRectangle(viewRect, eventData.position, eventData.pressEventCamera, out var localCursor)) return;
            UpdateBounds();
            var pointerDelta = localCursor - m_PointerStartLocalCursor;
            var position = m_ContentStartPosition + pointerDelta;
            var offset = CalculateOffset(position - m_Content.anchoredPosition);
            position += offset;
            if (m_MovementType == MovementType.Elastic)
            {
                if (offset.x != 0) position.x = position.x - RubberDelta(offset.x, m_ViewBounds.size.x);
                if (offset.y != 0) position.y = position.y - RubberDelta(offset.y, m_ViewBounds.size.y);
            }
            SetContentAnchoredPosition(position);
        }

        protected virtual void SetContentAnchoredPosition(Vector2 position)
        {
            if (!m_Horizontal) position.x = m_Content.anchoredPosition.x;
            if (!m_Vertical) position.y = m_Content.anchoredPosition.y;
            if (position != m_Content.anchoredPosition)
            {
                m_Content.anchoredPosition = position;
                UpdateBounds();
            }
        }

        protected virtual void LateUpdate()
        {
            if (!m_Content) return;
            EnsureLayoutHasRebuilt();
            UpdateBounds();
            float deltaTime = Time.unscaledDeltaTime;
            var offset = CalculateOffset(Vector2.zero);
            if (deltaTime > 0.0f)
            {
                if (!m_Dragging && (offset != Vector2.zero || m_Velocity != Vector2.zero))
                {
                    var position = m_Content.anchoredPosition;
                    for (int axis = 0; axis < 2; axis++)
                    {
                        if (m_MovementType == MovementType.Elastic && offset[axis] != 0)
                        {
                            float speed = m_Velocity[axis];
                            float smoothTime = m_Elasticity;
                            if (m_Scrolling) smoothTime *= 3.0f;
                            position[axis] = Mathf.SmoothDamp(m_Content.anchoredPosition[axis], m_Content.anchoredPosition[axis] + offset[axis], ref speed, smoothTime, Mathf.Infinity, deltaTime);
                            if (Mathf.Abs(speed) < 1) speed = 0;
                            m_Velocity[axis] = speed;
                        }
                        else if (m_Inertia)
                        {
                            m_Velocity[axis] *= Mathf.Pow(m_DecelerationRate, deltaTime);
                            if (Mathf.Abs(m_Velocity[axis]) < 1) m_Velocity[axis] = 0;
                            position[axis] += m_Velocity[axis] * deltaTime;
                        }
                        else m_Velocity[axis] = 0;
                    }
                    if (m_MovementType == MovementType.Clamped)
                    {
                        offset = CalculateOffset(position - m_Content.anchoredPosition);
                        position += offset;
                    }
                    SetContentAnchoredPosition(position);
                }
                if (m_Dragging && m_Inertia)
                {
                    Vector3 newVelocity = (m_Content.anchoredPosition - m_PrevPosition) / deltaTime;
                    m_Velocity = Vector3.Lerp(m_Velocity, newVelocity, deltaTime * 10);
                }
            }
            if (m_ViewBounds != m_PrevViewBounds || m_ContentBounds != m_PrevContentBounds || m_Content.anchoredPosition != m_PrevPosition)
            {
                UpdateScrollbars(offset);
                m_OnValueChanged.Invoke(normalizedPosition);
                UpdatePrevData();
            }
            UpdateScrollbarVisibility();
            m_Scrolling = false;
        }

        protected void UpdatePrevData()
        {
            m_PrevPosition = m_Content == null ? Vector2.zero : m_Content.anchoredPosition;
            m_PrevViewBounds = m_ViewBounds;
            m_PrevContentBounds = m_ContentBounds;
        }

        void UpdateScrollbars(Vector2 offset)
        {
            if (m_HorizontalScrollbar)
            {
                m_HorizontalScrollbar.size = m_ContentBounds.size.x > 0 ? Mathf.Clamp01((m_ViewBounds.size.x - Mathf.Abs(offset.x)) / m_ContentBounds.size.x) : 1;
                m_HorizontalScrollbar.SetValueWithoutNotify(horizontalNormalizedPosition);
            }
            if (m_VerticalScrollbar)
            {
                m_VerticalScrollbar.size = m_ContentBounds.size.y > 0 ? Mathf.Clamp01((m_ViewBounds.size.y - Mathf.Abs(offset.y)) / m_ContentBounds.size.y) : 1;
                m_VerticalScrollbar.SetValueWithoutNotify(verticalNormalizedPosition);
            }
        }

        public Vector2 normalizedPosition
        {
            get => new Vector2(horizontalNormalizedPosition, verticalNormalizedPosition);
            set { SetNormalizedPosition(value.x, 0); SetNormalizedPosition(value.y, 1); }
        }
        public float horizontalNormalizedPosition
        {
            get
            {
                UpdateBounds();
                if (m_ContentBounds.size.x <= m_ViewBounds.size.x || Mathf.Approximately(m_ContentBounds.size.x, m_ViewBounds.size.x))
                    return m_ViewBounds.min.x > m_ContentBounds.min.x ? 1 : 0;
                return (m_ViewBounds.min.x - m_ContentBounds.min.x) / (m_ContentBounds.size.x - m_ViewBounds.size.x);
            }
            set => SetNormalizedPosition(value, 0);
        }
        public float verticalNormalizedPosition
        {
            get
            {
                UpdateBounds();
                if (m_ContentBounds.size.y <= m_ViewBounds.size.y || Mathf.Approximately(m_ContentBounds.size.y, m_ViewBounds.size.y))
                    return m_ViewBounds.min.y > m_ContentBounds.min.y ? 1 : 0;
                return (m_ViewBounds.min.y - m_ContentBounds.min.y) / (m_ContentBounds.size.y - m_ViewBounds.size.y);
            }
            set => SetNormalizedPosition(value, 1);
        }
        void SetHorizontalNormalizedPosition(float value) => SetNormalizedPosition(value, 0);
        void SetVerticalNormalizedPosition(float value) => SetNormalizedPosition(value, 1);

        protected virtual void SetNormalizedPosition(float value, int axis)
        {
            EnsureLayoutHasRebuilt();
            UpdateBounds();
            float hiddenLength = m_ContentBounds.size[axis] - m_ViewBounds.size[axis];
            float contentBoundsMinPosition = m_ViewBounds.min[axis] - value * hiddenLength;
            float newAnchoredPosition = m_Content.localPosition[axis] + contentBoundsMinPosition - m_ContentBounds.min[axis];
            var localPosition = m_Content.localPosition;
            if (Mathf.Abs(localPosition[axis] - newAnchoredPosition) > 0.01f)
            {
                var ap = m_Content.anchoredPosition;
                ap[axis] += newAnchoredPosition - localPosition[axis];
                m_Content.anchoredPosition = ap;
                m_Velocity[axis] = 0;
                UpdateBounds();
            }
        }

        static float RubberDelta(float overStretching, float viewSize) => (1 - (1 / ((Mathf.Abs(overStretching) * 0.55f / viewSize) + 1))) * viewSize * Mathf.Sign(overStretching);

        protected override void OnRectTransformDimensionsChange() => SetDirty();

        bool hScrollingNeeded => m_ContentBounds.size.x > m_ViewBounds.size.x + 0.01f;
        bool vScrollingNeeded => m_ContentBounds.size.y > m_ViewBounds.size.y + 0.01f;

        public virtual void CalculateLayoutInputHorizontal() { }
        public virtual void CalculateLayoutInputVertical() { }
        public virtual float minWidth => -1;
        public virtual float preferredWidth => -1;
        public virtual float flexibleWidth => -1;
        public virtual float minHeight => -1;
        public virtual float preferredHeight => -1;
        public virtual float flexibleHeight => -1;
        public virtual int layoutPriority => -1;

        public virtual void SetLayoutHorizontal()
        {
            if (m_HSliderExpand || m_VSliderExpand)
            {
                viewRect.anchorMin = Vector2.zero; viewRect.anchorMax = Vector2.one;
                viewRect.sizeDelta = Vector2.zero; viewRect.anchoredPosition = Vector2.zero;
                LayoutRebuilder.ForceRebuildLayoutImmediate(m_Content);
                m_ViewBounds = new Bounds(viewRect.rect.center, viewRect.rect.size);
                m_ContentBounds = GetBounds();
            }
            if (m_VSliderExpand && vScrollingNeeded)
            {
                viewRect.sizeDelta = new Vector2(-(m_VSliderWidth + m_VerticalScrollbarSpacing), viewRect.sizeDelta.y);
                LayoutRebuilder.ForceRebuildLayoutImmediate(m_Content);
                m_ViewBounds = new Bounds(viewRect.rect.center, viewRect.rect.size);
                m_ContentBounds = GetBounds();
            }
            if (m_HSliderExpand && hScrollingNeeded)
            {
                viewRect.sizeDelta = new Vector2(viewRect.sizeDelta.x, -(m_HSliderHeight + m_HorizontalScrollbarSpacing));
                m_ViewBounds = new Bounds(viewRect.rect.center, viewRect.rect.size);
                m_ContentBounds = GetBounds();
            }
            if (m_VSliderExpand && vScrollingNeeded && viewRect.sizeDelta.x == 0 && viewRect.sizeDelta.y < 0)
                viewRect.sizeDelta = new Vector2(-(m_VSliderWidth + m_VerticalScrollbarSpacing), viewRect.sizeDelta.y);
        }

        public virtual void SetLayoutVertical()
        {
            UpdateScrollbarLayout();
            m_ViewBounds = new Bounds(viewRect.rect.center, viewRect.rect.size);
            m_ContentBounds = GetBounds();
        }

        void UpdateScrollbarVisibility()
        {
            UpdateOneScrollbarVisibility(vScrollingNeeded, m_Vertical, m_VerticalScrollbarVisibility, m_VerticalScrollbar);
            UpdateOneScrollbarVisibility(hScrollingNeeded, m_Horizontal, m_HorizontalScrollbarVisibility, m_HorizontalScrollbar);
        }
        static void UpdateOneScrollbarVisibility(bool xScrollingNeeded, bool xAxisEnabled, ScrollbarVisibility scrollbarVisibility, Scrollbar scrollbar)
        {
            if (!scrollbar) return;
            if (scrollbarVisibility == ScrollbarVisibility.Permanent)
            {
                if (scrollbar.gameObject.activeSelf != xAxisEnabled) scrollbar.gameObject.SetActive(xAxisEnabled);
            }
            else if (scrollbar.gameObject.activeSelf != xScrollingNeeded) scrollbar.gameObject.SetActive(xScrollingNeeded);
        }

        void UpdateScrollbarLayout()
        {
            if (m_VSliderExpand && m_HorizontalScrollbar)
            {
                var r = m_HorizontalScrollbarRect;
                r.anchorMin = new Vector2(0, r.anchorMin.y);
                r.anchorMax = new Vector2(1, r.anchorMax.y);
                r.anchoredPosition = new Vector2(0, r.anchoredPosition.y);
                r.sizeDelta = vScrollingNeeded ? new Vector2(-(m_VSliderWidth + m_VerticalScrollbarSpacing), r.sizeDelta.y) : new Vector2(0, r.sizeDelta.y);
            }
            if (m_HSliderExpand && m_VerticalScrollbar)
            {
                var r = m_VerticalScrollbarRect;
                r.anchorMin = new Vector2(r.anchorMin.x, 0);
                r.anchorMax = new Vector2(r.anchorMax.x, 1);
                r.anchoredPosition = new Vector2(r.anchoredPosition.x, 0);
                r.sizeDelta = hScrollingNeeded ? new Vector2(r.sizeDelta.x, -(m_HSliderHeight + m_HorizontalScrollbarSpacing)) : new Vector2(r.sizeDelta.x, 0);
            }
        }

        protected void UpdateBounds()
        {
            m_ViewBounds = new Bounds(viewRect.rect.center, viewRect.rect.size);
            m_ContentBounds = GetBounds();
            if (m_Content == null) return;
            var contentSize = m_ContentBounds.size;
            var contentPos = m_ContentBounds.center;
            var contentPivot = m_Content.pivot;
            AdjustBounds(ref m_ViewBounds, ref contentPivot, ref contentSize, ref contentPos);
            m_ContentBounds.size = contentSize;
            m_ContentBounds.center = contentPos;
            if (movementType == MovementType.Clamped)
            {
                var delta = Vector2.zero;
                if (m_ViewBounds.max.x > m_ContentBounds.max.x) delta.x = Math.Min(m_ViewBounds.min.x - m_ContentBounds.min.x, m_ViewBounds.max.x - m_ContentBounds.max.x);
                else if (m_ViewBounds.min.x < m_ContentBounds.min.x) delta.x = Math.Max(m_ViewBounds.min.x - m_ContentBounds.min.x, m_ViewBounds.max.x - m_ContentBounds.max.x);
                if (m_ViewBounds.min.y < m_ContentBounds.min.y) delta.y = Math.Max(m_ViewBounds.min.y - m_ContentBounds.min.y, m_ViewBounds.max.y - m_ContentBounds.max.y);
                else if (m_ViewBounds.max.y > m_ContentBounds.max.y) delta.y = Math.Min(m_ViewBounds.min.y - m_ContentBounds.min.y, m_ViewBounds.max.y - m_ContentBounds.max.y);
                if (delta.sqrMagnitude > float.Epsilon)
                {
                    contentPos = m_Content.anchoredPosition + delta;
                    if (!m_Horizontal) contentPos.x = m_Content.anchoredPosition.x;
                    if (!m_Vertical) contentPos.y = m_Content.anchoredPosition.y;
                    AdjustBounds(ref m_ViewBounds, ref contentPivot, ref contentSize, ref contentPos);
                }
            }
        }

        internal static void AdjustBounds(ref Bounds viewBounds, ref Vector2 contentPivot, ref Vector3 contentSize, ref Vector3 contentPos)
        {
            // content smaller than the view keeps its pivot side lined up with the view
            var excess = viewBounds.size - contentSize;
            if (excess.x > 0) { contentPos.x -= excess.x * (contentPivot.x - 0.5f); contentSize.x = viewBounds.size.x; }
            if (excess.y > 0) { contentPos.y -= excess.y * (contentPivot.y - 0.5f); contentSize.y = viewBounds.size.y; }
        }

        Bounds GetBounds()
        {
            if (m_Content == null) return new Bounds();
            m_Content.GetWorldCorners(m_Corners);
            var viewWorldToLocalMatrix = viewRect.worldToLocalMatrix;
            return InternalGetBounds(m_Corners, ref viewWorldToLocalMatrix);
        }
        internal static Bounds InternalGetBounds(Vector3[] corners, ref Matrix4x4 viewWorldToLocalMatrix)
        {
            var vMin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue);
            var vMax = new Vector3(float.MinValue, float.MinValue, float.MinValue);
            for (int j = 0; j < 4; j++)
            {
                var v = viewWorldToLocalMatrix.MultiplyPoint3x4(corners[j]);
                vMin = Vector3.Min(v, vMin);
                vMax = Vector3.Max(v, vMax);
            }
            var bounds = new Bounds(vMin, Vector3.zero);
            bounds.Encapsulate(vMax);
            return bounds;
        }

        Vector2 CalculateOffset(Vector2 delta) => InternalCalculateOffset(ref m_ViewBounds, ref m_ContentBounds, m_Horizontal, m_Vertical, m_MovementType, ref delta);
        internal static Vector2 InternalCalculateOffset(ref Bounds viewBounds, ref Bounds contentBounds, bool horizontal, bool vertical, MovementType movementType, ref Vector2 delta)
        {
            var offset = Vector2.zero;
            if (movementType == MovementType.Unrestricted) return offset;
            Vector2 min = contentBounds.min, max = contentBounds.max;
            if (horizontal)
            {
                min.x += delta.x; max.x += delta.x;
                float maxOffset = viewBounds.max.x - max.x, minOffset = viewBounds.min.x - min.x;
                if (minOffset < -0.001f) offset.x = minOffset;
                else if (maxOffset > 0.001f) offset.x = maxOffset;
            }
            if (vertical)
            {
                min.y += delta.y; max.y += delta.y;
                float maxOffset = viewBounds.max.y - max.y, minOffset = viewBounds.min.y - min.y;
                if (maxOffset > 0.001f) offset.y = maxOffset;
                else if (minOffset < -0.001f) offset.y = minOffset;
            }
            return offset;
        }

        protected void SetDirty()
        {
            if (!IsActive()) return;
            LayoutRebuilder.MarkLayoutForRebuild(rectTransform);
        }
        protected void SetDirtyCaching()
        {
            if (!IsActive()) return;
            CanvasUpdateRegistry.RegisterCanvasElementForLayoutRebuild(this);
            LayoutRebuilder.MarkLayoutForRebuild(rectTransform);
            m_ViewRect = null;
        }
    }
}
