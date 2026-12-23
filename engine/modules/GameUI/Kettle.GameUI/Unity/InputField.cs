using System.Numerics;

namespace Kettle.GameUI;

/// <summary>
/// TextMesh Pro's input field: a line of text typed while it has focus (it takes focus when selected, by a click or
/// the pad, and loses it when deselected, on Enter or Escape). It shows its text in <see cref="textComponent"/> and
/// <see cref="placeholder"/> while empty. <see cref="onValidateInput"/> may change or refuse ('\0') each character;
/// <see cref="characterLimit"/> caps the length. Editing: Backspace, Delete, the arrows, Home, End, and Ctrl+C/X/V
/// on the whole text. The caret and selection aren't drawn yet.
/// </summary>
public class TMP_InputField : Selectable
{
    public enum ContentType { Standard, Autocorrected, IntegerNumber, DecimalNumber, Alphanumeric, Name, EmailAddress, Password, Pin, Custom }
    public enum LineType { SingleLine, MultiLineSubmit, MultiLineNewline }
    public enum InputType { Standard, AutoCorrect, Password }
    public enum CharacterValidation { None, Digit, Integer, Decimal, Alphanumeric, Name, Regex, EmailAddress, CustomValidator }
    public delegate char OnValidateInput(string text, int charIndex, char addedChar);
    public class OnChangeEvent : UnityEvent<string> { }
    public class SubmitEvent : UnityEvent<string> { }
    public class SelectionEvent : UnityEvent<string> { }

    public TMP_Text textComponent;
    public RectTransform textViewport;
    public Graphic placeholder;
    public int characterLimit;
    public ContentType contentType;
    public LineType lineType;
    public InputType inputType;
    public CharacterValidation characterValidation;
    public bool readOnly;
    public bool restoreOriginalTextOnEscape = true;
    public bool customCaretColor;
    public Color caretColor = new(0.196f, 0.196f, 0.196f, 1);
    public Color selectionColor = new(0.659f, 0.808f, 1, 0.753f);
    public float caretBlinkRate = 0.85f;
    public int caretWidth = 1;
    public char asteriskChar = '*';
    public bool onFocusSelectAll = true;
    public bool resetOnDeActivation = true;
    public bool shouldHideMobileInput, shouldHideSoftKeyboard;
    public OnValidateInput onValidateInput { get; set; }
    public OnChangeEvent onValueChanged { get; set; } = new();
    public SubmitEvent onEndEdit { get; set; } = new();
    public SubmitEvent onSubmit { get; set; } = new();
    public SelectionEvent onSelect { get; set; } = new();
    public SelectionEvent onDeselect { get; set; } = new();

    [SerializeField] string m_Text = "";
    string original = "";
    int caret;
    bool focused;
    // the editing keys' last state, and the repeat of the one held
    readonly bool[] held = new bool[(int)UiKey.Count];
    float repeatIn;

    /// <summary>The text; setting it notifies <see cref="onValueChanged"/> (when it changes).</summary>
    public string text { get => m_Text ??= ""; set => Set(value, true); }
    public void SetTextWithoutNotify(string input) => Set(input, false);
    public bool isFocused => focused;
    public int caretPosition { get => caret; set => caret = Math.Clamp(value, 0, text.Length); }
    public int stringPosition { get => caretPosition; set => caretPosition = value; }
    public int selectionAnchorPosition { get => caret; set { } }
    public int selectionFocusPosition { get => caret; set { } }
    public bool multiLine => lineType != LineType.SingleLine;

    void Set(string value, bool notify)
    {
        value ??= "";
        if (characterLimit > 0 && value.Length > characterLimit) value = value[..characterLimit];
        bool changed = value != m_Text;
        m_Text = value;
        caret = Math.Clamp(caret, 0, value.Length);
        Show();
        if (changed && notify) onValueChanged.Invoke(value);
    }

    void Show()
    {
        if (textComponent != null) textComponent.text = contentType is ContentType.Password or ContentType.Pin || inputType == InputType.Password ? new string(asteriskChar, text.Length) : text;
        if (placeholder != null) placeholder.enabled = text.Length == 0;
    }

    protected override void Start() => Show();

    /// <summary>Takes focus: typing goes to it.</summary>
    public void ActivateInputField()
    {
        if (!IsInteractable()) return;
        if (EventSystem.current != null && EventSystem.current.currentSelectedGameObject != entity) EventSystem.current.SetSelectedGameObject(entity);
        Focus();
    }
    public void Select(bool activate) { Select(); if (activate) ActivateInputField(); }

    void Focus()
    {
        if (focused) return;
        focused = true;
        original = text;
        caret = text.Length;
        Array.Clear(held);
        TypingWanted++;
    }

    /// <summary>Lets go of focus (onEndEdit with the text).</summary>
    public void DeactivateInputField(bool clearSelection = false)
    {
        if (!focused) return;
        focused = false;
        TypingWanted--;
        onEndEdit.Invoke(text);
    }

