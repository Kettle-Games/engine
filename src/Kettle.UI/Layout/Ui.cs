using System;
using System.Collections.Generic;
using System.Numerics;
using Kettle.Render;

namespace Kettle.UI
{
    /// <summary>The UI tree, described in code each frame and kept by the engine.
    /// <code>
    /// ui.BeginFrame(width, height, dt, input);       // input is matched against last frame's layout
    /// ui.Begin("menu", panelStyle);                    // containers nest; IDs are unique among siblings
    ///     ui.Label("title", "Bards", titleStyle);
    ///     if (ui.Button("play", "Play", buttonStyle)) StartGame();
    ///     for (int i = 0; i &lt; songs.Count; i++) ui.Button("song", i, songs[i].Name, rowStyle);
    /// ui.End();
    /// ui.EndFrame();                                    // diff, layout (only if something changed), focus, motion, draw
    /// renderer.Render(cmd, target, ui.Canvas);
    /// </code>
    /// Elements are found by ID (hashed with their parent's), so state — focus, scroll, animation — follows them across
    /// frames. Layout runs in the same frame it's declared; it is skipped entirely when nothing that affects it changed.
    /// Nothing allocates in a steady frame (new IDs and new strings to shape do, once).</summary>
    public sealed partial class Ui
    {
        public readonly UiTextEngine TextEngine;
        public readonly UiCanvas Canvas;
        public UiTextStyle DefaultText = new UiTextStyle();
        /// <summary>Pointer movement beyond this (canvas px) turns a press into a drag (no click).</summary>
        public float DragThreshold = 8f;
        public float RepeatDelay = 0.4f, RepeatInterval = 0.075f;
        /// <summary>Hovering a focusable element with a moving pointer focuses it (one highlight for mouse and pad).</summary>
        public bool HoverFocuses = true;
        /// <summary>Target pixels per UI unit (UI scale / high-DPI). BeginFrame's size and all styles are in UI units.</summary>
        public float Scale = 1f;

        readonly Dictionary<ulong, UiNode> nodes = new Dictionary<ulong, UiNode>(512);
        readonly UiNode root;
        readonly UiNode[] stack = new UiNode[64];
        int depth;
        UiNode last;
        int frame;
        float width, height, time;
        bool layoutDirty = true;
        readonly List<ulong> sweep = new List<ulong>(64);
        readonly List<UiNode> exiting = new List<UiNode>(16);
        static readonly UiStyle RootStyle = new UiStyle { Name = "root" };

        public int Frame => frame;
        public float Time => time;
        public int NodeCount => nodes.Count;
        /// <summary>How many frames ran layout (for checking the skip works).</summary>
        public int LayoutRuns { get; private set; }
        /// <summary>Cancel was pressed this frame (the game closes its top screen / modal).</summary>
        public bool CancelPressed { get; private set; }

        /// <summary>Every Ui made in this process (for the inspector); weak, so a dropped Ui goes away.</summary>
        public static readonly List<WeakReference<Ui>> Live = new List<WeakReference<Ui>>();
        /// <summary>A name for the inspector ("HUD", "VR panel"…).</summary>
        public string DebugName;
        /// <summary>True when the canvas is the screen (the inspector can outline nodes over the game).</summary>
        public bool OnScreen;
        /// <summary>The tree as last laid out (read only: the inspector).</summary>
        public UiNodeView RootView => new UiNodeView(root, frame);

        /// <summary>The deepest node under a canvas point, among those drawn this frame.</summary>
        public UiNodeView Pick(float x, float y)
        {
            UiNode best = null;
            void Walk(UiNode n)
            {
                for (var c = n.FirstChild; c != null; c = c.Next)
                {
                    if (c.SeenFrame != frame) continue;
                    if (x >= c.X && y >= c.Y && x < c.X + c.W && y < c.Y + c.H) best = c;
                    Walk(c);
                }
            }
            Walk(root);
            return new UiNodeView(best, frame);
        }

