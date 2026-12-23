using System.Numerics;

namespace Kettle.GameUI;

/// <summary>The tints a Selectable puts on its target graphic in each state (Unity's ColorBlock).</summary>
public struct ColorBlock : IEquatable<ColorBlock>
{
    public Color normalColor, highlightedColor, pressedColor, selectedColor, disabledColor;
    public float colorMultiplier, fadeDuration;

    public static ColorBlock defaultColorBlock => new()
    {
        normalColor = new Color(1, 1, 1, 1),
        highlightedColor = new Color(0.9608f, 0.9608f, 0.9608f, 1),
        pressedColor = new Color(0.7843f, 0.7843f, 0.7843f, 1),
        selectedColor = new Color(0.9608f, 0.9608f, 0.9608f, 1),
        disabledColor = new Color(0.7843f, 0.7843f, 0.7843f, 0.502f),
        colorMultiplier = 1,
        fadeDuration = 0.1f,
    };

    public bool Equals(ColorBlock o) => normalColor.Equals(o.normalColor) && highlightedColor.Equals(o.highlightedColor) && pressedColor.Equals(o.pressedColor)
        && selectedColor.Equals(o.selectedColor) && disabledColor.Equals(o.disabledColor) && colorMultiplier == o.colorMultiplier && fadeDuration == o.fadeDuration;
    public override bool Equals(object o) => o is ColorBlock b && Equals(b);
    public override int GetHashCode() => HashCode.Combine(normalColor, highlightedColor, pressedColor, selectedColor, disabledColor, colorMultiplier, fadeDuration);
}

/// <summary>Where a pad or the arrow keys move the selection from a Selectable (Unity's Navigation).</summary>
public struct Navigation
{
    [Flags] public enum Mode { None = 0, Horizontal = 1, Vertical = 2, Automatic = 3, Explicit = 4 }
    public Mode mode;
    public bool wrapAround;
    public Selectable selectOnUp, selectOnDown, selectOnLeft, selectOnRight;
    public static Navigation defaultNavigation => new() { mode = Mode.Automatic };
}

/// <summary>
/// Something the pointer and the pad can select (Unity's Selectable): it tints its target graphic for its state
/// (normal, highlighted under the pointer, pressed, selected, disabled), and the EventSystem moves the selection
/// between them by <see cref="navigation"/>.
/// </summary>
public class Selectable : Behaviour
{
    public enum Transition { None, ColorTint, SpriteSwap, Animation }
    protected enum SelectionState { Normal, Highlighted, Pressed, Selected, Disabled }

    public bool interactable { get => m_Interactable; set { m_Interactable = value; if (!value && EventSystem.current?.currentSelectedGameObject == entity) EventSystem.current.SetSelectedGameObject(null); } }
    [SerializeField] bool m_Interactable = true;
    public Transition transition = Transition.ColorTint;
    public ColorBlock colors = ColorBlock.defaultColorBlock;
    public Navigation navigation = Navigation.defaultNavigation;
    public Graphic targetGraphic;
    public Image image { get => targetGraphic as Image; set => targetGraphic = value; }

    internal bool hovered, pressed;
    // set by the canvas drawer as it draws: where it was
    internal Rect screenRect;   // in screen pixels from the bottom left
    internal CanvasDrawer drawnBy;
    internal long drawnFrame = -1;

    static readonly List<Selectable> all = new();
    internal static List<Selectable> allSelectables => all;
    public static Selectable[] allSelectablesArray => all.Where(s => s.isActiveAndEnabled).ToArray();
    public static int allSelectableCount => all.Count;

    /// <summary>Clicks, as a pointer would, the first active selectable whose text (a TMP_Text on it or under it) reads
    /// <paramref name="label"/>, case and outer spaces aside: for scripted runs of a built game (the player's
    /// <c>--click</c>). False when none does.</summary>
    public static bool ClickLabelled(string label)
    {
        label = label.Trim();
        foreach (var s in all.ToArray())
        {
            if (!s.isActiveAndEnabled) continue;
            foreach (var t in s.GetComponentsInChildren<TMP_Text>(false))
                if (string.Equals(t.text.Trim(), label, StringComparison.OrdinalIgnoreCase)) { s.PointerClick(); return true; }
        }
        return false;
    }

