using System;
using System.Collections.Generic;

namespace Kettle.UI
{
    // Focus and pointers. Input is matched against last frame's layout (what the player saw), before this frame is
    // declared, so Button() can return true in the same frame.
    //  - spatial navigation: the nearest focusable in the pushed direction (explicit links win)
    //  - focus scopes: focus is remembered per scope; a modal scope takes focus and blocks everything outside it,
    //    and gives it back when it closes
    //  - something is always focused while there's something focusable; a pointer can't clear focus
    //  - Submit only fires on a fresh press after focus arrived in a new scope (no click-through from navigation)
    //  - click vs drag threshold; a drag on a scroll view scrolls it; wheel scrolls the view under the pointer
    //  - key repeat for held directions; several pointers at once, each with its own press
    public sealed partial class Ui
    {
        struct PointerState
        {
            public int Id; public bool Used, WasDown, Dragging;
            public UiNode Press, Scroll;
            public float PressX, PressY, LastX, LastY;
            public int Frame;
        }

        readonly PointerState[] pointers = new PointerState[UiInput.MaxPointers];
        UiNode focused, focusScope, activeModal, modalThisFrame;
        readonly UiNode[] focusBeforeModal = new UiNode[16];
        int modalDepthSaved;
        bool prevUp, prevDown, prevLeft, prevRight, prevSubmit, prevCancel, prevNext, prevPrev;
        bool submitArmed = true;
        float repeatTimer;
        UiNavDirection repeatDir;
        readonly List<UiNode> order = new List<UiNode>(128);

        /// <summary>The last device used was a pad or keys (focus highlight matters more than hover).</summary>
        public bool NavMode { get; private set; }

