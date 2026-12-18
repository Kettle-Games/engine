using System;
using System.Collections.Generic;
using System.Numerics;

namespace Kettle.Editor
{
    /// <summary>
    /// Menus on Kettle.UI, immediate-mode like the rest of the editor: a menu's contents are a function that calls
    /// <see cref="Item"/> / <see cref="BeginMenu"/> / <see cref="Separator"/> every frame it is open; <see cref="Item"/>
    /// returns true on the frame after it was clicked (the click is seen while the menu draws), and the menu closes.
    /// Hover opens a submenu; a press outside or Esc closes. The editor draws them with its chrome (glass panels).
    /// <code>
    /// EditorMenu.Show("main", at, rightAligned: true, () =>
    /// {
    ///     if (EditorMenu.BeginMenu("File")) { if (EditorMenu.Item("Save", "Ctrl+S")) Save(); EditorMenu.EndMenu(); }
    /// });
    /// </code>
    /// </summary>
    public static class EditorMenu
    {
        internal enum Kind : byte { Item, Sub, Separator, Heading }
        internal struct Entry
        {
            public Kind Kind; public int Level, Id;
            public string Label, Shortcut, Tip;
            public bool Selected, Enabled;
        }

        const int MaxDepth = 6;
        internal static readonly List<Entry> Entries = new List<Entry>(64);
        static readonly int[] openerId = new int[MaxDepth + 1], counter = new int[MaxDepth + 1];
        static int depth;
        /// <summary>The submenus open: <see cref="OpenPath"/>[d] is the id of the row at level d whose submenu is open.</summary>
        internal static readonly int[] OpenPath = new int[MaxDepth];
        internal static int OpenDepth;
        internal static int PendingClick;
        internal static bool Clicked;
        internal static Action Contents;
        internal static string Key;
        internal static Vector2 At;
        internal static bool RightAligned;

        public static bool IsOpen => Contents != null;
        public static bool IsShowing(string key) => Contents != null && Key == key;

        /// <summary>Opens a menu at <paramref name="at"/> (chrome units: display pixels / scale), its top left corner there,
        /// or its top right with <paramref name="rightAligned"/> (then submenus open to the left).</summary>
        public static void Show(string key, Vector2 at, bool rightAligned, Action contents)
        {
            Key = key; At = at; RightAligned = rightAligned; Contents = contents;
            OpenDepth = 0; PendingClick = 0; HoveredId = 0;
        }

        /// <summary>Opens it, or closes it if it's the one showing (its button pressed again).</summary>
        public static void Toggle(string key, Vector2 at, bool rightAligned, Action contents)
        {
            if (IsShowing(key)) Close(); else Show(key, at, rightAligned, contents);
        }

        /// <summary>Opens the submenu labelled <paramref name="label"/> at <paramref name="level"/> (the levels above it open).</summary>
        public static bool OpenSub(int level, string label)
        {
            OpenDepth = level; PendingClick = 0;
            Build();
            foreach (var e in Entries)
                if (e.Level == level && e.Kind == Kind.Sub && e.Enabled && string.Equals(e.Label, label, StringComparison.OrdinalIgnoreCase))
                { OpenPath[level] = e.Id; OpenDepth = level + 1; return true; }
            return false;
        }

        public static void Close() { Contents = null; OpenDepth = 0; PendingClick = 0; }

        /// <summary>Runs the contents once, collecting what this frame shows (and delivering last frame's click).</summary>
        internal static void Build()
        {
            Entries.Clear();
            depth = 0; counter[0] = 0; openerId[0] = 1;
            Clicked = false;
            try { Contents?.Invoke(); }
            finally { depth = 0; }
        }

        static int Add(Kind kind, string label, string shortcut, bool selected, bool enabled)
        {
            int id = unchecked(openerId[depth] * 31 + ++counter[depth]);
            Entries.Add(new Entry { Kind = kind, Level = depth, Id = id, Label = label ?? "", Shortcut = shortcut, Selected = selected, Enabled = enabled });
            return id;
        }

        /// <summary>A row; true when it was clicked (the menu then closes).</summary>
        public static bool Item(string label, string shortcut = null, bool selected = false, bool enabled = true)
        {
            if (Contents == null) return false;
            int id = Add(Kind.Item, label, shortcut, selected, enabled);
            if (!enabled || PendingClick != id) return false;
            PendingClick = 0; Clicked = true;
            return true;
        }

        /// <summary>A row that opens a submenu on hover; true while it's open (then call <see cref="EndMenu"/>).</summary>
        public static bool BeginMenu(string label, bool enabled = true)
        {
            if (Contents == null) return false;
            int id = Add(Kind.Sub, label, null, false, enabled);
            if (!enabled || depth >= MaxDepth || depth >= OpenDepth || OpenPath[depth] != id) return false;
            depth++; openerId[depth] = id; counter[depth] = 0;
            return true;
        }

        public static void EndMenu() { if (depth > 0) depth--; }
        public static void Separator() { if (Contents != null) Add(Kind.Separator, null, null, false, false); }
        /// <summary>A dim line of text (a group's title, a status).</summary>
        public static void Heading(string text) { if (Contents != null) Add(Kind.Heading, text, null, false, false); }

        /// <summary>The row under the pointer (last frame), 0 for none.</summary>
        internal static int HoveredId;

        /// <summary>Whether the row added last is under the pointer: build its tooltip only then.</summary>
        public static bool LastItemHovered => Contents != null && Entries.Count > 0 && Entries[Entries.Count - 1].Id == HoveredId;

        /// <summary>A tooltip for the row added last.</summary>
        public static void Tip(string tip)
        {
            if (Contents == null || Entries.Count == 0) return;
            var e = Entries[Entries.Count - 1]; e.Tip = tip; Entries[Entries.Count - 1] = e;
        }
    }
}
