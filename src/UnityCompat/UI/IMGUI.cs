using System;
using Kettle;

// Immediate-mode GUI (OnGUI). Bards only uses it in debug tools (SoundGym, HitchRecorder); it compiles
// against these and draws nothing. Controls return their input value unchanged.
namespace UnityEngine
{
    public enum FontStyle { Normal, Bold, Italic, BoldAndItalic }
    public enum ScaleMode { StretchToFill, ScaleAndCrop, ScaleToFit }
    public enum TextClipping { Overflow, Clip, Ellipsis }
    public enum ImagePosition { ImageLeft, ImageAbove, ImageOnly, TextOnly }
    public enum EventType
    {
        MouseDown = 0, MouseUp = 1, MouseMove = 2, MouseDrag = 3, KeyDown = 4, KeyUp = 5, ScrollWheel = 6, Repaint = 7, Layout = 8,
        DragUpdated = 9, DragPerform = 10, DragExited = 15, Ignore = 11, Used = 12, ValidateCommand = 13, ExecuteCommand = 14,
        ContextClick = 16, MouseEnterWindow = 20, MouseLeaveWindow = 21, TouchDown = 30, TouchUp = 31, TouchMove = 32, TouchEnter = 33, TouchLeave = 34, TouchStationary = 35,
    }
    [Flags] public enum EventModifiers { None = 0, Shift = 1, Control = 2, Alt = 4, Command = 8, Numeric = 16, CapsLock = 32, FunctionKey = 64 }

    public sealed class Event
    {
        static readonly Event s_Current = new Event { type = EventType.Layout };
        public static Event current { get { IMGUI.Touch(); return s_Current; } set { } }
        public EventType type { get; set; }
        public EventType rawType => type;
        public Vector2 mousePosition { get; set; }
        public Vector2 delta { get; set; }
        public int button { get; set; }
        public int clickCount { get; set; }
        public char character { get; set; }
        public EventModifiers modifiers { get; set; }
        public bool shift => (modifiers & EventModifiers.Shift) != 0;
        public bool control => (modifiers & EventModifiers.Control) != 0;
        public bool alt => (modifiers & EventModifiers.Alt) != 0;
        public bool command => (modifiers & EventModifiers.Command) != 0;
        public bool isMouse => type == EventType.MouseDown || type == EventType.MouseUp || type == EventType.MouseDrag || type == EventType.MouseMove;
        public bool isKey => type == EventType.KeyDown || type == EventType.KeyUp;
        public string commandName { get; set; } = "";
        public void Use() => type = EventType.Used;
    }

    internal static class IMGUI
    {
        internal static void Touch() => Log.NotYet("IMGUI (OnGUI draws nothing)");
    }

    public class GUIContent
    {
        public static readonly GUIContent none = new GUIContent("");
        public string text { get; set; } = "";
        public Texture image { get; set; }
        public string tooltip { get; set; } = "";
        public GUIContent() { }
        public GUIContent(string text) { this.text = text; }
        public GUIContent(string text, string tooltip) { this.text = text; this.tooltip = tooltip; }
        public GUIContent(Texture image) { this.image = image; }
        public GUIContent(string text, Texture image) { this.text = text; this.image = image; }
        public GUIContent(GUIContent src) { text = src?.text ?? ""; image = src?.image; tooltip = src?.tooltip ?? ""; }
    }

    [Serializable]
    public class GUIStyleState
    {
        public Texture2D background { get; set; }
        public Color textColor { get; set; } = Color.black;
        public Texture2D[] scaledBackgrounds { get; set; }
    }

    [Serializable]
    public class GUIStyle
    {
        public static GUIStyle none => new GUIStyle();
        public string name { get; set; } = "";
        public GUIStyleState normal { get; set; } = new GUIStyleState();
        public GUIStyleState hover { get; set; } = new GUIStyleState();
        public GUIStyleState active { get; set; } = new GUIStyleState();
        public GUIStyleState focused { get; set; } = new GUIStyleState();
        public GUIStyleState onNormal { get; set; } = new GUIStyleState();
        public GUIStyleState onHover { get; set; } = new GUIStyleState();
        public GUIStyleState onActive { get; set; } = new GUIStyleState();
        public GUIStyleState onFocused { get; set; } = new GUIStyleState();
        public RectOffset border { get; set; } = new RectOffset();
        public RectOffset margin { get; set; } = new RectOffset();
        public RectOffset padding { get; set; } = new RectOffset();
        public RectOffset overflow { get; set; } = new RectOffset();
        public Font font { get; set; }
        public int fontSize { get; set; }
        public FontStyle fontStyle { get; set; }
        public TextAnchor alignment { get; set; }
        public bool wordWrap { get; set; }
        public bool richText { get; set; } = true;
        public TextClipping clipping { get; set; }
        public ImagePosition imagePosition { get; set; }
        public Vector2 contentOffset { get; set; }
        public float fixedWidth { get; set; }
        public float fixedHeight { get; set; }
        public bool stretchWidth { get; set; } = true;
        public bool stretchHeight { get; set; }
        public float lineHeight => fontSize > 0 ? fontSize * 1.2f : 16f;