        void ProcessInput(UiInput input, float dt)
        {
            frameDt = dt;
            CancelPressed = false;
            foreach (var kv in nodes) { var n = kv.Value; n.Hovered = false; n.Pressed = false; }
            pointerPressed = false; pointerPressHit = null;
            if (input == null) { TextKeys(null, dt); return; }
            NavMode = input.NavDevice;

            // ---- pointers
            for (int i = 0; i < input.PointerCount; i++)
            {
                ref var p = ref input.Pointers[i];
                int slot = PointerSlot(p.Id);
                ref var ps = ref pointers[slot];
                UiNode scrollUnder = null;
                var hit = Hit(root, p.X, p.Y, ref scrollUnder);
                if (hit != null) hit.Hovered = true;
                bool moved = ps.Frame == 0 || MathF.Abs(p.X - ps.LastX) > 0.5f || MathF.Abs(p.Y - ps.LastY) > 0.5f;
                if (HoverFocuses && moved && !input.NavDevice && hit != null && hit.IsFocusable && hit != focused) SetFocus(hit, false);

                if (p.Down && !ps.WasDown)
                {
                    ps.Press = hit; ps.PressX = p.X; ps.PressY = p.Y; ps.Dragging = false;
                    NotePointerPress(hit, p.X);
                    ps.Scroll = ScrollAncestor(hit) ?? scrollUnder;
                }
                else if (p.Down && ps.WasDown)
                {
                    if (!ps.Dragging && (MathF.Abs(p.X - ps.PressX) > DragThreshold || MathF.Abs(p.Y - ps.PressY) > DragThreshold)) ps.Dragging = true;
                    if (ps.Dragging && ps.Scroll != null)
                    {
                        if (ps.Scroll.Style.Scroll == UiScroll.Vertical) { ps.Scroll.ScrollTargetY -= p.Y - ps.LastY; ps.Scroll.ScrollY = ps.Scroll.ScrollTargetY; }
                        else { ps.Scroll.ScrollTargetX -= p.X - ps.LastX; ps.Scroll.ScrollX = ps.Scroll.ScrollTargetX; }
                    }
                }
                if (p.Down && ps.Press != null && !ps.Dragging && hit == ps.Press) ps.Press.Pressed = true;
                if (!p.Down && ps.WasDown)
                {
                    if (!ps.Dragging && hit != null && hit == ps.Press && !hit.Disabled)
                    {
                        hit.ClickedFrame = frame;
                        if (hit.IsFocusable) SetFocus(hit, false);
                    }
                    ps.Press = null; ps.Scroll = null;
                }
                if (p.ScrollY != 0 || p.ScrollX != 0)
                {
                    var sv = scrollUnder;
                    if (sv != null)
                    {
                        if (sv.Style.Scroll == UiScroll.Vertical) sv.ScrollTargetY -= p.ScrollY * 60f;
                        else sv.ScrollTargetX -= (p.ScrollX != 0 ? p.ScrollX : p.ScrollY) * 60f;
                    }
                }
                ps.LastX = p.X; ps.LastY = p.Y; ps.WasDown = p.Down; ps.Frame = frame;
            }
            // pointers that went away (finger lifted off the screen, hand lost): end their press without a click
            for (int i = 0; i < pointers.Length; i++)
                if (pointers[i].Used && pointers[i].Frame != frame) pointers[i] = default;

            // ---- navigation with repeat
            var dir = UiNavDirection.None;
            if (input.Up && !prevUp) dir = UiNavDirection.Up;
            else if (input.Down && !prevDown) dir = UiNavDirection.Down;
            else if (input.Left && !prevLeft) dir = UiNavDirection.Left;
            else if (input.Right && !prevRight) dir = UiNavDirection.Right;
            if (dir != UiNavDirection.None) { repeatDir = dir; repeatTimer = RepeatDelay; }
            else if (repeatDir != UiNavDirection.None)
            {
                bool held = repeatDir switch { UiNavDirection.Up => input.Up, UiNavDirection.Down => input.Down, UiNavDirection.Left => input.Left, _ => input.Right };
                if (!held) repeatDir = UiNavDirection.None;
                else if ((repeatTimer -= dt) <= 0) { dir = repeatDir; repeatTimer += RepeatInterval; }
            }
            prevUp = input.Up; prevDown = input.Down; prevLeft = input.Left; prevRight = input.Right;
            if (dir != UiNavDirection.None)
            {
                if (focused == null || !Present(focused)) FocusFirst(activeModal ?? focusScope ?? root);
                else MoveFocus(dir);
            }
            if (input.Next && !prevNext) Step(+1);
            if (input.Previous && !prevPrev) Step(-1);
            prevNext = input.Next; prevPrev = input.Previous;

            // ---- submit / cancel
            if (!input.Submit) submitArmed = true;
            if (input.Submit && !prevSubmit && submitArmed && focused != null && Present(focused) && !focused.Disabled)
                focused.ClickedFrame = frame;
            if (input.Submit && submitArmed && focused != null) focused.Pressed = true;
            if (input.Cancel && !prevCancel) CancelPressed = true;
            prevSubmit = input.Submit; prevCancel = input.Cancel;

            TextKeys(input, dt);

            // ---- analogue scroll of the focused element's scroll view
            if (input.ScrollY != 0 && focused != null)
            {
                var sv = ScrollAncestor(focused);
                if (sv != null) sv.ScrollTargetY += input.ScrollY * dt;
            }
        }

        int PointerSlot(int id)
        {
            int free = -1;
            for (int i = 0; i < pointers.Length; i++)
            {
                if (pointers[i].Used && pointers[i].Id == id) return i;
                if (!pointers[i].Used && free < 0) free = i;
            }
            if (free < 0) free = 0;
            pointers[free] = new PointerState { Id = id, Used = true };
            return free;
        }

        bool Present(UiNode n) => n.SeenFrame >= frame - 1 && !n.Exiting && nodes.ContainsKey(n.Id);

        static UiNode ScrollAncestor(UiNode n)
        {
            for (var p = n?.Parent; p != null; p = p.Parent) if (p.Style != null && p.Style.Scroll != UiScroll.None) return p;
            return null;
        }