    /// <summary>What the EventSystem has selected (where a pad's A would press), as its name and the text on it or
    /// under it: for scripted runs of a built game (the player's <c>--selected</c>).</summary>
    public static string DescribeSelected()
    {
        var e = EventSystem.current?.currentSelectedGameObject;
        if (e == null) return "nothing";
        foreach (var t in e.GetComponentsInChildren<TMP_Text>(false))
            if (!string.IsNullOrWhiteSpace(t.text)) return $"{e.name} \"{t.text.Trim()}\"";
        return e.name;
    }

    protected override void Awake()
    {
        if (targetGraphic == null) targetGraphic = GetComponent<Graphic>();
    }
    protected override void OnEnable() { if (!all.Contains(this)) all.Add(this); }
    protected override void OnDisable()
    {
        all.Remove(this);
        hovered = pressed = false;
        if (EventSystem.current?.currentSelectedGameObject == entity) EventSystem.current.SetSelectedGameObject(null);
        Tint(Color.white);
    }

    public virtual bool IsInteractable() => m_Interactable && GroupsAllow();

    // every CanvasGroup above allows interaction (up to one that ignores its parents)
    bool GroupsAllow()
    {
        for (var e = entity; e != null; e = e.parent)
        {
            var cs = e.components;
            for (int i = 0; i < cs.Count; i++)
                if (cs[i] is CanvasGroup g && g.enabled)
                {
                    if (!g.interactable) return false;
                    if (g.ignoreParentGroups) return true;
                }
        }
        return true;
    }
    public bool IsHighlighted() => hovered && IsInteractable();
    protected bool IsPressed() => pressed && hovered && IsInteractable();

    /// <summary>Makes this the EventSystem's selection.</summary>
    public virtual void Select() => EventSystem.current?.SetSelectedGameObject(entity);
    public virtual void OnSelect() { }
    public virtual void OnDeselect() { }
    /// <summary>A move from the pad or arrows while selected; returns false to let the EventSystem move the selection.</summary>
    internal virtual bool OnMove(Vector2 dir) => false;
    internal virtual void OnSubmit() { }
    internal virtual void PointerDown(Vector2 at) { }
    internal virtual void PointerDrag(Vector2 at) { }
    internal virtual void PointerClick() { }

    protected SelectionState currentSelectionState
    {
        get
        {
            if (!IsInteractable()) return SelectionState.Disabled;
            if (pressed && hovered) return SelectionState.Pressed;
            if (EventSystem.current?.currentSelectedGameObject == entity) return SelectionState.Selected;
            if (hovered) return SelectionState.Highlighted;
            return SelectionState.Normal;
        }
    }

    /// <summary>Puts this state's tint on the target graphic (instantly; Unity fades over fadeDuration).</summary>
    internal void ApplyState()
    {
        if (transition != Transition.ColorTint) { Tint(Color.white); return; }
        var c = currentSelectionState switch
        {
            SelectionState.Disabled => colors.disabledColor,
            SelectionState.Pressed => colors.pressedColor,
            SelectionState.Selected => colors.selectedColor,
            SelectionState.Highlighted => colors.highlightedColor,
            _ => colors.normalColor,
        };
        float k = colors.colorMultiplier;
        Tint(new Color(c.r * k, c.g * k, c.b * k, c.a * k));
    }

    void Tint(Color c) { if (targetGraphic != null) targetGraphic.tint = c; }

    // ---- navigation ----

    public Selectable FindSelectableOnUp() => navigation.mode == Navigation.Mode.Explicit ? navigation.selectOnUp : (navigation.mode & Navigation.Mode.Vertical) != 0 ? FindSelectable(new Vector2(0, 1)) : null;
    public Selectable FindSelectableOnDown() => navigation.mode == Navigation.Mode.Explicit ? navigation.selectOnDown : (navigation.mode & Navigation.Mode.Vertical) != 0 ? FindSelectable(new Vector2(0, -1)) : null;
    public Selectable FindSelectableOnLeft() => navigation.mode == Navigation.Mode.Explicit ? navigation.selectOnLeft : (navigation.mode & Navigation.Mode.Horizontal) != 0 ? FindSelectable(new Vector2(-1, 0)) : null;
    public Selectable FindSelectableOnRight() => navigation.mode == Navigation.Mode.Explicit ? navigation.selectOnRight : (navigation.mode & Navigation.Mode.Horizontal) != 0 ? FindSelectable(new Vector2(1, 0)) : null;