        public GUIStyle() { }
        public GUIStyle(GUIStyle other)
        {
            if (other == null) return;
            name = other.name; fontSize = other.fontSize; fontStyle = other.fontStyle; alignment = other.alignment; wordWrap = other.wordWrap;
            richText = other.richText; clipping = other.clipping; font = other.font; fixedWidth = other.fixedWidth; fixedHeight = other.fixedHeight;
            padding = new RectOffset(other.padding.left, other.padding.right, other.padding.top, other.padding.bottom);
            margin = new RectOffset(other.margin.left, other.margin.right, other.margin.top, other.margin.bottom);
        }
        public static implicit operator GUIStyle(string str) => new GUIStyle { name = str };
        public Vector2 CalcSize(GUIContent content) => new Vector2((content?.text?.Length ?? 0) * Mathf.Max(fontSize, 12) * 0.5f, lineHeight);
        public float CalcHeight(GUIContent content, float width) => lineHeight;
    }

    public sealed class GUISkin : ScriptableObject
    {
        public Font font { get; set; }
        public GUIStyle box { get; set; } = new GUIStyle { name = "box" };
        public GUIStyle label { get; set; } = new GUIStyle { name = "label" };
        public GUIStyle textField { get; set; } = new GUIStyle { name = "textfield" };
        public GUIStyle textArea { get; set; } = new GUIStyle { name = "textarea" };
        public GUIStyle button { get; set; } = new GUIStyle { name = "button" };
        public GUIStyle toggle { get; set; } = new GUIStyle { name = "toggle" };
        public GUIStyle window { get; set; } = new GUIStyle { name = "window" };
        public GUIStyle horizontalSlider { get; set; } = new GUIStyle();
        public GUIStyle horizontalSliderThumb { get; set; } = new GUIStyle();
        public GUIStyle verticalSlider { get; set; } = new GUIStyle();
        public GUIStyle verticalSliderThumb { get; set; } = new GUIStyle();
        public GUIStyle horizontalScrollbar { get; set; } = new GUIStyle();
        public GUIStyle verticalScrollbar { get; set; } = new GUIStyle();
        public GUIStyle scrollView { get; set; } = new GUIStyle();
        public GUIStyle GetStyle(string styleName) => new GUIStyle { name = styleName };
        public GUIStyle FindStyle(string styleName) => new GUIStyle { name = styleName };
    }

    public sealed class GUILayoutOption
    {
        internal readonly int kind; internal readonly object value;
        internal GUILayoutOption(int kind, object value) { this.kind = kind; this.value = value; }
    }

    public static class GUI
    {
        static GUISkin s_Skin;
        public static GUISkin skin { get { IMGUI.Touch(); return s_Skin ??= ScriptableObject.CreateInstance<GUISkin>(); } set => s_Skin = value; }
        public static Color color { get; set; } = Color.white;
        public static Color backgroundColor { get; set; } = Color.white;
        public static Color contentColor { get; set; } = Color.white;
        public static bool enabled { get; set; } = true;
        public static bool changed { get; set; }
        public static int depth { get; set; }
        public static Matrix4x4 matrix { get; set; } = Matrix4x4.identity;
        public static string tooltip { get; set; } = "";

