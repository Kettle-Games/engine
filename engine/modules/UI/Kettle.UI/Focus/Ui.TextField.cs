#nullable disable
using System;
using System.Text;

namespace Kettle.GameUI
{
    /// <summary>
    /// The text of a field, kept by the caller: code can set it, and it outlives the field (a search box that closes and
    /// opens keeps what was typed until the caller clears it). It also draws the field's content: the text, the hint
    /// when empty, the selection and the caret.
    /// </summary>
    public sealed class UiTextBuffer : IUiDrawable
    {
        readonly StringBuilder sb = new StringBuilder();
        string cached = "";
        public int MaxLength = 256;
        /// <summary>The caret and the other end of the selection (equal: no selection).</summary>
        public int Caret, Anchor;
        /// <summary>Shown, dimmed, while the field is empty.</summary>
        public string Hint;
        public UiColor HintColor = new UiColor(255, 255, 255, 110), SelectionColor = new UiColor(232, 137, 74, 90), CaretColor = UiColor.White;
        /// <summary>Bumped on every change of the text (by typing or by code).</summary>
        public int Version { get; private set; }
        public string Text => cached ??= sb.ToString();
        public int Length => sb.Length;
        public bool HasSelection => Caret != Anchor;
        int SelMin => Math.Min(Caret, Anchor);
        int SelMax => Math.Max(Caret, Anchor);

        // drawing state, kept by the Ui
        internal bool EditingNow;
        internal float LastEdit, ScrollX;
        internal UiTextStyle Style;
        internal float PadL, PadR;
        int xVersion = -1, xCaret = -1, xAnchor = -1; float caretX, anchorX;

        public void Set(string s)
        {
            sb.Clear();
            if (!string.IsNullOrEmpty(s)) sb.Append(s, 0, Math.Min(s.Length, MaxLength));
            Changed();
            Caret = Anchor = sb.Length;
        }
        public void Clear() => Set(null);
        public void SelectAll() { Anchor = 0; Caret = sb.Length; }

        void Changed() { cached = null; Version++; }

        internal void Insert(ReadOnlySpan<char> s)
        {
            DeleteSelection();
            int room = MaxLength - sb.Length, n = 0;
            for (int i = 0; i < s.Length && n < room; i++)
            {
                char c = s[i];
                if (c < 0x20 || c == 0x7F) continue;   // control characters, newlines (single line)
                sb.Insert(Caret + n, c); n++;
            }
            if (n == 0) return;
            Caret += n; Anchor = Caret;
            Changed();
        }

        internal bool DeleteSelection()
        {
            if (!HasSelection) return false;
            int a = SelMin; sb.Remove(a, SelMax - a);
            Caret = Anchor = a;
            Changed();
            return true;
        }

        internal void DeleteBack(bool word)
        {
            if (DeleteSelection() || Caret == 0) return;
            int to = word ? WordLeft(Caret) : Caret - 1;
            sb.Remove(to, Caret - to); Caret = Anchor = to;
            Changed();
        }

        internal void DeleteForward(bool word)
        {
            if (DeleteSelection() || Caret >= sb.Length) return;
            int to = word ? WordRight(Caret) : Caret + 1;
            sb.Remove(Caret, to - Caret); Anchor = Caret;
            Changed();
        }

        internal void Move(int to, bool extend)
        {
            Caret = Math.Clamp(to, 0, sb.Length);
            if (!extend) Anchor = Caret;
        }

        internal int WordLeft(int i)
        {
            while (i > 0 && char.IsWhiteSpace(sb[i - 1])) i--;
            while (i > 0 && !char.IsWhiteSpace(sb[i - 1])) i--;
            return i;
        }

        internal int WordRight(int i)
        {
            while (i < sb.Length && !char.IsWhiteSpace(sb[i])) i++;
            while (i < sb.Length && char.IsWhiteSpace(sb[i])) i++;
            return i;
        }

        internal string Selected => HasSelection ? sb.ToString(SelMin, SelMax - SelMin) : "";

        /// <summary>The character index nearest an x offset into the text (on a click: measures each prefix once).</summary>
        internal int IndexAt(UiTextEngine te, float x)
        {
            if (Style == null || sb.Length == 0) return 0;
            var text = Text;
            float prev = 0;
            for (int i = 1; i <= text.Length; i++)
            {
                float w = te.Measure(text.Substring(0, i), Style).X;
                if (x < (prev + w) * 0.5f) return i - 1;
                prev = w;
            }
            return text.Length;
        }

        float XOf(UiTextEngine te, int i) => i <= 0 || Style == null ? 0 : te.Measure(Text.Substring(0, Math.Min(i, Length)), Style).X;

