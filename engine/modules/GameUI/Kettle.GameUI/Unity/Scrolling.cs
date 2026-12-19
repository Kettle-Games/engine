using System.Numerics;

namespace Kettle.GameUI;

/// <summary>
/// Unity's Scrollbar: a handle of <see cref="size"/> (a fraction of the track) at <see cref="value"/> (0 to 1 along
/// <see cref="direction"/>), dragged with the pointer, stepped with the pad, and driven by a ScrollRect. The handle's
/// anchors are set to its place in its parent (the sliding area).
/// </summary>
public class Scrollbar : Selectable
{
    public enum Direction { LeftToRight, RightToLeft, BottomToTop, TopToBottom }
    public enum Axis { Horizontal, Vertical }
    public class ScrollEvent : UnityEvent<float> { }

    public RectTransform handleRect;
    public Direction direction = Direction.LeftToRight;
    public int numberOfSteps;
    public ScrollEvent onValueChanged { get; set; } = new();
    /// <summary>What's saved (Unity's names); <see cref="value"/> and <see cref="size"/> read them.</summary>
    [SerializeField] float m_Value, m_Size = 0.2f;
    float grab;
    float current { get => m_Value; set => m_Value = value; }
    float handleSize { get => m_Size; set => m_Size = value; }

    public float value { get => Stepped(current); set => Set(value, true); }
    public void SetValueWithoutNotify(float input) => Set(input, false);
    public float size { get => handleSize; set { handleSize = Math.Clamp(value, 0, 1); Show(); } }
    public void SetDirection(Direction d, bool includeRectLayouts) { direction = d; Show(); }

    float Stepped(float v) => numberOfSteps > 1 ? MathF.Round(v * (numberOfSteps - 1)) / (numberOfSteps - 1) : v;

    void Set(float input, bool notify)
    {
        float v = Stepped(Math.Clamp(input, 0, 1));
        bool changed = v != Stepped(current);
        current = v;
        Show();
        if (changed && notify) onValueChanged.Invoke(v);
    }

    bool Vertical => direction is Direction.BottomToTop or Direction.TopToBottom;
    bool Reversed => direction is Direction.RightToLeft or Direction.TopToBottom;

    void Show()
    {
        if (handleRect == null) return;
        int axis = Vertical ? 1 : 0;
        float t = Reversed ? 1 - value : value;
        float start = t * (1 - handleSize);
        Vector2 min = Vector2.Zero, max = Vector2.One;
        if (axis == 0) { min.X = start; max.X = start + handleSize; } else { min.Y = start; max.Y = start + handleSize; }
        handleRect.anchorMin = min;
        handleRect.anchorMax = max;
    }

    protected override void Start() => Show();

    internal override bool OnMove(Vector2 dir)
    {
        bool along = Vertical ? dir.Y != 0 && MathF.Abs(dir.Y) >= MathF.Abs(dir.X) : dir.X != 0 && MathF.Abs(dir.X) >= MathF.Abs(dir.Y);
        if (!along || !IsInteractable()) return false;
        float sign = (Vertical ? MathF.Sign(dir.Y) : MathF.Sign(dir.X)) * (Reversed ? -1 : 1);
        value = current + sign * (numberOfSteps > 1 ? 1f / (numberOfSteps - 1) : 0.1f);
        return true;
    }

    // the pointer in the track, 0 to 1 along the axis
    float Along(Vector2 at)
    {
        var r = screenRect;
        float t = Vertical ? (r.height > 0 ? (at.Y - r.y) / r.height : 0) : (r.width > 0 ? (at.X - r.x) / r.width : 0);
        return Reversed ? 1 - t : t;
    }

    internal override void PointerDown(Vector2 at)
    {
        if (!IsInteractable()) return;
        float t = Along(at), start = current * (1 - handleSize);
        // on the handle: hold it where it was taken; off it: jump so the handle's middle is under the pointer
        grab = t >= start && t <= start + handleSize ? t - start : handleSize * 0.5f;
        PointerDrag(at);
    }