        public static void Label(Rect position, string text) => IMGUI.Touch();
        public static void Label(Rect position, string text, GUIStyle style) => IMGUI.Touch();
        public static void Label(Rect position, GUIContent content) => IMGUI.Touch();
        public static void Label(Rect position, GUIContent content, GUIStyle style) => IMGUI.Touch();
        public static void Label(Rect position, Texture image) => IMGUI.Touch();
        public static void Box(Rect position, string text) => IMGUI.Touch();
        public static void Box(Rect position, string text, GUIStyle style) => IMGUI.Touch();
        public static void Box(Rect position, GUIContent content) => IMGUI.Touch();
        public static void Box(Rect position, GUIContent content, GUIStyle style) => IMGUI.Touch();
        public static void DrawTexture(Rect position, Texture image) => IMGUI.Touch();
        public static void DrawTexture(Rect position, Texture image, ScaleMode scaleMode) => IMGUI.Touch();
        public static void DrawTexture(Rect position, Texture image, ScaleMode scaleMode, bool alphaBlend) => IMGUI.Touch();
        public static void DrawTexture(Rect position, Texture image, ScaleMode scaleMode, bool alphaBlend, float imageAspect) => IMGUI.Touch();
        public static bool Button(Rect position, string text) { IMGUI.Touch(); return false; }
        public static bool Button(Rect position, string text, GUIStyle style) { IMGUI.Touch(); return false; }
        public static bool Button(Rect position, GUIContent content) { IMGUI.Touch(); return false; }
        public static bool Toggle(Rect position, bool value, string text) { IMGUI.Touch(); return value; }
        public static bool Toggle(Rect position, bool value, string text, GUIStyle style) { IMGUI.Touch(); return value; }
        public static string TextField(Rect position, string text) { IMGUI.Touch(); return text; }
        public static string TextArea(Rect position, string text) { IMGUI.Touch(); return text; }
        public static float HorizontalSlider(Rect position, float value, float leftValue, float rightValue) { IMGUI.Touch(); return value; }
        public static float VerticalSlider(Rect position, float value, float topValue, float bottomValue) { IMGUI.Touch(); return value; }
        public static void SetNextControlName(string name) { }
        public static string GetNameOfFocusedControl() => "";
        public static void FocusControl(string name) { }
        public static void BeginGroup(Rect position) { }
        public static void EndGroup() { }
        public static Vector2 BeginScrollView(Rect position, Vector2 scrollPosition, Rect viewRect) => scrollPosition;
        public static void EndScrollView() { }
        public static void DragWindow() { }
        public static void DragWindow(Rect position) { }
    }

    public static class GUILayout
    {
        public static GUILayoutOption Width(float width) => new GUILayoutOption(0, width);
        public static GUILayoutOption Height(float height) => new GUILayoutOption(1, height);
        public static GUILayoutOption MinWidth(float minWidth) => new GUILayoutOption(2, minWidth);
        public static GUILayoutOption MaxWidth(float maxWidth) => new GUILayoutOption(3, maxWidth);
        public static GUILayoutOption MinHeight(float minHeight) => new GUILayoutOption(4, minHeight);
        public static GUILayoutOption MaxHeight(float maxHeight) => new GUILayoutOption(5, maxHeight);
        public static GUILayoutOption ExpandWidth(bool expand) => new GUILayoutOption(6, expand);
        public static GUILayoutOption ExpandHeight(bool expand) => new GUILayoutOption(7, expand);

