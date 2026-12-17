using System;
using Kettle;
using Kettle.Compat;
using UnityEngine;
using UnityEngine.Events;
using UnityEngine.EventSystems;
using UnityEngine.UI;

namespace Kettle.Compat
{
    /// <summary>Editing keys an input field understands.</summary>
    public enum UIKey : byte { None, Backspace, Delete, Left, Right, Home, End, Enter, Escape, Tab, SelectAll, Copy, Paste, Cut }

    /// <summary>
    /// Text entry for focused input fields. The host (or the Input area) pushes typed characters
    /// (SDL text-input events) and editing keys each frame; the focused <c>TMP_InputField</c> drains
    /// them in its Update. Events not consumed within a frame are dropped.
    /// </summary>
    public static class UIKeyboard
    {
        struct Entry { public char ch; public UIKey key; public int frame; }
        static readonly Entry[] ring = new Entry[128];
        static int head, count;

        /// <summary>Typed text (already composed by the OS); control characters are ignored.</summary>
        public static void PushText(string text)
        {
            if (text == null) return;
            foreach (var c in text) if (!char.IsControl(c)) Push(c, UIKey.None);
        }
        public static void PushChar(char c) { if (!char.IsControl(c)) Push(c, UIKey.None); }
        public static void PushKey(UIKey key) { if (key != UIKey.None) Push('\0', key); }

        /// <summary>The clipboard, for Copy/Paste. The host sets it (SDL clipboard); defaults to process-local.</summary>
        public static Func<string> GetClipboard = () => s_Clip;
        public static Action<string> SetClipboard = s => s_Clip = s;
        static string s_Clip = "";

        static void Push(char c, UIKey k)
        {
            if (count == ring.Length) { head = (head + 1) % ring.Length; count--; }
            ring[(head + count) % ring.Length] = new Entry { ch = c, key = k, frame = UnityEngine.Time.frameCount };
            count++;
        }

        /// <summary>Next pending event of this or the previous frame.</summary>
        internal static bool TryRead(out char c, out UIKey key)
        {
            int frame = UnityEngine.Time.frameCount;
            while (count > 0)
            {
                var e = ring[head];
                head = (head + 1) % ring.Length; count--;
                if (e.frame < frame - 1) continue;
                c = e.ch; key = e.key;
                return true;
            }
            c = '\0'; key = UIKey.None;
            return false;
        }
        /// <summary>Drops everything pending (called when no field has focus).</summary>
        internal static void Clear() { head = 0; count = 0; }
    }
}

namespace TMPro
{
    [AddComponentMenu("UI/TextMeshPro - Input Field", 11)]
    public class TMP_InputField : Selectable, IUpdateSelectedHandler, IBeginDragHandler, IDragHandler, IEndDragHandler, IPointerClickHandler, ISubmitHandler, ICancelHandler, ICanvasElement, ILayoutElement, IScrollHandler
    {
        public enum ContentType { Standard, Autocorrected, IntegerNumber, DecimalNumber, Alphanumeric, Name, EmailAddress, Password, Pin, Custom }
        public enum InputType { Standard, AutoCorrect, Password }
        public enum CharacterValidation { None, Digit, Integer, Decimal, Alphanumeric, Name, Regex, EmailAddress, CustomValidator }
        public enum LineType { SingleLine, MultiLineSubmit, MultiLineNewline }
        public delegate char OnValidateInput(string text, int charIndex, char addedChar);
        [Serializable] public class SubmitEvent : UnityEvent<string> { }
        [Serializable] public class OnChangeEvent : UnityEvent<string> { }
        [Serializable] public class SelectionEvent : UnityEvent<string> { }
        [Serializable] public class TextSelectionEvent : UnityEvent<string, int, int> { }
        [Serializable] public class TouchScreenKeyboardEvent : UnityEvent<int> { }