    internal override void PointerDrag(Vector2 at)
    {
        if (!IsInteractable()) return;
        float room = 1 - handleSize;
        value = room > 1e-5f ? (Along(at) - grab) / room : 0;
    }
}

/// <summary>
/// Unity's ScrollRect: <see cref="content"/> moved inside <see cref="viewport"/> by the mouse wheel and by its
/// scrollbars, kept inside it (Clamped and Elastic both clamp here), with scrollbars sized to the view and hidden
/// while everything fits (AutoHide). The pointer dragging the content itself isn't done yet.
/// </summary>
[RequireComponent(typeof(RectTransform))]
public class ScrollRect : Behaviour
{
    public enum MovementType { Unrestricted, Elastic, Clamped }
    public enum ScrollbarVisibility { Permanent, AutoHide, AutoHideAndExpandViewport }
    public class ScrollRectEvent : UnityEvent<Vector2> { }

    public RectTransform content;
    public RectTransform viewport { get => m_Viewport; set => m_Viewport = value; }
    [SerializeField] RectTransform m_Viewport;
    public bool horizontal = true, vertical = true;
    public MovementType movementType = MovementType.Elastic;
    public float elasticity = 0.1f;
    public bool inertia = true;
    public float decelerationRate = 0.135f;
    public float scrollSensitivity = 1;
    public Vector2 velocity { get; set; }
    public ScrollRectEvent onValueChanged { get; set; } = new();
    public ScrollbarVisibility horizontalScrollbarVisibility, verticalScrollbarVisibility;
    public float horizontalScrollbarSpacing, verticalScrollbarSpacing;

    /// <summary>What's saved (Unity's names); the properties read them.</summary>
    [SerializeField] Scrollbar m_HorizontalScrollbar, m_VerticalScrollbar;
    Scrollbar hookedH, hookedV;   // the bars listened to
    Scrollbar hBar => m_HorizontalScrollbar;
    Scrollbar vBar => m_VerticalScrollbar;
    public Scrollbar horizontalScrollbar { get => m_HorizontalScrollbar; set { m_HorizontalScrollbar = value; Hook(); } }
    public Scrollbar verticalScrollbar { get => m_VerticalScrollbar; set { m_VerticalScrollbar = value; Hook(); } }

    // listens to the bars it has now (saved ones too, from OnEnable)
    void Hook()
    {
        if (hookedH != m_HorizontalScrollbar)
        {
            hookedH?.onValueChanged.RemoveListener(OnHorizontalBar);
            hookedH = m_HorizontalScrollbar;
            hookedH?.onValueChanged.AddListener(OnHorizontalBar);
        }
        if (hookedV != m_VerticalScrollbar)
        {
            hookedV?.onValueChanged.RemoveListener(OnVerticalBar);
            hookedV = m_VerticalScrollbar;
            hookedV?.onValueChanged.AddListener(OnVerticalBar);
        }
    }
    protected override void OnEnable() => Hook();
    void OnHorizontalBar(float v) { if (!syncing) SetNormalized(v, 0); }
    void OnVerticalBar(float v) { if (!syncing) SetNormalized(v, 1); }
    bool syncing;

    RectTransform View => m_Viewport ?? transform as RectTransform;

    // the content's and the view's extents along an axis, in the view's own space
    bool Extents(int axis, out float contentMin, out float contentSize, out float viewMin, out float viewSize)
    {
        contentMin = contentSize = viewMin = viewSize = 0;
        var v = View;
        if (content == null || v == null) return false;
        var vr = v.rect;
        var cr = content.rect;
        // the content's rectangle in the view's space: its local position (relative to its parent, normally the view)
        var offset = content.entity.parent == v.entity ? new Vector2(content.localPosition.X, content.localPosition.Y) : Vector2.Zero;
        contentMin = (axis == 0 ? cr.x + offset.X : cr.y + offset.Y);
        contentSize = axis == 0 ? cr.width : cr.height;
        viewMin = axis == 0 ? vr.x : vr.y;
        viewSize = axis == 0 ? vr.width : vr.height;
        return true;
    }