        public Ui(UiTextEngine text, UiCanvas canvas = null)
        {
            lock (Live) { Live.RemoveAll(w => !w.TryGetTarget(out _)); Live.Add(new WeakReference<Ui>(this)); }
            TextEngine = text;
            Canvas = canvas ?? new UiCanvas();
            Canvas.TextEngine ??= text;
            root = new UiNode { Id = 0, Name = "root", Style = RootStyle, IsScope = true };
            root.Scope = root;
        }

        // ------------------------------------------------------------------ ids

        static ulong Hash(ulong seed, string s, int index)
        {
            ulong h = seed ^ 14695981039346656037UL;
            for (int i = 0; i < s.Length; i++) { h ^= s[i]; h *= 1099511628211UL; }
            h ^= (ulong)(uint)index + 0x9E3779B97F4A7C15UL;
            h *= 1099511628211UL;
            return h == 0 ? 1 : h;
        }

        /// <summary>The full ID of a child of the given element (the root's ID is 0): ChildId(ChildId(0, "menu"), "play").</summary>
        public static ulong ChildId(ulong parent, string id, int index = -1) => Hash(parent, id, index);

        /// <summary>The full ID of a child of the element currently open (for links and programmatic focus).</summary>
        public ulong IdOf(string id, int index = -1) => Hash(stack[depth - 1].Id, id, index);

        // ------------------------------------------------------------------ frame

        public void BeginFrame(float canvasWidth, float canvasHeight, float dt, UiInput input)
        {
            frame++;
            time += dt;
            TextEngine.NewFrame();
            if (canvasWidth != width || canvasHeight != height) { width = canvasWidth; height = canvasHeight; layoutDirty = true; }
            ProcessInput(input, dt);
            // open the root
            root.SeenFrame = frame;
            root.FirstChild = root.LastChild = null; root.ChildCount = 0; root.ChildHash = 0;
            root.W = width; root.H = height; root.Rect = new UiRect(0, 0, width, height);
            depth = 0;
            stack[depth++] = root;
            last = null;
        }

        UiNode Open(string id, int index, UiKind kind, UiStyle style)
        {
            var parent = stack[depth - 1];
            ulong h = Hash(parent.Id, id, index);
            if (!nodes.TryGetValue(h, out var n))
            {
                n = new UiNode { Id = h, Name = id, CreatedFrame = frame, SeenFrame = -1 };
                nodes[h] = n;
                layoutDirty = true;
            }
            else if (n.SeenFrame == frame)
            {
                if (warnedDup != h) { Log.Warn($"UI: duplicate id '{id}' under '{parent.Name}' (use the index overloads in loops)"); warnedDup = h; }
            }
            if (n.Exiting) { n.Exiting = false; exiting.Remove(n); layoutDirty = true; }
            n.SeenFrame = frame;
            n.Kind = kind;
            style ??= RootStyle;
            int sh = style.LayoutHash(frame, TextEngine);
            if (!ReferenceEquals(n.Style, style) || n.StyleHash != sh) { n.Style = style; n.StyleHash = sh; layoutDirty = true; }
            n.Parent = parent;
            n.Next = null;
            n.FirstChild = n.LastChild = null; n.ChildCount = 0; n.ChildHash = 0;
            n.IsScope = false; n.Modal = false; n.Disabled = false; n.DefaultFocus = false;
            n.LinkUp = n.LinkDown = n.LinkLeft = n.LinkRight = 0;
            if (parent.LastChild == null) parent.FirstChild = n; else parent.LastChild.Next = n;
            parent.LastChild = n;
            parent.ChildCount++;
            parent.ChildHash = parent.ChildHash * 31 + h;
            n.Scope = parent.IsScope ? parent : parent.Scope;
            last = n;
            return n;
        }
        ulong warnedDup;

        void SetText(UiNode n, string text)
        {
            if (ReferenceEquals(n.Text, text)) return;
            if (!string.Equals(n.Text, text)) layoutDirty = true;
            n.Text = text;
        }

