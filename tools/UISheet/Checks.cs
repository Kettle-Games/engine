using System;
using Kettle.UI;

namespace Kettle.UISheet
{
    /// <summary>Behaviour checks for layout, focus and input (no GPU needed): prints PASS/FAIL lines.</summary>
    static class Checks
    {
        static int failed, passed;

        static void Check(bool ok, string what)
        {
            if (ok) passed++; else failed++;
            Console.WriteLine((ok ? "PASS " : "FAIL ") + what);
        }

        public static int Run(UiTextEngine text)
        {
            Layout(text);
            Navigation(text);
            Modal(text);
            Pointers(text);
            Repeat(text);
            Exit(text);
            Sheet();
            Console.WriteLine($"checks: {passed} passed, {failed} failed");
            return failed;
        }

        static void Frame(Ui ui, UiInput input, Action<Ui> build, float dt = 1f / 60f)
        {
            ui.BeginFrame(800, 600, dt, input);
            build(ui);
            ui.EndFrame();
        }

        static void Layout(UiTextEngine text)
        {
            var ui = new Ui(text);
            var input = new UiInput();
            var rowS = new UiStyle { Direction = UiDirection.Row, Width = 500, Height = 100, Padding = 10, Gap = 10, AlignItems = UiAlign.Stretch };
            var fixedS = new UiStyle { Width = 100 };
            var grow1 = new UiStyle { Width = UiSize.Grow(1) };
            var grow2 = new UiStyle { Width = UiSize.Grow(2) };
            UiState a = default, b = default, c = default, row = default;
            Frame(ui, input, u =>
            {
                u.Begin("row", rowS);
                u.Begin("a", fixedS); u.End(); a = u.State;
                u.Begin("b", grow1); u.End(); b = u.State;
                u.Begin("c", grow2); u.End(); c = u.State;
                u.End(); row = u.State;
            });
            // second frame: states carry the rects laid out in frame 1
            Frame(ui, input, u =>
            {
                u.Begin("row", rowS);
                u.Begin("a", fixedS); u.End(); a = u.State;
                u.Begin("b", grow1); u.End(); b = u.State;
                u.Begin("c", grow2); u.End(); c = u.State;
                u.End(); row = u.State;
            });
            // inner 480, gaps 20, fixed 100 → 360 free split 1:2
            Check(Near(a.Rect.W, 100) && Near(b.Rect.W, 120) && Near(c.Rect.W, 240), $"row grow 1:2 → widths {a.Rect.W},{b.Rect.W},{c.Rect.W} (100,120,240)");
            Check(Near(a.Rect.X, 10) && Near(b.Rect.X, 120) && Near(c.Rect.X, 250), $"row positions {a.Rect.X},{b.Rect.X},{c.Rect.X} (10,120,250)");
            Check(Near(a.Rect.H, 80), $"stretch across: height {a.Rect.H} (80)");

            // justify centre + align centre, percent, anchors, wrap, shrink
            var col = new UiStyle { Width = 400, Height = 300, Justify = UiJustify.Center, AlignItems = UiAlign.Center };
            var box = new UiStyle { Width = UiSize.Percent(0.5f), Height = 50 };
            var anchored = new UiStyle { Position = UiPosition.Anchored, Anchor = new System.Numerics.Vector2(1, 1), Pivot = new System.Numerics.Vector2(1, 1), Offset = new System.Numerics.Vector2(-10, -10), Width = 40, Height = 20 };
            var wrap = new UiStyle { Direction = UiDirection.Row, Wrap = true, Width = 230, Gap = 10, WrapGap = 5 };
            var item = new UiStyle { Width = 70, Height = 30 };
            var shrinkRow = new UiStyle { Direction = UiDirection.Row, Width = 200 };
            var big = new UiStyle { Text = new UiTextStyle { Size = 16 } };   // fit width: shrinks by wrapping its text
            var stiff = new UiStyle { Width = 80, Height = 10 };              // fixed sizes don't shrink
            UiState bx = default, an = default, w4 = default, w3 = default, wr = default, s1 = default, s2 = default;
            for (int f = 0; f < 2; f++)
                Frame(ui, input, u =>
                {
                    u.Begin("col", col);
                    u.Begin("box", box); u.End(); bx = u.State;
                    u.Begin("anch", anchored); u.End(); an = u.State;
                    u.End();
                    u.Begin("wrap", wrap);
                    for (int i = 0; i < 4; i++) { u.Begin("i", i, item); u.End(); if (i == 2) w3 = u.State; if (i == 3) w4 = u.State; }
                    u.End(); wr = u.State;
                    u.Begin("shr", shrinkRow);
                    u.Label("s1", Long, big); s1 = u.State;
                    u.Begin("s2", stiff); u.End(); s2 = u.State;
                    u.End();
                });
            Check(Near(bx.Rect.W, 200) && Near(bx.Rect.X, 100) && Near(bx.Rect.Y, 125), $"percent width + centre/centre: {bx.Rect} (100,125 200x50)");
            Check(Near(an.Rect.X, 350) && Near(an.Rect.Y, 270), $"anchored bottom-right with offset: {an.Rect.X},{an.Rect.Y} (350,270)");
            Check(Near(w3.Rect.Y - wr.Rect.Y, 0) && Near(w4.Rect.Y - wr.Rect.Y, 35) && Near(w4.Rect.X - wr.Rect.X, 0) && Near(wr.Rect.H, 65), $"wrap: 3 per line, 4th on line 2 at y+35, height {wr.Rect.H} (65)");
            Check(Near(s1.Rect.W, 120) && Near(s2.Rect.W, 80) && s1.Rect.H > 40, $"shrink: text {s1.Rect.W}x{s1.Rect.H} wraps to fit beside fixed {s2.Rect.W} (120 wide, several lines / 80)");
            int runs = ui.LayoutRuns;
            for (int f = 0; f < 5; f++)
                Frame(ui, input, u =>
                {
                    u.Begin("col", col); u.Begin("box", box); u.End(); u.Begin("anch", anchored); u.End(); u.End();
                    u.Begin("wrap", wrap); for (int i = 0; i < 4; i++) { u.Begin("i", i, item); u.End(); } u.End();
                    u.Begin("shr", shrinkRow); u.Label("s1", Long, big); u.Begin("s2", stiff); u.End(); u.End();
                });
            Check(ui.LayoutRuns == runs, $"unchanged frames skip layout (ran {ui.LayoutRuns - runs} time(s) over 5 frames)");
            box.Height = 60;
            Frame(ui, input, u =>
            {
                u.Begin("col", col); u.Begin("box", box); u.End(); u.Begin("anch", anchored); u.End(); u.End();
                u.Begin("wrap", wrap); for (int i = 0; i < 4; i++) { u.Begin("i", i, item); u.End(); } u.End();
                u.Begin("shr", shrinkRow); u.Label("s1", Long, big); u.Begin("s2", stiff); u.End(); u.End();
            });
            Check(ui.LayoutRuns == runs + 1, "editing a style value re-runs layout");
        }