    /// <summary>0: scrolled to the left (bottom), 1: to the right (top).</summary>
    public float horizontalNormalizedPosition { get => Normalized(0); set => SetNormalized(value, 0); }
    public float verticalNormalizedPosition { get => Normalized(1); set => SetNormalized(value, 1); }
    public Vector2 normalizedPosition { get => new(Normalized(0), Normalized(1)); set { SetNormalized(value.X, 0); SetNormalized(value.Y, 1); } }

    float Normalized(int axis)
    {
        if (!Extents(axis, out float cMin, out float cSize, out float vMin, out float vSize)) return 0;
        float hidden = cSize - vSize;
        if (hidden <= 0) return vMin > cMin ? 1 : 0;
        return Math.Clamp((vMin - cMin) / hidden, 0, 1);
    }

    void SetNormalized(float value, int axis)
    {
        if (!Extents(axis, out float cMin, out float cSize, out float vMin, out float vSize)) return;
        float hidden = cSize - vSize;
        float want = vMin - Math.Clamp(value, 0, 1) * MathF.Max(0, hidden);
        Move(axis, want - cMin);
    }

    void Move(int axis, float by)
    {
        if (MathF.Abs(by) < 1e-4f || content == null) return;
        var p = content.anchoredPosition;
        if (axis == 0) p.X += by; else p.Y += by;
        content.anchoredPosition = p;
        onValueChanged.Invoke(normalizedPosition);
    }

    /// <summary>The wheel over it: <paramref name="delta"/> notches (+y away from the user, which scrolls up).</summary>
    public virtual void OnScroll(Vector2 delta)
    {
        if (!isActiveAndEnabled || content == null) return;
        // Unity: up on the wheel moves the content down (shows what's above); a lone axis takes either wheel
        if (vertical && !horizontal) { if (MathF.Abs(delta.X) > MathF.Abs(delta.Y)) delta.Y = delta.X; delta.X = 0; }
        if (horizontal && !vertical) { if (MathF.Abs(delta.Y) > MathF.Abs(delta.X)) delta.X = delta.Y; delta.Y = 0; }
        var move = new Vector2(delta.X, -delta.Y) * scrollSensitivity;
        if (horizontal) Move(0, move.X);
        if (vertical) Move(1, move.Y);
        Clamp();
        Sync();
    }

    public void StopMovement() => velocity = Vector2.Zero;

    void Clamp()
    {
        if (movementType == MovementType.Unrestricted) return;
        for (int axis = 0; axis < 2; axis++)
        {
            if (!Extents(axis, out float cMin, out float cSize, out float vMin, out float vSize)) return;
            float cMax = cMin + cSize, vMax = vMin + vSize;
            float by = 0;
            if (cSize <= vSize) by = axis == 1 ? vMax - cMax : vMin - cMin;   // all of it fits: kept at the top (left)
            else if (cMin > vMin) by = vMin - cMin;
            else if (cMax < vMax) by = vMax - cMax;
            Move(axis, by);
        }
    }

    // the scrollbars: sized to the view, placed at the position, hidden while everything fits (AutoHide)
    void Sync()
    {
        syncing = true;
        try
        {
            for (int axis = 0; axis < 2; axis++)
            {
                var bar = axis == 0 ? hBar : vBar;
                if (bar == null || !Extents(axis, out _, out float cSize, out _, out float vSize)) continue;
                var visibility = axis == 0 ? horizontalScrollbarVisibility : verticalScrollbarVisibility;
                bool needed = cSize > vSize + 0.01f;
                if (visibility != ScrollbarVisibility.Permanent && bar.entity.activeSelf != needed) bar.entity.SetActive(needed);
                bar.size = cSize > 0 ? Math.Clamp(vSize / cSize, 0, 1) : 1;
                bar.SetValueWithoutNotify(Normalized(axis));
            }
        }
        finally { syncing = false; }
    }

    protected override void LateUpdate()
    {
        Hook();
        Clamp();
        Sync();
    }
}