        /// <summary>Opens a container; close it with <see cref="End"/>.</summary>
        public void Begin(string id, UiStyle style) => Push(Open(id, -1, UiKind.Box, style));
        public void Begin(string id, int index, UiStyle style) => Push(Open(id, index, UiKind.Box, style));

        /// <summary>Opens a focus scope (a screen, a panel, a modal). Focus is remembered per scope; while a modal scope
        /// is open nothing outside it can be focused or clicked.</summary>
        public void BeginScope(string id, UiStyle style, bool modal = false)
        {
            var n = Open(id, -1, UiKind.Box, style);
            n.IsScope = true; n.Modal = modal;
            n.Scope = n;
            if (modal) modalThisFrame = n;
            Push(n);
        }

        void Push(UiNode n)
        {
            if (depth == stack.Length) throw new InvalidOperationException("UI nesting deeper than 64");
            stack[depth++] = n;
        }

        public void End()
        {
            if (depth <= 1) { Log.Warn("UI: End() without Begin()"); return; }
            var n = stack[--depth];
            if (n.ChildHash != n.PrevChildHash) { n.PrevChildHash = n.ChildHash; layoutDirty = true; }
            last = n;
        }

        public void Label(string id, string text, UiStyle style) => SetText(Open(id, -1, UiKind.Text, style), text);
        public void Label(string id, int index, string text, UiStyle style) => SetText(Open(id, index, UiKind.Text, style), text);

        /// <summary>A focusable, clickable element with a label; true on the frame it's activated (click, tap, Submit).</summary>
        public bool Button(string id, string label, UiStyle style, bool disabled = false) => Button(id, -1, label, style, disabled);
        public bool Button(string id, int index, string label, UiStyle style, bool disabled = false)
        {
            var n = Open(id, index, UiKind.Button, style);
            SetText(n, label);
            n.Disabled = disabled;
            return !disabled && n.ClickedFrame == frame;
        }

        /// <summary>Like Button but a container: declare its content, then <see cref="End"/>. Returns activated.</summary>
        public bool BeginButton(string id, int index, UiStyle style, bool disabled = false)
        {
            var n = Open(id, index, UiKind.Button, style);
            n.Text = null;
            n.Disabled = disabled;
            Push(n);
            return !disabled && n.ClickedFrame == frame;
        }

        public void Image(string id, GpuTexture texture, UiStyle style, Vector4? uv = null)
        {
            var n = Open(id, -1, UiKind.Image, style);
            if (n.Image != texture) { n.Image = texture; if (style.Width.Mode == UiSizeMode.Fit || style.Height.Mode == UiSizeMode.Fit) layoutDirty = true; }
            n.ImageUv = uv ?? new Vector4(0, 0, 1, 1);
        }

        /// <summary>An element drawn by your code (wheels, graphs, the map) with this frame's interaction state.</summary>
        /// <summary>Returns activated (when its style is Focusable).</summary>
        public bool Custom(string id, int index, UiStyle style, IUiDrawable drawable, int data = 0)
        {
            var n = Open(id, index, UiKind.Custom, style);
            n.Drawable = drawable; n.Data = data;
            return n.ClickedFrame == frame;
        }

        /// <summary>A custom-drawn container (drawn before its children); close with <see cref="End"/>.</summary>
        public bool BeginCustom(string id, int index, UiStyle style, IUiDrawable drawable, int data = 0)
        {
            var n = Open(id, index, UiKind.Custom, style);
            n.Drawable = drawable; n.Data = data;
            Push(n);
            return n.ClickedFrame == frame;
        }

        /// <summary>The state of the element declared last (after End, the container just closed).</summary>
        public UiState State => new UiState(last, frame);