        static readonly UiStyle Btn = new UiStyle { Width = 80, Height = 40 };
        static readonly UiStyle Grid = new UiStyle { Direction = UiDirection.Row, Wrap = true, Width = 320, Gap = 20, WrapGap = 20, Padding = 20 };

        static void BuildGrid(Ui u, bool[] clicked)
        {
            u.Begin("grid", Grid);
            for (int i = 0; i < 9; i++) clicked[i] |= u.Button("b", i, null, Btn);
            u.End();
        }

        static void Navigation(UiTextEngine text)
        {
            var ui = new Ui(text);
            var input = new UiInput { NavDevice = true };
            var clicked = new bool[9];
            Frame(ui, input, u => BuildGrid(u, clicked));
            Frame(ui, input, u => BuildGrid(u, clicked));
            Check(ui.FocusedId == Id(ui, 0), "something is focused from the start (first button)");
            Press(ui, input, i => i.Right = true, u => BuildGrid(u, clicked));
            Check(ui.FocusedId == Id(ui, 1), "Right → next in the row");
            Press(ui, input, i => i.Down = true, u => BuildGrid(u, clicked));
            Check(ui.FocusedId == Id(ui, 4), "Down → the one below (centre)");
            Press(ui, input, i => i.Submit = true, u => BuildGrid(u, clicked));
            Check(clicked[4] && !clicked[1], "Submit activates the focused button");
            // a pointer moving over empty space, pressing and releasing there: focus stays
            input.NavDevice = false;
            input.AddPointer(0, 790, 590, false); Frame(ui, input, u => BuildGrid(u, clicked));
            input.ClearPointers(); input.AddPointer(0, 795, 595, true); Frame(ui, input, u => BuildGrid(u, clicked));
            input.ClearPointers(); input.AddPointer(0, 795, 595, false); Frame(ui, input, u => BuildGrid(u, clicked));
            Check(ui.FocusedId == Id(ui, 4), "a click on nothing doesn't clear focus");
            input.ClearPointers();
        }