        void Positions(UiTextEngine te)
        {
            if (xVersion == Version && xCaret == Caret && xAnchor == Anchor) return;
            xVersion = Version; xCaret = Caret; xAnchor = Anchor;
            caretX = XOf(te, Caret);
            anchorX = Anchor == Caret ? caretX : XOf(te, Anchor);
        }

        public void Draw(UiCanvas canvas, in UiDrawContext ctx)
        {
            if (Style == null || canvas.TextEngine == null) return;
            var te = canvas.TextEngine;
            var r = ctx.Rect;
            var box = new UiRect(r.X + PadL, r.Y, MathF.Max(1, r.W - PadL - PadR), r.H);
            Positions(te);
            // keep the caret in view
            if (EditingNow)
            {
                if (caretX - ScrollX > box.W - 2) ScrollX = caretX - box.W + 2;
                if (caretX - ScrollX < 0) ScrollX = caretX;
            }
            else ScrollX = 0;
            canvas.PushClip(new UiRect(box.X - 1, r.Y, box.W + 2, r.H));
            if (Length == 0)
            {
                if (!string.IsNullOrEmpty(Hint))
                {
                    var hs = te.Shape(Hint, Style, 0);
                    canvas.Text(hs, box.X, MathF.Round(box.Y + (box.H - hs.Height) * 0.5f), Style, HintColor);
                }
            }
            else
            {
                var shaped = te.Shape(Text, Style, 0);
                float ty = MathF.Round(box.Y + (box.H - shaped.Height) * 0.5f);
                if (EditingNow && HasSelection)
                {
                    float a = MathF.Min(caretX, anchorX) - ScrollX, b = MathF.Max(caretX, anchorX) - ScrollX;
                    canvas.RoundRect(new UiRect(box.X + a, ty, b - a, shaped.Height), 2f, SelectionColor);
                }
                canvas.Text(shaped, box.X - ScrollX, ty, Style);
            }
            if (EditingNow && ((ctx.Time - LastEdit) % 1.06f) < 0.56f)
            {
                float h = Style.Size * 1.15f;
                float x = MathF.Round(box.X + caretX - ScrollX);
                canvas.Rect(new UiRect(x, MathF.Round(r.Y + (r.H - h) * 0.5f), 1.5f, h), CaretColor);
            }
            canvas.PopClip();
        }
    }

    /// <summary>What happened in a text field this frame.</summary>
    public readonly struct UiTextFieldResult
    {
        /// <summary>Editing now (it has the keyboard); Started: editing began this frame.</summary>
        public readonly bool Editing, Started, Changed, Submitted, Cancelled, Up, Down;
        internal UiTextFieldResult(bool editing, bool started, bool changed, bool submitted, bool cancelled, bool up, bool down)
        { Editing = editing; Started = started; Changed = changed; Submitted = submitted; Cancelled = cancelled; Up = up; Down = down; }
    }

    // Text fields: one edits at a time. Editing starts with a click on the field or with Edit(buffer) from code (not from
    // focus moving onto it, so a pad or Tab passing by doesn't take the keyboard); it ends on Enter, Escape, a click
    // elsewhere, or the field not being declared. Typing, Backspace / Delete (with Ctrl: a word), arrows, Home / End
    // (with Shift: select), Ctrl A / C / X / V; held keys repeat. Single line.
    public sealed partial class Ui
    {
        UiTextBuffer editing;
        bool editingSeen, editingStarted, editingSelectAll;
        UiInput textInput;
        readonly bool[] keyPrev = new bool[(int)UiKey.Count], keyFired = new bool[(int)UiKey.Count];
        UiKey keyRepeat = UiKey.Count;
        float keyTimer;
        bool pointerPressed;
        UiNode pointerPressHit;
        float pointerPressX;

        /// <summary>A text field is taking the keyboard (the host should keep keys from the game and its shortcuts).</summary>
        public bool TextEditing => editing != null;

        /// <summary>Starts editing a field's buffer from code (its field takes the keyboard when next declared).</summary>
        public void Edit(UiTextBuffer buffer, bool selectAll = true)
        {
            if (editing != buffer) editingStarted = true;
            editing = buffer; editingSelectAll = selectAll; editingSeen = true;
            buffer.LastEdit = time;
        }

        public void StopEditing() { if (editing != null) editing.EditingNow = false; editing = null; }