        [SerializeField] protected RectTransform m_TextViewport;
        [SerializeField] protected TMP_Text m_TextComponent;
        [SerializeField] protected Graphic m_Placeholder;
        [SerializeField] protected Scrollbar m_VerticalScrollbar;
        [SerializeField] ContentType m_ContentType = ContentType.Standard;
        [SerializeField] InputType m_InputType = InputType.Standard;
        [SerializeField] char m_AsteriskChar = '*';
        [SerializeField] LineType m_LineType = LineType.SingleLine;
        [SerializeField] CharacterValidation m_CharacterValidation = CharacterValidation.None;
        [SerializeField] int m_CharacterLimit;
        [SerializeField] SubmitEvent m_OnEndEdit = new SubmitEvent();
        [SerializeField] SubmitEvent m_OnSubmit = new SubmitEvent();
        [SerializeField] SelectionEvent m_OnSelect = new SelectionEvent();
        [SerializeField] SelectionEvent m_OnDeselect = new SelectionEvent();
        [SerializeField] OnChangeEvent m_OnValueChanged = new OnChangeEvent();
        [SerializeField] Color m_CaretColor = new Color(50f / 255f, 50f / 255f, 50f / 255f, 1f);
        [SerializeField] bool m_CustomCaretColor;
        [SerializeField] Color m_SelectionColor = new Color(168f / 255f, 206f / 255f, 255f / 255f, 192f / 255f);
        [SerializeField] [TextArea(5, 10)] protected string m_Text = string.Empty;
        [SerializeField] [Range(0f, 4f)] float m_CaretBlinkRate = 0.85f;
        [SerializeField] [Range(1, 5)] int m_CaretWidth = 1;
        [SerializeField] bool m_ReadOnly;
        [SerializeField] bool m_RichText = true;
        [SerializeField] protected TMP_FontAsset m_GlobalFontAsset;
        [SerializeField] protected float m_GlobalPointSize = 14;
        [SerializeField] bool m_OnFocusSelectAll = true;
        [SerializeField] bool m_ResetOnDeActivation = true;
        [SerializeField] bool m_RestoreOriginalTextOnEscape = true;
        [SerializeField] bool m_isRichTextEditingAllowed;
        [SerializeField] bool m_HideMobileInput;
        [SerializeField] bool m_HideSoftKeyboard;

        OnValidateInput m_OnValidateInput;
        bool m_HasFocus, m_ActivatePending;
        int m_CaretPosition;
        string m_OriginalText = "";

        protected TMP_InputField() { }