        /// <summary>Explicit navigation from the last declared element to a sibling (by id) in a direction.</summary>
        public void Link(UiNavDirection dir, string siblingId, int index = -1)
        {
            if (last == null) return;
            ulong target = Hash(last.Parent.Id, siblingId, index);
            switch (dir)
            {
                case UiNavDirection.Up: last.LinkUp = target; break;
                case UiNavDirection.Down: last.LinkDown = target; break;
                case UiNavDirection.Left: last.LinkLeft = target; break;
                case UiNavDirection.Right: last.LinkRight = target; break;
            }
        }

        /// <summary>Marks the last declared element as its scope's first focus.</summary>
        public void DefaultFocus() { if (last != null) last.DefaultFocus = true; }

        public bool IsFocused(ulong id) => focused != null && focused.Id == id;
        public ulong FocusedId => focused?.Id ?? 0;
        public string FocusedName => focused?.Name;

        /// <summary>Focuses an element by full ID (see <see cref="IdOf"/>); takes effect now if it exists.</summary>
        public void Focus(ulong id)
        {
            if (nodes.TryGetValue(id, out var n) && n.IsFocusable) SetFocus(n, scrollIntoView: true);
            else pendingFocus = id;
        }
        ulong pendingFocus;

        public void EndFrame()
        {
            while (depth > 1) { Log.Warn("UI: Begin() without End() — closing " + stack[depth - 1].Name); End(); }
            if (root.ChildHash != root.PrevChildHash) { root.PrevChildHash = root.ChildHash; layoutDirty = true; }

            // elements not declared this frame: leave (with an exit transition) or go
            sweep.Clear();
            foreach (var kv in nodes)
            {
                var n = kv.Value;
                if (n.SeenFrame == frame || n.Exiting) continue;
                bool parentGone = n.Parent == null || (n.Parent != root && n.Parent.SeenFrame != frame && !n.Parent.Exiting);
                if (n.Style?.Exit != null && n.HasVisual && n.Parent != null && (n.Parent == root || n.Parent.SeenFrame == frame))
                {
                    n.Exiting = true; n.ExitTime = 0;
                    exiting.Add(n);
                    layoutDirty = true;
                    continue;
                }
                if (IsUnderExiting(n)) continue;
                sweep.Add(kv.Key);
            }
            foreach (var id in sweep) { var n = nodes[id]; if (n == focused) focused = null; nodes.Remove(id); layoutDirty = true; }

            if (layoutDirty) { Layout(); layoutDirty = false; LayoutRuns++; }
            Place(root, 0, 0, new UiRect(-1e6f, -1e6f, 2e6f, 2e6f));
            FixFocus();
            Draw();
        }

        bool IsUnderExiting(UiNode n)
        {
            for (var p = n.Parent; p != null && p != root; p = p.Parent) if (p.Exiting) return true;
            return false;
        }

        internal UiTextStyle TextStyleOf(UiNode n) => n.Style?.Text ?? DefaultText;
    }

    /// <summary>A read-only look at one node of a <see cref="Ui"/> tree (the inspector).</summary>
    public readonly struct UiNodeView
    {
        readonly UiNode n; readonly int frame;
        internal UiNodeView(UiNode node, int frame) { n = node; this.frame = frame; }
        public bool IsNull => n == null;
        public ulong Id => n?.Id ?? 0;
        public string Name => n?.Name;
        public string Kind => n?.Kind.ToString();
        public string Text => n?.Text;
        public UiStyle Style => n?.Style;
        public float X => n?.X ?? 0; public float Y => n?.Y ?? 0; public float Width => n?.W ?? 0; public float Height => n?.H ?? 0;
        public int ChildCount => n?.ChildCount ?? 0;
        /// <summary>Described this frame (false: kept only while it animates out, or gone).</summary>
        public bool Current => n != null && n.SeenFrame == frame;
        public UiNodeView FirstChild => new UiNodeView(n?.FirstChild, frame);
        public UiNodeView Next => new UiNodeView(n?.Next, frame);
        public UiNodeView Parent => new UiNodeView(n?.Parent, frame);
    }

    public enum UiNavDirection : byte { None, Up, Down, Left, Right }
}