        static ulong Id(Ui ui, int i) => Ui.ChildId(Ui.ChildId(0, "grid"), "b", i);

        static void Press(Ui ui, UiInput input, Action<UiInput> set, Action<Ui> build, int hold = 2)
        {
            for (int f = 0; f < hold; f++) { input.ClearButtons(); set(input); Frame(ui, input, build); }
            input.ClearButtons(); Frame(ui, input, build);
        }

        static readonly UiStyle ModalS = new UiStyle { Position = UiPosition.Anchored, Anchor = new System.Numerics.Vector2(0.5f, 0.5f), Pivot = new System.Numerics.Vector2(0.5f, 0.5f), Direction = UiDirection.Row, Gap = 10 };

        static void Modal(UiTextEngine text)
        {
            var ui = new Ui(text);
            var input = new UiInput { NavDevice = true };
            var clicked = new bool[9];
            bool open = false, okClicked = false;
            void Build(Ui u)
            {
                BuildGrid(u, clicked);
                if (open)
                {
                    u.BeginScope("dialog", ModalS, modal: true);
                    u.Button("cancel", null, Btn);
                    okClicked |= u.Button("ok", null, Btn); u.DefaultFocus();
                    u.End();
                }
            }
            Frame(ui, input, Build); Frame(ui, input, Build);
            Press(ui, input, i => i.Right = true, Build);
            Press(ui, input, i => i.Right = true, Build);
            ulong before = ui.FocusedId;
            // the dialog opens while Submit is still held (it was opened by a press): must not click OK
            input.Submit = true; open = true;
            Frame(ui, input, Build); Frame(ui, input, Build);
            Check(ui.FocusedName == "ok", "a modal takes focus (its default)");
            Check(!okClicked, "Submit held from before the modal opened doesn't activate it");
            input.ClearButtons(); Frame(ui, input, Build);
            Press(ui, input, i => i.Down = true, Build);
            Press(ui, input, i => i.Up = true, Build);
            Press(ui, input, i => i.Left = true, Build);
            Check(ui.FocusedName == "cancel", "navigation stays inside the modal");
            // clicking a grid button under/outside the modal does nothing
            var cl0 = (bool[])clicked.Clone();
            input.AddPointer(0, 60, 40, true); Frame(ui, input, Build);
            input.ClearPointers(); input.AddPointer(0, 60, 40, false); Frame(ui, input, Build); input.ClearPointers();
            Check(!clicked[0] || cl0[0], "pointer can't click outside the modal");
            Press(ui, input, i => i.Submit = true, Build);
            open = false;
            Frame(ui, input, Build); Frame(ui, input, Build);
            Check(ui.FocusedId == before, "closing the modal gives focus back to where it was");
        }

        static void Pointers(UiTextEngine text)
        {
            var ui = new Ui(text);
            var input = new UiInput();
            var clicked = new bool[9];
            Frame(ui, input, u => BuildGrid(u, clicked)); Frame(ui, input, u => BuildGrid(u, clicked));
            // grid: padding 20, 80x40 buttons, gap 20 → b0 at (20,20), b1 at (120,20), b3 at (20, 80)
            // click: press + release in place
            input.AddPointer(0, 60, 40, true); Frame(ui, input, u => BuildGrid(u, clicked));
            input.ClearPointers(); input.AddPointer(0, 61, 41, false); Frame(ui, input, u => BuildGrid(u, clicked));
            Check(clicked[0], "press + release on a button clicks it");
            Check(ui.FocusedId == Id(ui, 0), "and focuses it");
            // drag: press, move past the threshold, come back and release: no click
            Array.Clear(clicked);
            input.ClearPointers(); input.AddPointer(0, 160, 40, true); Frame(ui, input, u => BuildGrid(u, clicked));
            input.ClearPointers(); input.AddPointer(0, 180, 40, true); Frame(ui, input, u => BuildGrid(u, clicked));
            input.ClearPointers(); input.AddPointer(0, 160, 40, false); Frame(ui, input, u => BuildGrid(u, clicked));
            Check(!clicked[1], "a drag past the threshold doesn't click");
            // two pointers on two buttons at once
            Array.Clear(clicked);
            input.ClearPointers(); input.AddPointer(1, 60, 100, true); input.AddPointer(2, 160, 100, true); Frame(ui, input, u => BuildGrid(u, clicked));
            input.ClearPointers(); input.AddPointer(1, 60, 100, false); input.AddPointer(2, 160, 100, false); Frame(ui, input, u => BuildGrid(u, clicked));
            Check(clicked[3] && clicked[4], "two pointers click two buttons in the same frame");
            // a pointer lost while pressed (finger lifted off-screen): no click
            Array.Clear(clicked);
            input.ClearPointers(); input.AddPointer(3, 60, 160, true); Frame(ui, input, u => BuildGrid(u, clicked));
            input.ClearPointers(); Frame(ui, input, u => BuildGrid(u, clicked));
            Check(!clicked[6], "a pointer that disappears mid-press doesn't click");
        }