        public bool isFocused => m_HasFocus;
        public string text { get => m_Text; set => SetText(value); }
        public void SetTextWithoutNotify(string input) => SetText(input, false);
        public RectTransform textViewport { get => m_TextViewport; set => m_TextViewport = value; }
        public TMP_Text textComponent { get => m_TextComponent; set { m_TextComponent = value; UpdateLabel(); } }
        public Graphic placeholder { get => m_Placeholder; set { m_Placeholder = value; UpdateLabel(); } }
        public Scrollbar verticalScrollbar { get => m_VerticalScrollbar; set => m_VerticalScrollbar = value; }
        public float scrollSensitivity { get; set; } = 1;
        public ContentType contentType { get => m_ContentType; set { m_ContentType = value; EnforceContentType(); } }
        public InputType inputType { get => m_InputType; set => m_InputType = value; }
        public LineType lineType { get => m_LineType; set => m_LineType = value; }
        public CharacterValidation characterValidation { get => m_CharacterValidation; set => m_CharacterValidation = value; }
        public int characterLimit { get => m_CharacterLimit; set { m_CharacterLimit = Math.Max(0, value); if (m_CharacterLimit > 0 && m_Text.Length > m_CharacterLimit) SetText(m_Text.Substring(0, m_CharacterLimit)); } }
        public char asteriskChar { get => m_AsteriskChar; set { m_AsteriskChar = value; UpdateLabel(); } }
        public bool multiLine => m_LineType != LineType.SingleLine;
        public bool readOnly { get => m_ReadOnly; set => m_ReadOnly = value; }
        public bool richText { get => m_RichText; set => m_RichText = value; }
        public float caretBlinkRate { get => m_CaretBlinkRate; set => m_CaretBlinkRate = value; }
        public int caretWidth { get => m_CaretWidth; set => m_CaretWidth = value; }
        public Color caretColor { get => m_CustomCaretColor ? m_CaretColor : (m_TextComponent != null ? m_TextComponent.color : m_CaretColor); set => m_CaretColor = value; }
        public bool customCaretColor { get => m_CustomCaretColor; set => m_CustomCaretColor = value; }
        public Color selectionColor { get => m_SelectionColor; set => m_SelectionColor = value; }
        public int caretPosition { get => m_CaretPosition; set => m_CaretPosition = Mathf.Clamp(value, 0, m_Text.Length); }
        public int stringPosition { get => m_CaretPosition; set => caretPosition = value; }
        public int selectionAnchorPosition { get => m_CaretPosition; set { } }
        public int selectionFocusPosition { get => m_CaretPosition; set { } }
        public int selectionStringAnchorPosition { get => m_CaretPosition; set { } }
        public int selectionStringFocusPosition { get => m_CaretPosition; set { } }
        public bool onFocusSelectAll { get => m_OnFocusSelectAll; set => m_OnFocusSelectAll = value; }
        public bool resetOnDeActivation { get => m_ResetOnDeActivation; set => m_ResetOnDeActivation = value; }
        public bool restoreOriginalTextOnEscape { get => m_RestoreOriginalTextOnEscape; set => m_RestoreOriginalTextOnEscape = value; }
        public bool isRichTextEditingAllowed { get => m_isRichTextEditingAllowed; set => m_isRichTextEditingAllowed = value; }
        public bool shouldHideMobileInput { get => m_HideMobileInput; set => m_HideMobileInput = value; }
        public bool shouldHideSoftKeyboard { get => m_HideSoftKeyboard; set => m_HideSoftKeyboard = value; }
        public TMP_FontAsset fontAsset { get => m_GlobalFontAsset; set { m_GlobalFontAsset = value; if (m_TextComponent != null && value != null) m_TextComponent.font = value; } }
        public float pointSize { get => m_GlobalPointSize; set { m_GlobalPointSize = value; if (m_TextComponent != null) m_TextComponent.fontSize = value; } }
        public SubmitEvent onEndEdit { get => m_OnEndEdit; set => m_OnEndEdit = value; }
        public SubmitEvent onSubmit { get => m_OnSubmit; set => m_OnSubmit = value; }
        public SelectionEvent onSelect { get => m_OnSelect; set => m_OnSelect = value; }
        public SelectionEvent onDeselect { get => m_OnDeselect; set => m_OnDeselect = value; }
        public OnChangeEvent onValueChanged { get => m_OnValueChanged; set => m_OnValueChanged = value; }
        public OnValidateInput onValidateInput { get => m_OnValidateInput; set => m_OnValidateInput = value; }

        // ---------------------------------------------------------------- text
        void SetText(string value, bool sendCallback = true)
        {
            value ??= "";
            if (m_CharacterLimit > 0 && value.Length > m_CharacterLimit) value = value.Substring(0, m_CharacterLimit);
            if (m_Text == value) { UpdateLabel(); return; }
            m_Text = value;
            m_CaretPosition = Mathf.Clamp(m_CaretPosition, 0, m_Text.Length);
            if (sendCallback) m_OnValueChanged.Invoke(m_Text);
            UpdateLabel();
        }

        protected void UpdateLabel()
        {
            if (m_TextComponent == null) return;
            string shown = m_Text ?? "";
            if (m_InputType == InputType.Password || m_ContentType == ContentType.Password || m_ContentType == ContentType.Pin) shown = new string(m_AsteriskChar, shown.Length);
            if (!m_isRichTextEditingAllowed && m_RichText && shown.Length > 0) shown = "<noparse>" + shown + "</noparse>";
            m_TextComponent.text = shown.Length == 0 ? "​" : shown;
            if (m_Placeholder != null) m_Placeholder.enabled = string.IsNullOrEmpty(m_Text);
        }