        bool InActiveScope(UiNode n)
        {
            if (activeModal == null) return true;
            for (var p = n; p != null; p = p.Parent) if (p == activeModal) return true;
            return false;
        }

        /// <summary>Topmost interactive element under a point in last frame's tree (respecting clips and the modal).</summary>
        UiNode Hit(UiNode n, float x, float y, ref UiNode scroll)
        {
            bool inside = n.Rect.Contains(x, y);
            var s = n.Style;
            if (n != root && (s.Clip || s.Scroll != UiScroll.None) && !inside) return null;
            if (n != root && !n.Visible) return null;
            UiNode best = null;
            if (n != root && inside)
            {
                if (s.Scroll != UiScroll.None && InActiveScope(n)) scroll = n;
                if (n.IsInteractive && InActiveScope(n)) best = n;
            }
            for (var c = n.FirstChild; c != null; c = c.Next)
            {
                var h = Hit(c, x, y, ref scroll);
                if (h != null) best = h;
            }
            return best;
        }

        void SetFocus(UiNode n, bool scrollIntoView)
        {
            if (n == null || !InActiveScope(n)) return;
            if (focused != n)
            {
                if (focused != null) focused.Focused = false;
                focused = n;
                n.Focused = true;
            }
            focusScope = n.Scope;
            if (n.Scope != null) n.Scope.Remembered = n.Id;
            if (scrollIntoView) ScrollIntoView(n);
        }

        void ScrollIntoView(UiNode n)
        {
            var r = n.Rect;
            for (var a = ScrollAncestor(n); a != null; a = ScrollAncestor(a))
            {
                // keep some of the next item in view, past the faded edge
                float Margin = MathF.Min(MathF.Max(r.H * 0.75f, 16f), (a.Style.Scroll == UiScroll.Vertical ? a.H : a.W) * 0.25f);
                if (a.Style.Scroll == UiScroll.Vertical)
                {
                    float top = r.Y - a.Rect.Y + a.ScrollY, bottom = top + r.H;
                    if (top - Margin < a.ScrollTargetY) a.ScrollTargetY = top - Margin;
                    else if (bottom + Margin > a.ScrollTargetY + a.H) a.ScrollTargetY = bottom + Margin - a.H;
                }
                else
                {
                    float left = r.X - a.Rect.X + a.ScrollX, right = left + r.W;
                    if (left - Margin < a.ScrollTargetX) a.ScrollTargetX = left - Margin;
                    else if (right + Margin > a.ScrollTargetX + a.W) a.ScrollTargetX = right + Margin - a.W;
                }
                r = a.Rect;
            }
        }

        void MoveFocus(UiNavDirection dir)
        {
            ulong link = dir switch { UiNavDirection.Up => focused.LinkUp, UiNavDirection.Down => focused.LinkDown, UiNavDirection.Left => focused.LinkLeft, _ => focused.LinkRight };
            if (link != 0 && nodes.TryGetValue(link, out var linked) && linked.IsFocusable && Present(linked)) { SetFocus(linked, true); return; }

            var from = focused.Rect;
            float fx = from.CenterX, fy = from.CenterY;
            float dx = dir == UiNavDirection.Left ? -1 : dir == UiNavDirection.Right ? 1 : 0;
            float dy = dir == UiNavDirection.Up ? -1 : dir == UiNavDirection.Down ? 1 : 0;
            UiNode best = null; float bestScore = float.MaxValue;
            foreach (var kv in nodes)
            {
                var c = kv.Value;
                if (c == focused || !c.IsFocusable || !Present(c) || !InActiveScope(c)) continue;
                // inside a scroll view, items off screen count (navigating scrolls to them); otherwise must be visible
                if (!c.Visible && ScrollAncestor(c) == null) continue;
                var r = c.Rect;
                float along, across;
                if (dx != 0)
                {
                    along = dx > 0 ? r.X - from.Right : from.X - r.Right;
                    if ((dx > 0 ? r.CenterX - fx : fx - r.CenterX) <= 1f) continue;
                    across = MathF.Max(0, MathF.Max(r.Y - from.Bottom, from.Y - r.Bottom));
                }
                else
                {
                    along = dy > 0 ? r.Y - from.Bottom : from.Y - r.Bottom;
                    if ((dy > 0 ? r.CenterY - fy : fy - r.CenterY) <= 1f) continue;
                    across = MathF.Max(0, MathF.Max(r.X - from.Right, from.X - r.Right));
                }
                along = MathF.Max(along, 0);
                float centre = dx != 0 ? MathF.Abs(r.CenterY - fy) : MathF.Abs(r.CenterX - fx);
                float score = along + across * 4f + centre * 0.25f;
                if (score < bestScore) { bestScore = score; best = c; }
            }
            if (best != null) SetFocus(best, true);
        }

