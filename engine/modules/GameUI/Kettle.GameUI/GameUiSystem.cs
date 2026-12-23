using System.Diagnostics.CodeAnalysis;
using System.Numerics;

namespace Kettle.GameUI
{
    /// <summary>The game UI of one runtime: a <see cref="Ui"/> tree that scripts declare each frame, laid out and turned
    /// into a canvas at the frame's end, which the host's <see cref="GameUiOverlay"/> draws over the picture.
    /// Scripts reach it with <see cref="GameUi.ui"/> from Update (the frame starts on first use):
    /// <code>
    /// var ui = GameUi.ui;
    /// ui.Begin("hud", hudStyle); ui.Label("score", scoreText, labelStyle); ui.End();
    /// </code>
    /// The font is loaded on first use. Nothing is allocated per frame by the system itself.</summary>
    public sealed class GameUiSystem : IRuntimeSystem
    {
        UiTextEngine text;
        Ui ui;
        bool begun;
        float lastDt = 1 / 60f;
        readonly Func<UiTextEngine> makeText;

        /// <summary>What the UI reads: the host fills it each frame before the runtime steps (or <see cref="ReadWindow"/>).</summary>
        public readonly UiInput Input = new();
        /// <summary>The target's size in pixels and the pixels per UI unit (high-DPI, UI scale). The host sets these.</summary>
        public float Width = 1280, Height = 720, Scale = 1;
        /// <summary>Frames the UI was declared in (any script touched <see cref="GameUi.ui"/>).</summary>
        public long FramesUsed { get; private set; }

        public GameUiSystem(Func<UiTextEngine> text = null)
        {
            makeText = text ?? (() => new UiTextEngine(UiFontFamily.SystemSans()));
            if (!Runtime.AssetLoaders.Contains(TMP_FontAsset.Load)) Runtime.AssetLoaders.Add(TMP_FontAsset.Load);
            Drawer = new CanvasDrawer(this);
        }

        /// <summary>Draws Unity-style canvases (RectTransform, Image, TextMeshProUGUI) over the UI declared in code.</summary>
        public readonly CanvasDrawer Drawer;
        /// <summary>The runtime whose canvases it draws.</summary>
        public Runtime Runtime { get; internal set; }

        /// <summary>The text engine (fonts, glyph atlas), made on first use.</summary>
        public UiTextEngine Text => text ??= makeText();
        /// <summary>The tree, made on first use (not begun: see <see cref="Frame"/>).</summary>
        public Ui Tree => ui ??= new Ui(Text);
        /// <summary>The canvas the overlay draws (null until the UI is first used).</summary>
        public UiCanvas Canvas => ui?.Canvas;

        /// <summary>This frame's UI: begins the frame on first use (matching input to last frame's layout).</summary>
        public Ui Frame()
        {
            if (!begun)
            {
                var t = Tree;
                float s = Scale > 0 ? Scale : 1;
                t.Scale = s;
                t.BeginFrame(Width / s, Height / s, lastDt, Input);
                begun = true;
                FramesUsed++;
            }
            return ui;
        }

        void IRuntimeSystem.FrameStart(float dt) => EventSystem.Process(this, Time.unscaledDeltaTime);

        void IRuntimeSystem.FrameEnd(float dt)
        {
            lastDt = dt > 0 ? dt : lastDt;
            bool canvases = Drawer.Any();
            if (begun) { ui.EndFrame(); begun = false; }
            else if (ui != null || canvases) { Frame(); FramesUsed--; ui.EndFrame(); begun = false; }   // nobody declared any: an empty canvas
            if (canvases) Drawer.Draw(ui.Canvas, Width, Height);
        }

        void IRuntimeSystem.RuntimeDone() { if (GameUi.Current == this) GameUi.Current = null; }

        bool up, down, left, right, submit, cancel;