    /// <summary>The nearest selectable on screen in a direction (Unity's scoring: how far along it, over the distance
    /// squared, measured from this one's edge), or with wrap-around the farthest back the other way.</summary>
    public Selectable FindSelectable(Vector3 dir) => FindSelectable(new Vector2(dir.X, dir.Y));

    Selectable FindSelectable(Vector2 dir)
    {
        dir = Vector2.Normalize(dir);
        var c = Center(screenRect);
        var from = c + dir * HalfExtentAlong(screenRect, dir);
        Selectable best = null, far = null;
        float bestScore = float.NegativeInfinity, farScore = float.NegativeInfinity;
        foreach (var s in all)
        {
            if (s == this || s.drawnBy != drawnBy || !s.Navigable()) continue;
            var to = Center(s.screenRect) - from;
            float along = Vector2.Dot(dir, to);
            if (along <= 0)
            {
                if (!navigation.wrapAround) continue;
                float back = -Vector2.Dot(dir, Center(s.screenRect) - c);
                if (back > farScore) { farScore = back; far = s; }
                continue;
            }
            float score = along / to.LengthSquared();
            if (score > bestScore) { bestScore = score; best = s; }
        }
        return best ?? (navigation.wrapAround ? far : null);
    }

    internal bool Navigable() => isActiveAndEnabled && IsInteractable() && navigation.mode != Navigation.Mode.None && drawnBy != null && drawnFrame == drawnBy.Draws;

    static Vector2 Center(Rect r) => new(r.x + r.width * 0.5f, r.y + r.height * 0.5f);
    static float HalfExtentAlong(Rect r, Vector2 dir) => MathF.Abs(dir.X) * r.width * 0.5f + MathF.Abs(dir.Y) * r.height * 0.5f;
}

/// <summary>Unity's Button: <see cref="onClick"/> on a click, or Submit while selected.</summary>
public class Button : Selectable
{
    public class ButtonClickedEvent : UnityEvent { }
    public ButtonClickedEvent onClick { get; set; } = new();
    internal override void PointerClick() { if (IsInteractable()) onClick.Invoke(); }
    internal override void OnSubmit() { if (IsInteractable()) onClick.Invoke(); }
}

/// <summary>Unity's Toggle: flips <see cref="isOn"/> on a click or Submit and shows its <see cref="graphic"/> while on.</summary>
public class Toggle : Selectable
{
    public class ToggleEvent : UnityEvent<bool> { }
    public ToggleEvent onValueChanged { get; set; } = new();
    public Graphic graphic;
    public ToggleGroup group { get => toggleGroup; set { toggleGroup?.Unregister(this); toggleGroup = value; toggleGroup?.Register(this); } }
    ToggleGroup toggleGroup;
    bool on;
    public bool isOn { get => on; set => Set(value, true); }
    public void SetIsOnWithoutNotify(bool value) => Set(value, false);

    void Set(bool value, bool notify)
    {
        if (on == value) { Show(); return; }
        on = value;
        if (on) toggleGroup?.TurnOthersOff(this);
        Show();
        if (notify) onValueChanged.Invoke(on);
    }
    void Show() { if (graphic != null) graphic.tint = new Color(graphic.tint.r, graphic.tint.g, graphic.tint.b, on ? 1 : 0); }
    protected override void Start() => Show();
    internal override void PointerClick() { if (IsInteractable()) Flip(); }
    internal override void OnSubmit() { if (IsInteractable()) Flip(); }
    void Flip() { if (on && toggleGroup != null && !toggleGroup.allowSwitchOff) return; isOn = !on; }
}