        void EnforceContentType()
        {
            switch (m_ContentType)
            {
                case ContentType.Standard: case ContentType.Autocorrected: case ContentType.Password: m_CharacterValidation = CharacterValidation.None; break;
                case ContentType.IntegerNumber: case ContentType.Pin: m_CharacterValidation = CharacterValidation.Integer; break;
                case ContentType.DecimalNumber: m_CharacterValidation = CharacterValidation.Decimal; break;
                case ContentType.Alphanumeric: m_CharacterValidation = CharacterValidation.Alphanumeric; break;
                case ContentType.Name: m_CharacterValidation = CharacterValidation.Name; break;
                case ContentType.EmailAddress: m_CharacterValidation = CharacterValidation.EmailAddress; break;
            }
        }

        protected virtual char Validate(string text, int pos, char ch)
        {
            switch (m_CharacterValidation)
            {
                case CharacterValidation.None: return ch;
                case CharacterValidation.Digit: return char.IsDigit(ch) ? ch : '\0';
                case CharacterValidation.Integer: return char.IsDigit(ch) || (ch == '-' && pos == 0 && text.IndexOf('-') < 0) ? ch : '\0';
                case CharacterValidation.Decimal: return char.IsDigit(ch) || (ch == '-' && pos == 0 && text.IndexOf('-') < 0) || ((ch == '.' || ch == ',') && text.IndexOf('.') < 0 && text.IndexOf(',') < 0) ? ch : '\0';
                case CharacterValidation.Alphanumeric: return char.IsLetterOrDigit(ch) ? ch : '\0';
                case CharacterValidation.Name: return char.IsLetter(ch) || ch == ' ' || ch == '\'' || ch == '-' ? ch : '\0';
                case CharacterValidation.EmailAddress: return char.IsLetterOrDigit(ch) || "@.!#$%&'*+-/=?^_`{|}~".IndexOf(ch) >= 0 ? ch : '\0';
                default: return ch;
            }
        }

        void Insert(char c)
        {
            if (m_ReadOnly) return;
            if (m_OnValidateInput != null) c = m_OnValidateInput(m_Text, m_CaretPosition, c);
            else if (m_CharacterValidation != CharacterValidation.None) c = Validate(m_Text, m_CaretPosition, c);
            if (c == '\0') return;
            if (m_CharacterLimit > 0 && m_Text.Length >= m_CharacterLimit) return;
            int pos = Mathf.Clamp(m_CaretPosition, 0, m_Text.Length);
            m_CaretPosition = pos + 1;
            SetText(m_Text.Insert(pos, c.ToString()));
        }

        // ---------------------------------------------------------------- focus
        public void ActivateInputField()
        {
            if (m_TextComponent == null || !isActiveAndEnabled) { m_ActivatePending = true; return; }
            if (EventSystem.current != null && EventSystem.current.currentSelectedGameObject != gameObject) EventSystem.current.SetSelectedGameObject(gameObject);
            Activate();
        }
        void Activate()
        {
            if (m_HasFocus) return;
            m_HasFocus = true;
            m_ActivatePending = false;
            m_OriginalText = m_Text;
            m_CaretPosition = m_Text.Length;
            UIKeyboard.Clear();
            Kettle.Compat.UIInputFocus.Changed(this, true);
        }
        public void DeactivateInputField(bool clearSelection = false)
        {
            if (!m_HasFocus) return;
            m_HasFocus = false;
            Kettle.Compat.UIInputFocus.Changed(this, false);
            m_OnEndEdit.Invoke(m_Text);
        }

        public override void OnSelect(BaseEventData eventData)
        {
            base.OnSelect(eventData);
            m_OnSelect.Invoke(m_Text);
            Activate();
        }
        public override void OnDeselect(BaseEventData eventData)
        {
            DeactivateInputField();
            base.OnDeselect(eventData);
            m_OnDeselect.Invoke(m_Text);
        }
        public virtual void OnPointerClick(PointerEventData eventData)
        {
            if (eventData.button != PointerEventData.InputButton.Left) return;
            ActivateInputField();
        }
        public virtual void OnSubmit(BaseEventData eventData)
        {
            if (!IsActive() || !IsInteractable()) return;
            if (!m_HasFocus) ActivateInputField();
        }
        public virtual void OnCancel(BaseEventData eventData) { }
        public virtual void OnBeginDrag(PointerEventData eventData) { }
        public virtual void OnDrag(PointerEventData eventData) { }
        public virtual void OnEndDrag(PointerEventData eventData) { }
        public virtual void OnScroll(PointerEventData eventData) { }
        public virtual void OnUpdateSelected(BaseEventData eventData) { if (m_HasFocus) eventData.Use(); }