        /// <summary>Fills <see cref="Input"/> from the window: the mouse as a pointer, arrows and the runtime's
        /// Vertical/Horizontal axes as focus moves, Enter or Fire to press, Escape to go back, and typing while an input field has focus. Call once a frame after pumping events.</summary>
        public void ReadWindow()
        {
            float s = Scale > 0 ? Scale : 1;
            Input.ClearPointers();
            var m = Mouse.Position;
            Input.AddPointer(0, m.X / s, m.Y / s, Mouse.Held(Mouse.Button.Left), Mouse.Wheel);
            float v = Kettle.Input.GetAxis(Kettle.Input.Vertical), h = Kettle.Input.GetAxis(Kettle.Input.Horizontal);
            Input.Up = Edge(ref up, v > 0.5f || Keyboard.Down(Keyboard.Key.Up));
            Input.Down = Edge(ref down, v < -0.5f || Keyboard.Down(Keyboard.Key.Down));
            Input.Left = Edge(ref left, h < -0.5f || Keyboard.Down(Keyboard.Key.Left));
            Input.Right = Edge(ref right, h > 0.5f || Keyboard.Down(Keyboard.Key.Right));
            Input.Submit = Edge(ref submit, Keyboard.Down(Keyboard.Key.Enter) || Kettle.Input.GetButton(Kettle.Input.Fire));
            Input.Cancel = Edge(ref cancel, Keyboard.Down(Keyboard.Key.Escape));
            // typing, for a focused input field (the platform types only while one asks)
            TextInput.Wanted = TMP_InputField.TypingWanted > 0;
            Input.TextLength = 0;
            Input.AddText(TextInput.Typed);
            var keys = TextInput.Pressed;
            Input.Ctrl = (keys & TextInput.Keys.Ctrl) != 0;
            Input.Shift = (keys & TextInput.Keys.Shift) != 0;
            Input.KeysDown[(int)UiKey.Backspace] = (keys & TextInput.Keys.Backspace) != 0;
            Input.KeysDown[(int)UiKey.Delete] = (keys & TextInput.Keys.Delete) != 0;
            Input.KeysDown[(int)UiKey.Left] = (keys & TextInput.Keys.Left) != 0;
            Input.KeysDown[(int)UiKey.Right] = (keys & TextInput.Keys.Right) != 0;
            Input.KeysDown[(int)UiKey.Home] = (keys & TextInput.Keys.Home) != 0;
            Input.KeysDown[(int)UiKey.End] = (keys & TextInput.Keys.End) != 0;
            Input.KeysDown[(int)UiKey.Enter] = (keys & TextInput.Keys.Enter) != 0;
            Input.KeysDown[(int)UiKey.Escape] = (keys & TextInput.Keys.Escape) != 0;
            Input.KeysDown[(int)UiKey.A] = (keys & TextInput.Keys.A) != 0;
            Input.KeysDown[(int)UiKey.C] = (keys & TextInput.Keys.C) != 0;
            Input.KeysDown[(int)UiKey.V] = (keys & TextInput.Keys.V) != 0;
            Input.KeysDown[(int)UiKey.X] = (keys & TextInput.Keys.X) != 0;
            if (Input.Up || Input.Down || Input.Left || Input.Right || Input.Submit) Input.NavDevice = true;
            else if (Mouse.Pressed(Mouse.Button.Left)) Input.NavDevice = false;
        }

        static bool Edge(ref bool was, bool now) { bool e = now && !was; was = now; return e; }
    }

    /// <summary>Scripts' way in to the game UI: <c>GameUi.ui</c>, Unity-style lower case.</summary>
    public static class GameUi
    {
        /// <summary>The game UI of the runtime last registered (one per player).</summary>
        public static GameUiSystem Current { get; internal set; }
        /// <summary>This frame's UI tree (the frame begins on first use).</summary>
        public static Ui ui => Current?.Frame() ?? throw new InvalidOperationException("the GameUI module isn't registered");
    }

    public static class GameUiModule
    {
        /// <summary>Adds the game UI to a runtime (once); the host draws <see cref="GameUiSystem.Canvas"/> with a
        /// <see cref="GameUiOverlay"/>.</summary>
        // A base class's saved private fields ([SerializeField]) are only kept ahead of time if named here: trimming
        // keeps a registered type's own private fields, not its base classes'. The trim-kept-fields check lists any
        // class that needs it.
        [DynamicDependency(DynamicallyAccessedMemberTypes.NonPublicFields, typeof(TMP_Text))]
        [DynamicDependency(DynamicallyAccessedMemberTypes.NonPublicFields, typeof(Selectable))]
        [DynamicDependency(DynamicallyAccessedMemberTypes.NonPublicFields, typeof(Scrollbar))]
        [DynamicDependency(DynamicallyAccessedMemberTypes.NonPublicFields, typeof(ScrollRect))]
        [DynamicDependency(DynamicallyAccessedMemberTypes.NonPublicFields, typeof(TMP_InputField))]
        public static GameUiSystem Register(Runtime runtime, Func<UiTextEngine> text = null)
        {
            var s = runtime.Add(new GameUiSystem(text));
            s.Runtime = runtime;
            GameUi.Current = s;
            var types = runtime.Types;
            types.Register<RectTransform>(); types.Register<Canvas>(); types.Register<CanvasScaler>(); types.Register<CanvasGroup>();
            types.Register<RectMask2D>(); types.Register<GraphicRaycaster>(); types.Register<Image>(); types.Register<RawImage>();
            types.Register<TextMeshProUGUI>(); types.Register<TextMeshPro>();
            types.Register<Selectable>(); types.Register<Button>(); types.Register<Toggle>(); types.Register<ToggleGroup>(); types.Register<Slider>();
            types.Register<EventSystem>(); types.Register<Kettle.InputSystem.InputSystemUIInputModule>(); types.Register<StandaloneInputModule>();
            types.Register<HorizontalLayoutGroup>(); types.Register<VerticalLayoutGroup>(); types.Register<LayoutElement>(); types.Register<ContentSizeFitter>();
            types.Register<GridLayoutGroup>(); types.Register<ScrollRect>(); types.Register<Scrollbar>(); types.Register<TMP_InputField>();
            types.Register<Mask>(); types.Register<CanvasRenderer>();
            return s;
        }
    }
}