        public static void Label(string text, params GUILayoutOption[] options) => IMGUI.Touch();
        public static void Label(string text, GUIStyle style, params GUILayoutOption[] options) => IMGUI.Touch();
        public static void Label(GUIContent content, params GUILayoutOption[] options) => IMGUI.Touch();
        public static void Label(GUIContent content, GUIStyle style, params GUILayoutOption[] options) => IMGUI.Touch();
        public static void Label(Texture image, params GUILayoutOption[] options) => IMGUI.Touch();
        public static void Box(string text, params GUILayoutOption[] options) => IMGUI.Touch();
        public static void Box(string text, GUIStyle style, params GUILayoutOption[] options) => IMGUI.Touch();
        public static void Box(GUIContent content, params GUILayoutOption[] options) => IMGUI.Touch();
        public static bool Button(string text, params GUILayoutOption[] options) { IMGUI.Touch(); return false; }
        public static bool Button(string text, GUIStyle style, params GUILayoutOption[] options) { IMGUI.Touch(); return false; }
        public static bool Button(GUIContent content, params GUILayoutOption[] options) { IMGUI.Touch(); return false; }
        public static bool Button(GUIContent content, GUIStyle style, params GUILayoutOption[] options) { IMGUI.Touch(); return false; }
        public static bool RepeatButton(string text, params GUILayoutOption[] options) { IMGUI.Touch(); return false; }
        public static bool Toggle(bool value, string text, params GUILayoutOption[] options) { IMGUI.Touch(); return value; }
        public static bool Toggle(bool value, string text, GUIStyle style, params GUILayoutOption[] options) { IMGUI.Touch(); return value; }
        public static bool Toggle(bool value, GUIContent content, params GUILayoutOption[] options) { IMGUI.Touch(); return value; }
        public static int Toolbar(int selected, string[] texts, params GUILayoutOption[] options) { IMGUI.Touch(); return selected; }
        public static int Toolbar(int selected, string[] texts, GUIStyle style, params GUILayoutOption[] options) { IMGUI.Touch(); return selected; }
        public static int SelectionGrid(int selected, string[] texts, int xCount, params GUILayoutOption[] options) { IMGUI.Touch(); return selected; }
        public static int SelectionGrid(int selected, string[] texts, int xCount, GUIStyle style, params GUILayoutOption[] options) { IMGUI.Touch(); return selected; }
        public static string TextField(string text, params GUILayoutOption[] options) { IMGUI.Touch(); return text; }
        public static string TextField(string text, int maxLength, params GUILayoutOption[] options) { IMGUI.Touch(); return text; }
        public static string TextField(string text, GUIStyle style, params GUILayoutOption[] options) { IMGUI.Touch(); return text; }
        public static string TextArea(string text, params GUILayoutOption[] options) { IMGUI.Touch(); return text; }
        public static string TextArea(string text, GUIStyle style, params GUILayoutOption[] options) { IMGUI.Touch(); return text; }
        public static string PasswordField(string password, char maskChar, params GUILayoutOption[] options) { IMGUI.Touch(); return password; }
        public static float HorizontalSlider(float value, float leftValue, float rightValue, params GUILayoutOption[] options) { IMGUI.Touch(); return value; }
        public static float VerticalSlider(float value, float leftValue, float rightValue, params GUILayoutOption[] options) { IMGUI.Touch(); return value; }
        public static float HorizontalScrollbar(float value, float size, float leftValue, float rightValue, params GUILayoutOption[] options) => value;
        public static void Space(float pixels) { }
        public static void FlexibleSpace() { }
        public static void BeginHorizontal(params GUILayoutOption[] options) { }
        public static void BeginHorizontal(GUIStyle style, params GUILayoutOption[] options) { }
        public static void BeginHorizontal(string text, GUIStyle style, params GUILayoutOption[] options) { }
        public static void EndHorizontal() { }
        public static void BeginVertical(params GUILayoutOption[] options) { }
        public static void BeginVertical(GUIStyle style, params GUILayoutOption[] options) { }
        public static void BeginVertical(string text, GUIStyle style, params GUILayoutOption[] options) { }
        public static void EndVertical() { }
        public static void BeginArea(Rect screenRect) { }
        public static void BeginArea(Rect screenRect, string text) { }
        public static void BeginArea(Rect screenRect, GUIStyle style) { }
        public static void BeginArea(Rect screenRect, string text, GUIStyle style) { }
        public static void BeginArea(Rect screenRect, GUIContent content, GUIStyle style) { }
        public static void EndArea() { }
        public static Vector2 BeginScrollView(Vector2 scrollPosition, params GUILayoutOption[] options) => scrollPosition;
        public static Vector2 BeginScrollView(Vector2 scrollPosition, GUIStyle style, params GUILayoutOption[] options) => scrollPosition;
        public static Vector2 BeginScrollView(Vector2 scrollPosition, bool alwaysShowHorizontal, bool alwaysShowVertical, params GUILayoutOption[] options) => scrollPosition;
        public static Vector2 BeginScrollView(Vector2 scrollPosition, GUIStyle horizontalScrollbar, GUIStyle verticalScrollbar, params GUILayoutOption[] options) => scrollPosition;
        public static void EndScrollView() { }
    }

    public static class GUILayoutUtility
    {
        public static Rect GetLastRect() => new Rect(0, 0, 1, 1);
        public static Rect GetRect(float width, float height) => new Rect(0, 0, width, height);
        public static Rect GetRect(float width, float height, params GUILayoutOption[] options) => new Rect(0, 0, width, height);
        public static Rect GetRect(float width, float height, GUIStyle style, params GUILayoutOption[] options) => new Rect(0, 0, width, height);
        public static Rect GetRect(GUIContent content, GUIStyle style, params GUILayoutOption[] options) => new Rect(0, 0, 10, 10);
        public static Rect GetRect(float minWidth, float maxWidth, float minHeight, float maxHeight) => new Rect(0, 0, minWidth, minHeight);
    }

    public static class GUIUtility
    {
        public static int hotControl { get; set; }
        public static int keyboardControl { get; set; }
        public static string systemCopyBuffer
        {
            get => Kettle.Compat.UIKeyboard.GetClipboard?.Invoke() ?? "";
            set => Kettle.Compat.UIKeyboard.SetClipboard?.Invoke(value);
        }
        public static int GetControlID(FocusType focus) => 0;
        public static int GetControlID(int hint, FocusType focus) => 0;
        public static Vector2 GUIToScreenPoint(Vector2 guiPoint) => guiPoint;
        public static Vector2 ScreenToGUIPoint(Vector2 screenPoint) => screenPoint;
        public static void ExitGUI() { }
        public static void ScaleAroundPivot(Vector2 scale, Vector2 pivotPoint) { }
        public static void RotateAroundPivot(float angle, Vector2 pivotPoint) { }
    }
    public enum FocusType { Native = 0, Keyboard = 1, Passive = 2 }
}