        protected override void OnEnable()
        {
            base.OnEnable();
            m_Text ??= "";
            UpdateLabel();
        }
        protected override void OnDisable()
        {
            DeactivateInputField();
            base.OnDisable();
        }

        protected virtual void LateUpdate()
        {
            if (m_ActivatePending && isActiveAndEnabled && m_TextComponent != null) Activate();
            if (!m_HasFocus) return;
            if (EventSystem.current != null && EventSystem.current.currentSelectedGameObject != gameObject) { DeactivateInputField(); return; }
            while (UIKeyboard.TryRead(out var c, out var key))
            {
                if (key == UIKey.None) { Insert(c); continue; }
                switch (key)
                {
                    case UIKey.Backspace:
                        if (!m_ReadOnly && m_CaretPosition > 0) { m_CaretPosition--; SetText(m_Text.Remove(m_CaretPosition, 1)); }
                        break;
                    case UIKey.Delete:
                        if (!m_ReadOnly && m_CaretPosition < m_Text.Length) SetText(m_Text.Remove(m_CaretPosition, 1));
                        break;
                    case UIKey.Left: m_CaretPosition = Math.Max(0, m_CaretPosition - 1); break;
                    case UIKey.Right: m_CaretPosition = Math.Min(m_Text.Length, m_CaretPosition + 1); break;
                    case UIKey.Home: m_CaretPosition = 0; break;
                    case UIKey.End: m_CaretPosition = m_Text.Length; break;
                    case UIKey.Enter:
                        if (m_LineType == LineType.MultiLineNewline) Insert('\n');
                        else { m_OnSubmit.Invoke(m_Text); DeactivateInputField(); return; }
                        break;
                    case UIKey.Escape:
                        if (m_RestoreOriginalTextOnEscape) SetText(m_OriginalText);
                        DeactivateInputField();
                        return;
                    case UIKey.Copy: UIKeyboard.SetClipboard?.Invoke(m_Text); break;
                    case UIKey.Cut: UIKeyboard.SetClipboard?.Invoke(m_Text); SetText(""); m_CaretPosition = 0; break;
                    case UIKey.Paste:
                        {
                            var s = UIKeyboard.GetClipboard?.Invoke();
                            if (s != null) foreach (var ch in s) if (!char.IsControl(ch)) Insert(ch);
                            break;
                        }
                }
            }
        }

        public virtual void Rebuild(CanvasUpdate update) { }
        public virtual void LayoutComplete() { }
        public virtual void GraphicUpdateComplete() { }
        public virtual void CalculateLayoutInputHorizontal() { }
        public virtual void CalculateLayoutInputVertical() { }
        public virtual float minWidth => 0;
        public virtual float preferredWidth => m_TextComponent == null ? 0 : m_TextComponent.preferredWidth;
        public virtual float flexibleWidth => -1;
        public virtual float minHeight => 0;
        public virtual float preferredHeight => m_TextComponent == null ? 0 : m_TextComponent.preferredHeight;
        public virtual float flexibleHeight => -1;
        public virtual int layoutPriority => 1;

        public void MoveTextEnd(bool shift) => m_CaretPosition = m_Text.Length;
        public void MoveTextStart(bool shift) => m_CaretPosition = 0;
        public void ForceLabelUpdate() => UpdateLabel();
    }
}

namespace Kettle.Compat
{
    /// <summary>Tells the host when a text field gains/loses focus (start/stop SDL text input, show IME).</summary>
    public static class UIInputFocus
    {
        public static event Action<bool> FocusChanged;
        public static bool AnyFocused => s_Count > 0;
        static int s_Count;
        internal static void Changed(object field, bool focused)
        {
            s_Count = Math.Max(0, s_Count + (focused ? 1 : -1));
            FocusChanged?.Invoke(s_Count > 0);
        }
    }
}
