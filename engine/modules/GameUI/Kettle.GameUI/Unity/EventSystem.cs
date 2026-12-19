using System.Numerics;

namespace Kettle.GameUI;

/// <summary>What an input module gives the EventSystem each frame: the pointer in screen pixels from the bottom left,
/// its button, and the held navigation (move, submit, cancel).</summary>
internal struct UiFrameInput
{
    public bool HasPointer, Down, Submit, Cancel;
    public Vector2 Pointer, Move;
    /// <summary>Wheel notches this frame (+y away from the user).</summary>
    public Vector2 Scroll;
    /// <summary>The game UI's raw input: typing and editing keys, for a focused input field.</summary>
    public UiInput Raw;
}

/// <summary>Where the EventSystem's input comes from (Unity's BaseInputModule).</summary>
public abstract class BaseInputModule : Behaviour
{
    internal abstract void Read(GameUiSystem ui, ref UiFrameInput input);

    /// <summary>The game UI's own input (the window's mouse, arrows, Enter and Escape; or what a check fed in).</summary>
    internal static void ReadDefault(GameUiSystem ui, ref UiFrameInput input)
    {
        var i = ui.Input;
        float s = ui.Scale > 0 ? ui.Scale : 1;
        if (i.PointerCount > 0)
        {
            input.HasPointer = true;
            input.Pointer = new Vector2(i.Pointers[0].X * s, ui.Height - i.Pointers[0].Y * s);
            input.Down = i.Pointers[0].Down;
            input.Scroll = new Vector2(i.Pointers[0].ScrollX, i.Pointers[0].ScrollY);
        }
        input.Move = new Vector2((i.Right ? 1 : 0) - (i.Left ? 1 : 0), (i.Up ? 1 : 0) - (i.Down ? 1 : 0));
        input.Submit = i.Submit;
        input.Cancel = i.Cancel;
    }
}

/// <summary>Unity's old input module: here, the game UI's own input.</summary>
public sealed class StandaloneInputModule : BaseInputModule
{
    internal override void Read(GameUiSystem ui, ref UiFrameInput input) => ReadDefault(ui, ref input);
}

/// <summary>
/// Unity's EventSystem: the UI's selection, and each frame (before Update) the pointer and the pad turned into
/// hovers, presses, clicks, drags, moves and submits on Unity-style canvases, by what was drawn last frame (topmost
/// raycast target first, the event going to the Selectable on it or above it). Allocates nothing per frame.
/// </summary>
public class EventSystem : Behaviour
{
    static readonly List<EventSystem> systems = new();
    public static EventSystem current { get; set; }

    public Entity firstSelectedGameObject;
    public bool sendNavigationEvents = true;
    public int pixelDragThreshold = 10;
    Entity selected;
    public Entity currentSelectedGameObject => selected != null && selected.scene != null && selected.scene.IsValid() ? selected : null;
    public bool alreadySelecting { get; private set; }
    public BaseInputModule currentInputModule => GetComponent<BaseInputModule>();

    // per-frame state
    bool wasDown, wasSubmit, overUi;
    Selectable hovered, pressedOn;
    Vector2 lastMove;
    float repeatIn;
    int moves;

    protected override void OnEnable()
    {
        if (!systems.Contains(this)) systems.Add(this);
        current ??= this;
    }
    protected override void OnDisable()
    {
        systems.Remove(this);
        if (current == this) current = systems.Count > 0 ? systems[^1] : null;
    }
    protected override void Start()
    {
        if (firstSelectedGameObject != null && currentSelectedGameObject == null) SetSelectedGameObject(firstSelectedGameObject);
    }

    public void SetSelectedGameObject(Entity selection)
    {
        if (alreadySelecting || selection == selected) return;
        alreadySelecting = true;
        try
        {
            Of(selected)?.OnDeselect();
            selected = selection;
            Of(selected)?.OnSelect();
        }
        finally { alreadySelecting = false; }
    }
    public void SetSelectedGameObject(Entity selection, object pointer) => SetSelectedGameObject(selection);

    /// <summary>Whether the pointer was over a raycast target last frame.</summary>
    public bool IsPointerOverGameObject() => overUi;
    public bool IsPointerOverGameObject(int pointerId) => overUi;

    static Selectable Of(Entity e) => e?.GetComponent<Selectable>();