        void TextKeys(UiInput input, float dt)
        {
            textInput = input;
            Array.Clear(keyFired);
            if (input == null) return;
            var down = input.KeysDown;
            for (int i = 0; i < keyPrev.Length; i++)
            {
                bool d = down[i];
                if (d && !keyPrev[i]) { keyFired[i] = true; keyRepeat = (UiKey)i; keyTimer = RepeatDelay; }
                keyPrev[i] = d;
            }
            if (keyRepeat != UiKey.Count)
            {
                bool repeats = keyRepeat is UiKey.Backspace or UiKey.Delete or UiKey.Left or UiKey.Right or UiKey.Up or UiKey.Down;
                if (!down[(int)keyRepeat] || !repeats) keyRepeat = repeats && down[(int)keyRepeat] ? keyRepeat : UiKey.Count;
                else if (!keyFired[(int)keyRepeat] && (keyTimer -= dt) <= 0) { keyFired[(int)keyRepeat] = true; keyTimer += RepeatInterval * 0.6f; }
            }
            // a press somewhere else ends editing (the field checks, as it's declared, whether the press was on it)
            if (editing != null && !editingSeen) StopEditing();
            editingSeen = false;
        }

        void NotePointerPress(UiNode hit, float x) { pointerPressed = true; pointerPressHit = hit; pointerPressX = x; }

        public UiTextFieldResult TextField(string id, UiTextBuffer buffer, UiStyle style) => TextField(id, -1, buffer, style);

        public UiTextFieldResult TextField(string id, int index, UiTextBuffer buffer, UiStyle style)
        {
            var n = Open(id, index, UiKind.Custom, style);
            n.Drawable = buffer;
            buffer.Style = style.Text ?? DefaultText;
            buffer.PadL = style.Padding.L; buffer.PadR = style.Padding.R;
            bool started = false, changed = false, submitted = false, cancelled = false, up = false, dn = false;
            int version = buffer.Version;
            // a press on the field starts editing (caret where it was pressed); a press elsewhere ends it
            if (pointerPressed && pointerPressHit == n)
            {
                if (editing != buffer) { started = true; editing = buffer; buffer.SelectAll(); }
                else buffer.Move(buffer.IndexAt(TextEngine, pointerPressX - n.Rect.X - buffer.PadL + buffer.ScrollX), textInput != null && textInput.Shift);
                buffer.LastEdit = time;
            }
            else if (pointerPressed && editing == buffer) StopEditing();
            if (editing == buffer && editingStarted) { started = true; editingStarted = false; if (editingSelectAll) buffer.SelectAll(); else buffer.Move(buffer.Length, false); }

            if (editing == buffer && textInput != null)
            {
                editingSeen = true;
                var input = textInput;
                bool ctrl = input.Ctrl, shift = input.Shift;
                bool F(UiKey k) => keyFired[(int)k];
                if (input.TextLength > 0 && !ctrl) buffer.Insert(input.Text.AsSpan(0, input.TextLength));
                if (F(UiKey.Backspace)) buffer.DeleteBack(ctrl);
                if (F(UiKey.Delete)) buffer.DeleteForward(ctrl);
                if (F(UiKey.Left)) buffer.Move(!shift && buffer.HasSelection ? Math.Min(buffer.Caret, buffer.Anchor) : ctrl ? buffer.WordLeft(buffer.Caret) : buffer.Caret - 1, shift);
                if (F(UiKey.Right)) buffer.Move(!shift && buffer.HasSelection ? Math.Max(buffer.Caret, buffer.Anchor) : ctrl ? buffer.WordRight(buffer.Caret) : buffer.Caret + 1, shift);
                if (F(UiKey.Home)) buffer.Move(0, shift);
                if (F(UiKey.End)) buffer.Move(buffer.Length, shift);
                if (ctrl && F(UiKey.A)) buffer.SelectAll();
                if (ctrl && (F(UiKey.C) || F(UiKey.X)) && buffer.HasSelection) { UiInput.SetClipboard?.Invoke(buffer.Selected); if (F(UiKey.X)) buffer.DeleteSelection(); }
                if (ctrl && F(UiKey.V)) { var clip = UiInput.GetClipboard?.Invoke(); if (!string.IsNullOrEmpty(clip)) buffer.Insert(clip.Replace('\n', ' ').Replace("\r", "")); }
                up = F(UiKey.Up); dn = F(UiKey.Down);
                submitted = F(UiKey.Enter);
                if (F(UiKey.Escape)) { cancelled = true; StopEditing(); }
                for (int i = 0; i < keyFired.Length; i++) if (keyFired[i]) { buffer.LastEdit = time; break; }
                if (input.TextLength > 0) buffer.LastEdit = time;
            }
            changed = buffer.Version != version;
            buffer.EditingNow = editing == buffer;
            return new UiTextFieldResult(editing == buffer, started, changed, submitted, cancelled, up, dn);
        }
    }
}