/// <summary>Keeps at most one of its toggles on (Unity's ToggleGroup).</summary>
public class ToggleGroup : Behaviour
{
    public bool allowSwitchOff;
    readonly List<Toggle> toggles = new();
    internal void Register(Toggle t) { if (!toggles.Contains(t)) toggles.Add(t); }
    internal void Unregister(Toggle t) => toggles.Remove(t);
    internal void TurnOthersOff(Toggle keep) { foreach (var t in toggles.ToArray()) if (t != keep && toggles.Contains(t)) t.isOn = false; }   // (a listener may take toggles out)
    public bool AnyTogglesOn() => toggles.Any(t => t.isOn);
    public void SetAllTogglesOff(bool sendCallback = true) { foreach (var t in toggles.ToArray()) if (sendCallback) t.isOn = false; else t.SetIsOnWithoutNotify(false); }
}

/// <summary>Unity's Slider: a value between <see cref="minValue"/> and <see cref="maxValue"/>, dragged with the pointer
/// or stepped with left/right, shown by stretching <see cref="fillRect"/> and moving <see cref="handleRect"/>.</summary>
public class Slider : Selectable
{
    public enum Direction { LeftToRight, RightToLeft, BottomToTop, TopToBottom }
    public class SliderEvent : UnityEvent<float> { }
    public SliderEvent onValueChanged { get; set; } = new();
    public RectTransform fillRect, handleRect;
    public Direction direction = Direction.LeftToRight;
    public float minValue, maxValue = 1;
    public bool wholeNumbers;
    float current;

    public float value { get => current; set => Set(value, true); }
    public float normalizedValue
    {
        get => MathF.Abs(maxValue - minValue) < 1e-6f ? 0 : (current - minValue) / (maxValue - minValue);
        set => this.value = minValue + (maxValue - minValue) * value;
    }
    public void SetValueWithoutNotify(float input) => Set(input, false);
    public void SetDirection(Direction d, bool includeRectLayouts) => direction = d;

    void Set(float input, bool notify)
    {
        float v = Math.Clamp(input, MathF.Min(minValue, maxValue), MathF.Max(minValue, maxValue));
        if (wholeNumbers) v = MathF.Round(v);
        bool changed = v != current;
        current = v;
        Show();
        if (changed && notify) onValueChanged.Invoke(v);
    }

    bool Vertical => direction is Direction.BottomToTop or Direction.TopToBottom;
    bool Reversed => direction is Direction.RightToLeft or Direction.TopToBottom;

    void Show()
    {
        float t = normalizedValue;
        int axis = Vertical ? 1 : 0;
        if (fillRect != null)
        {
            Vector2 min = Vector2.Zero, max = Vector2.One;
            if (Reversed) Set(ref min, axis, 1 - t); else Set(ref max, axis, t);
            fillRect.anchorMin = min; fillRect.anchorMax = max;
        }
        if (handleRect != null)
        {
            Vector2 min = Vector2.Zero, max = Vector2.One;
            float at = Reversed ? 1 - t : t;
            Set(ref min, axis, at); Set(ref max, axis, at);
            handleRect.anchorMin = min; handleRect.anchorMax = max;
        }
        static void Set(ref Vector2 v, int axis, float x) { if (axis == 0) v.X = x; else v.Y = x; }
    }

    protected override void Start() => Show();

    internal override bool OnMove(Vector2 dir)
    {
        bool along = Vertical ? dir.Y != 0 && MathF.Abs(dir.Y) >= MathF.Abs(dir.X) : dir.X != 0 && MathF.Abs(dir.X) >= MathF.Abs(dir.Y);
        if (!along || !IsInteractable()) return false;
        float sign = (Vertical ? MathF.Sign(dir.Y) : MathF.Sign(dir.X)) * (Reversed ? -1 : 1);
        float step = wholeNumbers ? 1 : (maxValue - minValue) * 0.1f;
        value = current + sign * step;
        return true;
    }

    internal override void PointerDown(Vector2 at) => PointerDrag(at);
    internal override void PointerDrag(Vector2 at)
    {
        if (!IsInteractable()) return;
        var r = screenRect;
        float t = Vertical ? (r.height > 0 ? (at.Y - r.y) / r.height : 0) : (r.width > 0 ? (at.X - r.x) / r.width : 0);
        t = Math.Clamp(t, 0, 1);
        normalizedValue = Reversed ? 1 - t : t;
    }
}