    /// <summary>One frame of UI input for the game UI's runtime (called before Update).</summary>
    internal static void Process(GameUiSystem ui, float dt)
    {
        var es = current;
        if (ui.Runtime == null) return;
        if (es == null || !es.isActiveAndEnabled || es.scene?.runtime != ui.Runtime)
        {
            // another runtime's (an earlier run, a reloaded game): this runtime's own, latest first
            es = null;
            for (int i = systems.Count - 1; i >= 0 && es == null; i--)
                if (systems[i].isActiveAndEnabled && systems[i].scene?.runtime == ui.Runtime) es = systems[i];
            if (es == null) return;
            current = es;
        }
        var input = new UiFrameInput();
        var module = es.currentInputModule;
        if (module != null && module.enabled) module.Read(ui, ref input);
        else BaseInputModule.ReadDefault(ui, ref input);
        input.Raw = ui.Input;
        es.Step(ui.Drawer, input, dt);
    }

    void Step(CanvasDrawer drawer, in UiFrameInput input, float dt)
    {
        // the pointer
        Selectable over = null;
        overUi = false;
        if (input.HasPointer)
        {
            var g = drawer.HitTest(input.Pointer);
            overUi = g != null;
            over = g?.GetComponentInParent<Selectable>();
            if (over != null && (over.drawnBy != drawer || !over.isActiveAndEnabled)) over = null;
        }
        if (hovered != over)
        {
            if (hovered != null) hovered.hovered = false;
            hovered = over;
            if (hovered != null) hovered.hovered = true;
        }
        if (input.Down && !wasDown)
        {
            pressedOn = over;
            if (over != null)
            {
                over.pressed = true;
                if (over.IsInteractable() && over.navigation.mode != Navigation.Mode.None) SetSelectedGameObject(over.entity);
                over.PointerDown(input.Pointer);
            }
            else if (overUi || !input.HasPointer) { }
            else SetSelectedGameObject(null);
        }
        else if (input.Down && pressedOn != null) pressedOn.PointerDrag(input.Pointer);
        else if (!input.Down && wasDown && pressedOn != null)
        {
            var was = pressedOn;
            pressedOn = null;
            was.pressed = false;
            if (was == over) was.PointerClick();
        }
        wasDown = input.Down;

        // the wheel: to the scroll view under the pointer
        if (input.Scroll != Vector2.Zero && input.HasPointer && drawer.HitTest(input.Pointer) is { } under)
            under.GetComponentInParent<ScrollRect>()?.OnScroll(input.Scroll);

        // typing: to the focused input field (it takes Submit and the arrows itself)
        var typing = currentSelectedGameObject?.GetComponent<TMP_InputField>();
        if (typing != null && typing.isFocused && typing.isActiveAndEnabled)
        {
            typing.Type(input.Raw, dt);
            wasSubmit = input.Submit;
            return;
        }

        // the pad and the arrows: a move on the first push, then again after half a second, ten a second
        var sel = Of(currentSelectedGameObject);
        if (sendNavigationEvents)
        {
            var move = input.Move;
            if (move.LengthSquared() < 0.36f) { lastMove = Vector2.Zero; moves = 0; }
            else
            {
                var dir = MathF.Abs(move.X) >= MathF.Abs(move.Y) ? new Vector2(MathF.Sign(move.X), 0) : new Vector2(0, MathF.Sign(move.Y));
                bool fire;
                if (dir != lastMove) { fire = true; moves = 0; lastMove = dir; repeatIn = 0.5f; }
                else { repeatIn -= dt; fire = repeatIn <= 0; if (fire) repeatIn += 0.1f; }
                if (fire && sel != null && sel.isActiveAndEnabled)
                {
                    moves++;
                    if (!sel.OnMove(dir))
                    {
                        var next = dir.X < 0 ? sel.FindSelectableOnLeft() : dir.X > 0 ? sel.FindSelectableOnRight()
                                 : dir.Y > 0 ? sel.FindSelectableOnUp() : sel.FindSelectableOnDown();
                        if (next != null) SetSelectedGameObject(next.entity);
                    }
                }
            }
            if (input.Submit && !wasSubmit && sel != null && sel.isActiveAndEnabled) sel.OnSubmit();
        }
        wasSubmit = input.Submit;
    }

    /// <summary>Every Selectable's tint for its state, after the frame's input.</summary>
    internal static void ApplyStates(CanvasDrawer drawer)
    {
        foreach (var s in Selectable.allSelectables) if (s.drawnBy == drawer) s.ApplyState();
    }
}