        static void Repeat(UiTextEngine text)
        {
            var ui = new Ui(text);
            var input = new UiInput { NavDevice = true };
            var clicked = new bool[9];
            var list = new UiStyle { Gap = 4 };
            void Build(Ui u) { u.Begin("list", list); for (int i = 0; i < 30; i++) u.Button("r", i, null, Btn); u.End(); }
            Frame(ui, input, Build); Frame(ui, input, Build);
            // hold Down for one second at 60 fps: 1 + (1 - 0.4) / 0.075 ≈ 9 moves
            for (int f = 0; f < 60; f++) { input.ClearButtons(); input.Down = true; Frame(ui, input, Build); }
            input.ClearButtons(); Frame(ui, input, Build);
            int at = -1;
            for (int i = 0; i < 30; i++) if (ui.FocusedId == Ui.ChildId(Ui.ChildId(0, "list"), "r", i)) at = i;
            Check(at >= 8 && at <= 10, $"key repeat: holding Down 1 s moves ~9 items (moved {at})");
        }

        static void Exit(UiTextEngine text)
        {
            var ui = new Ui(text);
            var input = new UiInput();
            var st = new UiStyle { Width = 50, Height = 50, Background = UiColor.White, Exit = new UiStateStyle { Opacity = 0 }, Transition = new UiTransition { Duration = 0.2f, Ease = UiEase.Linear } };
            bool show = true;
            void Build(Ui u) { if (show) { u.Begin("fade", st); u.End(); } }
            Frame(ui, input, Build); Frame(ui, input, Build);
            int n0 = ui.NodeCount;
            show = false;
            Frame(ui, input, Build);
            int during = ui.Canvas.ShapeCount;
            for (int f = 0; f < 20; f++) Frame(ui, input, Build);
            Check(n0 == 1 && during == 1 && ui.NodeCount == 0 && ui.Canvas.ShapeCount == 0, "an element with an exit transition is drawn while leaving, then removed");
        }

        static void Sheet()
        {
            var sheet = UiStyleSheet.Parse(@"{ ""base"": { ""padding"": [8, 4], ""radius"": 6, ""background"": ""#102030"", ""width"": ""grow"" },
                ""child"": { ""extends"": ""base"", ""background"": ""#ff0000"", ""height"": ""50%"", ""focus"": { ""scale"": 1.1 } } }");
            var c = sheet["child"];
            Check(c.Padding.L == 8 && c.Padding.T == 4 && c.Radius.TL == 6 && c.Background == UiColor.Hex("#ff0000") && c.Width.Mode == UiSizeMode.Grow
                && c.Height.Mode == UiSizeMode.Percent && Near(c.Height.Value, 0.5f) && c.Focus?.Scale == 1.1f, "style sheet: values, extends, sizes, state overrides");
            sheet.Reload(@"{ ""child"": { ""background"": ""#00ff00"" } }");
            Check(ReferenceEquals(sheet["child"], c) && c.Background == UiColor.Hex("#00ff00"), "Reload updates the same style object in place");
            var round = UiStyleSheet.Parse(sheet.ToJson());
            Check(round["base"].Radius.TL == 6 && round["base"].Width.Mode == UiSizeMode.Grow, "style sheet round-trips through JSON");
        }

        const string Long = "The quick brown fox jumps over the lazy dog";
        static bool Near(float a, float b) => MathF.Abs(a - b) < 0.6f;
    }
}