    public override void OnSelect() { onSelect.Invoke(text); if (IsInteractable()) Focus(); }
    public override void OnDeselect() { DeactivateInputField(); onDeselect.Invoke(text); }
    internal override void PointerClick() { if (IsInteractable()) ActivateInputField(); }
    internal override void OnSubmit() { if (IsInteractable()) ActivateInputField(); }
    protected override void OnDisable()
    {
        DeactivateInputField();
        base.OnDisable();
    }

    /// <summary>Focused fields: the host turns the platform's typing on while there are any (on a Steam Deck that
    /// raises its keyboard).</summary>
    public static int TypingWanted { get; private set; }

    /// <summary>One frame of typing (from the EventSystem while focused).</summary>
    internal void Type(UiInput input, float dt)
    {
        if (input == null) return;
        caret = Math.Clamp(caret, 0, text.Length);   // the saved text can be set past the property (the editor)
        if (Edge(input, UiKey.Escape, dt, repeat: false))
        {
            if (restoreOriginalTextOnEscape) text = original;
            DeactivateInputField();
            return;
        }
        if (Edge(input, UiKey.Enter, dt, repeat: false) && lineType != LineType.MultiLineNewline)
        {
            onSubmit.Invoke(text);
            DeactivateInputField();
            return;
        }
        if (readOnly) return;
        if (input.Ctrl)
        {
            if (Edge(input, UiKey.C, dt, false)) UiInput.SetClipboard?.Invoke(text);
            if (Edge(input, UiKey.X, dt, false)) { UiInput.SetClipboard?.Invoke(text); caret = 0; text = ""; }
            if (Edge(input, UiKey.V, dt, false) && UiInput.GetClipboard?.Invoke() is { Length: > 0 } paste) Insert(paste);
            Edge(input, UiKey.A, dt, false);
        }
        else if (input.TextLength > 0) Insert(new string(input.Text, 0, input.TextLength));
        if (Edge(input, UiKey.Backspace, dt, true) && caret > 0) { caret--; text = text.Remove(caret, 1); }
        if (Edge(input, UiKey.Delete, dt, true) && caret < text.Length) text = text.Remove(caret, 1);
        if (Edge(input, UiKey.Left, dt, true)) caret = Math.Max(0, caret - 1);
        if (Edge(input, UiKey.Right, dt, true)) caret = Math.Min(text.Length, caret + 1);
        if (Edge(input, UiKey.Home, dt, false)) caret = 0;
        if (Edge(input, UiKey.End, dt, false)) caret = text.Length;
    }

    /// <summary>Types <paramref name="typed"/> into the focused text field (else the first active one, focusing it),
    /// through its validation and limit, as keys would: for scripted runs of a built game (the player's
    /// <c>--type</c>). False when there's none to type in.</summary>
    public static bool TypeInFocused(string typed)
    {
        TMP_InputField first = null;
        foreach (var s in allSelectables.ToArray())
            if (s is TMP_InputField f && f.isActiveAndEnabled && f.IsInteractable() && !f.readOnly)
            {
                if (f.focused) { f.Insert(typed); return true; }
                first ??= f;
            }
        if (first == null) return false;
        first.ActivateInputField();
        first.Insert(typed);
        return true;
    }

    void Insert(string typed)
    {
        var s = text;
        int at = Math.Clamp(caret, 0, s.Length);
        foreach (char raw in typed)
        {
            if (char.IsControl(raw) && !(raw == '\n' && lineType == LineType.MultiLineNewline)) continue;
            if (characterLimit > 0 && s.Length >= characterLimit) break;
            char c = Validate(s, at, raw);
            if (c == '\0') continue;
            s = s.Insert(at, c.ToString());
            at++;
        }
        caret = at;
        text = s;
    }

    char Validate(string s, int at, char c)
    {
        if (onValidateInput != null)
            try { return onValidateInput(s, at, c); }
            catch (Exception e) { Runtime.CallbackThrew(onValidateInput.Target, "onValidateInput", e); return '\0'; }
        return characterValidation switch
        {
            CharacterValidation.Digit or CharacterValidation.Integer => char.IsDigit(c) || (c == '-' && at == 0 && characterValidation == CharacterValidation.Integer) ? c : '\0',
            CharacterValidation.Decimal => char.IsDigit(c) || c == '.' || (c == '-' && at == 0) ? c : '\0',
            CharacterValidation.Alphanumeric => char.IsLetterOrDigit(c) ? c : '\0',
            _ => c,
        };
    }

    // a key's press this frame, and with repeat its repeats while held (after half a second, twenty a second)
    bool Edge(UiInput input, UiKey key, float dt, bool repeat)
    {
        bool down = input.KeysDown[(int)key];
        bool was = held[(int)key];
        held[(int)key] = down;
        if (!down) return false;
        if (!was) { repeatIn = 0.5f; return true; }
        if (!repeat) return false;
        repeatIn -= dt;
        if (repeatIn > 0) return false;
        repeatIn += 0.05f;
        return true;
    }
}