        void Step(int delta)
        {
            order.Clear();
            Collect(activeModal ?? root, order);
            if (order.Count == 0) return;
            int i = focused != null ? order.IndexOf(focused) : -1;
            i = i < 0 ? 0 : (i + delta + order.Count) % order.Count;
            SetFocus(order[i], true);
        }

        void Collect(UiNode n, List<UiNode> into)
        {
            for (var c = n.FirstChild; c != null; c = c.Next)
            {
                if (c.IsFocusable && InActiveScope(c)) into.Add(c);
                Collect(c, into);
            }
        }

        UiNode FirstIn(UiNode scope)
        {
            if (scope.Remembered != 0 && nodes.TryGetValue(scope.Remembered, out var r) && r.IsFocusable && r.SeenFrame == frame && InActiveScope(r)) return r;
            order.Clear();
            Collect(scope, order);
            foreach (var n in order) if (n.DefaultFocus) return n;
            return order.Count > 0 ? order[0] : null;
        }

        void FocusFirst(UiNode scope)
        {
            var n = FirstIn(scope);
            if (n != null) SetFocus(n, true);
        }

        /// <summary>After the frame is declared and placed: follow modal changes, apply requested focus, and make sure
        /// something valid is focused.</summary>
        void FixFocus()
        {
            if (modalThisFrame != activeModal)
            {
                var opened = modalThisFrame;
                if (opened != null && (activeModal == null || IsInside(opened, activeModal) || !Present(activeModal)))
                {
                    if (modalDepthSaved < focusBeforeModal.Length) focusBeforeModal[modalDepthSaved++] = focused;
                    activeModal = opened;
                    var f = FirstIn(opened);
                    if (f != null) SetFocus(f, true);
                }
                else
                {
                    activeModal = opened;
                    UiNode back = modalDepthSaved > 0 ? focusBeforeModal[--modalDepthSaved] : null;
                    if (back != null && back.SeenFrame == frame && back.IsFocusable && InActiveScope(back)) SetFocus(back, true);
                    else { if (focused != null) focused.Focused = false; focused = null; }
                }
                submitArmed = false;
            }
            modalThisFrame = null;
            if (pendingFocus != 0 && nodes.TryGetValue(pendingFocus, out var pf) && pf.IsFocusable && pf.SeenFrame == frame) { SetFocus(pf, true); pendingFocus = 0; }
            if (focused == null || focused.SeenFrame != frame || !focused.IsFocusable || !InActiveScope(focused) || !nodes.ContainsKey(focused.Id))
            {
                if (focused != null) focused.Focused = false;
                focused = null;
                var scope = activeModal ?? (focusScope != null && focusScope.SeenFrame == frame ? focusScope : root);
                var f = FirstIn(scope) ?? FirstIn(activeModal ?? root);
                if (f != null) SetFocus(f, false);
            }
        }

        static bool IsInside(UiNode n, UiNode ancestor)
        {
            for (var p = n.Parent; p != null; p = p.Parent) if (p == ancestor) return true;
            return false;
        }
    }
}
