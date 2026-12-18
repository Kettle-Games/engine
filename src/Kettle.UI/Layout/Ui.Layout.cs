using System;

namespace Kettle.UI
{
    // Flexbox-style layout in passes over the whole tree (only on frames where something changed):
    //   1. fit widths, bottom-up (content, text unwrapped; minimum = longest word)
    //   2. final widths, top-down (grow / shrink along rows, stretch across columns, %, wrap lines)
    //   3. text wraps to its final width; fit heights, bottom-up
    //   4. final heights, top-down
    //   5. positions (justify, align, anchors)
    // Scrolling and the screen rectangles are applied every frame afterwards (Place), so scrolling never re-lays out.
    public sealed partial class Ui
    {
        static bool Flow(UiNode c) => c.Style.Position == UiPosition.Flow;

        void Layout()
        {
            root.W = width; root.H = height;
            FitWidth(root);
            SizeWidths(root);
            FitHeight(root);
            SizeHeights(root);
            Position(root);
        }

        // ------------------------------------------------------------------ widths

        void FitWidth(UiNode n)
        {
            var s = n.Style;
            for (var c = n.FirstChild; c != null; c = c.Next) FitWidth(c);
            float content = 0, minContent = 0;
            if (n.Text != null && (n.Kind == UiKind.Text || n.Kind == UiKind.Button))
            {
                var ts = TextStyleOf(n);
                var t = TextEngine.Shape(n.Text, ts, 0);
                content = t.Width;
                minContent = ts.Wrap ? t.MinWidth : (ts.Ellipsis ? MathF.Min(t.Width, ts.Size * 2) : t.Width);
            }
            else if (n.Kind == UiKind.Image && n.Image != null)
            {
                content = minContent = n.Image.Width * MathF.Abs(n.ImageUv.Z - n.ImageUv.X);
            }
            int count = 0;
            float sum = 0, max = 0, minSum = 0, minMax = 0;
            for (var c = n.FirstChild; c != null; c = c.Next)
            {
                if (!Flow(c)) continue;
                count++;
                sum += c.FitW; max = MathF.Max(max, c.FitW);
                minSum += c.MinW; minMax = MathF.Max(minMax, c.MinW);
            }
            if (count > 0)
            {
                if (s.Direction == UiDirection.Row)
                {
                    content = MathF.Max(content, sum + s.Gap * (count - 1));
                    minContent = MathF.Max(minContent, s.Wrap ? minMax : minSum + s.Gap * (count - 1));
                }
                else { content = MathF.Max(content, max); minContent = MathF.Max(minContent, minMax); }
            }
            if (s.Scroll == UiScroll.Horizontal) minContent = 0;
            float pad = s.Padding.Horizontal;
            switch (s.Width.Mode)
            {
                case UiSizeMode.Fixed: n.FitW = n.MinW = s.Width.Value; break;
                case UiSizeMode.Percent: n.FitW = 0; n.MinW = 0; break;
                default:
                    n.FitW = content + pad;
                    n.MinW = (s.Shrink > 0 ? minContent : content) + pad;
                    break;
            }
            n.FitW = Clamp(n.FitW, s.MinWidth, s.MaxWidth);
            n.MinW = MathF.Min(Clamp(n.MinW, s.MinWidth, s.MaxWidth), n.FitW);
        }

        static float Clamp(float v, float min, float max)
        {
            if (max > 0 && v > max) v = max;
            if (v < min) v = min;
            return v;
        }

        static UiSize SizeOf(UiNode c, bool x) => x ? c.Style.Width : c.Style.Height;
        static float GetSize(UiNode c, bool x) => x ? c.W : c.H;
        static void SetSize(UiNode c, bool x, float v) { if (x) c.W = v; else c.H = v; }
        static float FitOf(UiNode c, bool x) => x ? c.FitW : c.FitH;
        static float MinOf(UiNode c, bool x) => x ? c.MinW : c.MinH;
        static float MaxOf(UiNode c, bool x) => x ? c.Style.MaxWidth : c.Style.MaxHeight;
        static float MinStyleOf(UiNode c, bool x) => x ? c.Style.MinWidth : c.Style.MinHeight;

        static float Base(UiNode c, bool x, float inner)
        {
            var sz = SizeOf(c, x);
            float b = sz.Mode switch
            {
                UiSizeMode.Fixed => sz.Value,
                UiSizeMode.Percent => inner * sz.Value,
                _ => FitOf(c, x),
            };
            return Clamp(b, MinStyleOf(c, x), MaxOf(c, x));
        }

        /// <summary>Sizes flow children along the parent's main axis: base sizes, then grow into free space or shrink.</summary>
        void DistributeMain(UiNode n, bool x, float inner, int line)
        {
            var s = n.Style;
            int count = 0;
            float used = 0;
            for (var c = n.FirstChild; c != null; c = c.Next)
            {
                if (!Flow(c) || (line >= 0 && c.WrapLine != line)) continue;
                float b = Base(c, x, inner);
                SetSize(c, x, b);
                used += b; count++;
                frozen[0] = false;
            }
            if (count == 0) return;
            float gaps = s.Gap * (count - 1);
            float free = inner - used - gaps;
            bool scrollAxis = (x && s.Scroll == UiScroll.Horizontal) || (!x && s.Scroll == UiScroll.Vertical);
            if (free > 0.01f)
            {
                for (int iter = 0; iter < 4 && free > 0.01f; iter++)
                {
                    float total = 0;
                    for (var c = n.FirstChild; c != null; c = c.Next)
                        if (Flow(c) && (line < 0 || c.WrapLine == line) && SizeOf(c, x).Mode == UiSizeMode.Grow && !AtMax(c, x)) total += MathF.Max(SizeOf(c, x).Value, 0.0001f);
                    if (total <= 0) break;
                    float f = free;
                    for (var c = n.FirstChild; c != null; c = c.Next)
                    {
                        if (!Flow(c) || (line >= 0 && c.WrapLine != line) || SizeOf(c, x).Mode != UiSizeMode.Grow || AtMax(c, x)) continue;
                        float add = f * MathF.Max(SizeOf(c, x).Value, 0.0001f) / total;
                        float v = Clamp(GetSize(c, x) + add, 0, MaxOf(c, x));
                        free -= v - GetSize(c, x);
                        SetSize(c, x, v);
                    }
                }
            }
            else if (free < -0.01f && !scrollAxis)
            {
                for (int iter = 0; iter < 4 && free < -0.01f; iter++)
                {
                    float total = 0;
                    for (var c = n.FirstChild; c != null; c = c.Next)
                        if (Flow(c) && (line < 0 || c.WrapLine == line) && c.Style.Shrink > 0 && GetSize(c, x) > MinOf(c, x) + 0.01f) total += c.Style.Shrink * GetSize(c, x);
                    if (total <= 0) break;
                    float f = -free;
                    for (var c = n.FirstChild; c != null; c = c.Next)
                    {
                        if (!Flow(c) || (line >= 0 && c.WrapLine != line) || c.Style.Shrink <= 0 || GetSize(c, x) <= MinOf(c, x) + 0.01f) continue;
                        float sub = f * c.Style.Shrink * GetSize(c, x) / total;
                        float v = MathF.Max(GetSize(c, x) - sub, MinOf(c, x));
                        free += GetSize(c, x) - v;
                        SetSize(c, x, v);
                    }
                }
            }
        }
        readonly bool[] frozen = new bool[1];
        static bool AtMax(UiNode c, bool x) { float m = MaxOf(c, x); return m > 0 && GetSize(c, x) >= m - 0.01f; }

        /// <summary>Sizes flow children across the parent's cross axis (stretch, %, fit clamped to the space).</summary>
        static void SizeCross(UiNode n, bool x, float inner)
        {
            var s = n.Style;
            for (var c = n.FirstChild; c != null; c = c.Next)
            {
                if (!Flow(c)) continue;
                var sz = SizeOf(c, x);
                var align = c.Style.AlignSelf ?? s.AlignItems;
                float v;
                if (sz.Mode == UiSizeMode.Grow || (align == UiAlign.Stretch && sz.Mode == UiSizeMode.Fit)) v = inner;
                else if (sz.Mode == UiSizeMode.Percent) v = inner * sz.Value;
                else if (sz.Mode == UiSizeMode.Fixed) v = sz.Value;
                else v = c.Style.Shrink > 0 ? MathF.Min(FitOf(c, x), MathF.Max(inner, MinOf(c, x))) : FitOf(c, x);
                SetSize(c, x, Clamp(v, MinStyleOf(c, x), MaxOf(c, x)));
            }
        }

        static void SizeAnchored(UiNode n, bool x)
        {
            float full = x ? n.W : n.H;
            for (var c = n.FirstChild; c != null; c = c.Next)
            {
                if (Flow(c)) continue;
                var sz = SizeOf(c, x);
                float v = sz.Mode switch
                {
                    UiSizeMode.Fixed => sz.Value,
                    UiSizeMode.Percent => full * sz.Value,
                    UiSizeMode.Grow => full,
                    _ => FitOf(c, x),
                };
                SetSize(c, x, Clamp(v, MinStyleOf(c, x), MaxOf(c, x)));
            }
        }

        void SizeWidths(UiNode n)
        {
            var s = n.Style;
            float inner = MathF.Max(0, n.W - s.Padding.Horizontal);
            if (s.Direction == UiDirection.Row)
            {
                if (s.Wrap)
                {
                    int line = 0; float lineW = 0; bool any = false;
                    for (var c = n.FirstChild; c != null; c = c.Next)
                    {
                        if (!Flow(c)) continue;
                        float b = Base(c, true, inner);
                        if (any && lineW + s.Gap + b > inner + 0.01f) { line++; lineW = 0; any = false; }
                        lineW += (any ? s.Gap : 0) + b; any = true;
                        c.WrapLine = line;
                    }
                    for (int l = 0; l <= line; l++) DistributeMain(n, true, inner, l);
                }
                else DistributeMain(n, true, inner, -1);
            }
            else SizeCross(n, true, inner);
            SizeAnchored(n, true);
            for (var c = n.FirstChild; c != null; c = c.Next) SizeWidths(c);
        }

        // ------------------------------------------------------------------ heights

        void FitHeight(UiNode n)
        {
            var s = n.Style;
            for (var c = n.FirstChild; c != null; c = c.Next) FitHeight(c);
            float content = 0;
            n.Shaped = null;
            if (n.Text != null && (n.Kind == UiKind.Text || n.Kind == UiKind.Button))
            {
                var ts = TextStyleOf(n);
                float maxW = MathF.Max(1, n.W - s.Padding.Horizontal);
                bool needs = ts.Wrap || ts.Ellipsis;
                var t = TextEngine.Shape(n.Text, ts, needs ? maxW : 0);
                // don't wrap text that fits (keeps the cache key stable when containers resize)
                if (needs && t.Width <= maxW && !t.Truncated && t.LineCount == 1)
                {
                    var t0 = TextEngine.Shape(n.Text, ts, 0);
                    if (t0.Width <= maxW) t = t0;
                }
                n.Shaped = t;
                n.TextMaxWidth = maxW;
                content = t.Height;
            }
            else if (n.Kind == UiKind.Image && n.Image != null)
            {
                float uw = MathF.Abs(n.ImageUv.Z - n.ImageUv.X), uh = MathF.Abs(n.ImageUv.W - n.ImageUv.Y);
                content = s.Width.Mode == UiSizeMode.Fit ? n.Image.Height * uh : n.W * (n.Image.Height * uh) / MathF.Max(1, n.Image.Width * uw);
            }
            int count = 0;
            float sum = 0, max = 0, minSum = 0, minMax = 0;
            int lines = 0; float lineMax = 0, linesSum = 0; int curLine = -1;
            for (var c = n.FirstChild; c != null; c = c.Next)
            {
                if (!Flow(c)) continue;
                count++;
                sum += c.FitH; max = MathF.Max(max, c.FitH);
                minSum += c.MinH; minMax = MathF.Max(minMax, c.MinH);
                if (c.WrapLine != curLine) { if (curLine >= 0) linesSum += lineMax; curLine = c.WrapLine; lineMax = 0; lines++; }
                lineMax = MathF.Max(lineMax, c.FitH);
            }
            linesSum += lineMax;
            float minContent = content;
            if (count > 0)
            {
                if (s.Direction == UiDirection.Column) { content = MathF.Max(content, sum + s.Gap * (count - 1)); minContent = MathF.Max(minContent, minSum + s.Gap * (count - 1)); }
                else if (s.Wrap) { content = MathF.Max(content, linesSum + s.WrapGap * (lines - 1)); minContent = content; }
                else { content = MathF.Max(content, max); minContent = MathF.Max(minContent, minMax); }
            }
            if (s.Scroll == UiScroll.Vertical) minContent = 0;
            float pad = s.Padding.Vertical;
            switch (s.Height.Mode)
            {
                case UiSizeMode.Fixed: n.FitH = n.MinH = s.Height.Value; break;
                case UiSizeMode.Percent: n.FitH = 0; n.MinH = 0; break;
                default:
                    n.FitH = content + pad;
                    n.MinH = (s.Shrink > 0 ? minContent : content) + pad;
                    break;
            }
            n.FitH = Clamp(n.FitH, s.MinHeight, s.MaxHeight);
            n.MinH = MathF.Min(Clamp(n.MinH, s.MinHeight, s.MaxHeight), n.FitH);
        }

        void SizeHeights(UiNode n)
        {
            var s = n.Style;
            float inner = MathF.Max(0, n.H - s.Padding.Vertical);
            if (s.Direction == UiDirection.Column) DistributeMain(n, false, inner, -1);
            else if (s.Wrap)
            {
                // each line is as tall as its tallest item; stretch within the line
                int line = -1; float lh = 0;
                for (var c = n.FirstChild; c != null; c = c.Next)
                {
                    if (!Flow(c)) continue;
                    if (c.WrapLine != line) { if (line >= 0) StretchLine(n, line, lh); line = c.WrapLine; lh = 0; }
                    var sz = c.Style.Height;
                    float v = sz.Mode == UiSizeMode.Fixed ? sz.Value : sz.Mode == UiSizeMode.Percent ? inner * sz.Value : c.FitH;
                    c.H = Clamp(v, c.Style.MinHeight, c.Style.MaxHeight);
                    lh = MathF.Max(lh, c.H);
                }
                if (line >= 0) StretchLine(n, line, lh);
            }
            else SizeCross(n, false, inner);
            SizeAnchored(n, false);
            for (var c = n.FirstChild; c != null; c = c.Next) SizeHeights(c);
        }

        static void StretchLine(UiNode n, int line, float lh)
        {
            for (var c = n.FirstChild; c != null; c = c.Next)
            {
                if (!Flow(c) || c.WrapLine != line) continue;
                var align = c.Style.AlignSelf ?? n.Style.AlignItems;
                if (c.Style.Height.Mode == UiSizeMode.Grow || (align == UiAlign.Stretch && c.Style.Height.Mode == UiSizeMode.Fit)) c.H = Clamp(lh, c.Style.MinHeight, c.Style.MaxHeight);
            }
        }

        // ------------------------------------------------------------------ positions

        static void Justify(UiJustify j, float free, int count, float gap, out float start, out float between)
        {
            start = 0; between = gap;
            if (free <= 0) return;
            switch (j)
            {
                case UiJustify.Center: start = free * 0.5f; break;
                case UiJustify.End: start = free; break;
                case UiJustify.SpaceBetween: if (count > 1) between = gap + free / (count - 1); else start = 0; break;
                case UiJustify.SpaceAround: between = gap + free / count; start = free / count * 0.5f; break;
                case UiJustify.SpaceEvenly: between = gap + free / (count + 1); start = free / (count + 1); break;
            }
        }

        static float AlignOffset(UiAlign a, float space, float size) => a switch
        {
            UiAlign.Center => (space - size) * 0.5f,
            UiAlign.End => space - size,
            _ => 0,
        };

        void Position(UiNode n)
        {
            var s = n.Style;
            var p = s.Padding;
            float innerW = MathF.Max(0, n.W - p.Horizontal), innerH = MathF.Max(0, n.H - p.Vertical);
            bool row = s.Direction == UiDirection.Row;
            if (row && s.Wrap)
            {
                float y = p.T;
                int line = -1;
                UiNode lineFirst = null;
                for (var c = n.FirstChild; ; c = c.Next)
                {
                    if (c != null && !Flow(c)) continue;
                    if (c == null || c.WrapLine != line)
                    {
                        if (lineFirst != null) y += PlaceLine(n, lineFirst, line, y, innerW) + s.WrapGap;
                        if (c == null) break;
                        line = c.WrapLine; lineFirst = c;
                    }
                }
            }
            else
            {
                int count = 0; float total = 0;
                for (var c = n.FirstChild; c != null; c = c.Next) if (Flow(c)) { count++; total += row ? c.W : c.H; }
                float free = (row ? innerW : innerH) - total - s.Gap * Math.Max(0, count - 1);
                Justify(s.Justify, free, count, s.Gap, out float start, out float between);
                float cursor = (row ? p.L : p.T) + start;
                for (var c = n.FirstChild; c != null; c = c.Next)
                {
                    if (!Flow(c)) continue;
                    var align = c.Style.AlignSelf ?? s.AlignItems;
                    if (row) { c.X = cursor; c.Y = p.T + AlignOffset(align, innerH, c.H); cursor += c.W + between; }
                    else { c.Y = cursor; c.X = p.L + AlignOffset(align, innerW, c.W); cursor += c.H + between; }
                }
            }
            float cw = 0, ch = 0;
            for (var c = n.FirstChild; c != null; c = c.Next)
            {
                if (!Flow(c))
                {
                    var cs = c.Style;
                    c.X = cs.Anchor.X * n.W + cs.Offset.X - cs.Pivot.X * c.W;
                    c.Y = cs.Anchor.Y * n.H + cs.Offset.Y - cs.Pivot.Y * c.H;
                }
                else { cw = MathF.Max(cw, c.X + c.W); ch = MathF.Max(ch, c.Y + c.H); }
                Position(c);
            }
            n.ContentW = cw + p.R;
            n.ContentH = ch + p.B;
        }

        float PlaceLine(UiNode n, UiNode first, int line, float y, float innerW)
        {
            var s = n.Style;
            int count = 0; float total = 0, lh = 0;
            for (var c = first; c != null; c = c.Next) if (Flow(c) && c.WrapLine == line) { count++; total += c.W; lh = MathF.Max(lh, c.H); }
            Justify(s.Justify, innerW - total - s.Gap * Math.Max(0, count - 1), count, s.Gap, out float start, out float between);
            float x = s.Padding.L + start;
            for (var c = first; c != null; c = c.Next)
            {
                if (!Flow(c) || c.WrapLine != line) continue;
                c.X = x; c.Y = y + AlignOffset(c.Style.AlignSelf ?? s.AlignItems, lh, c.H);
                x += c.W + between;
            }
            return lh;
        }

        // ------------------------------------------------------------------ every frame: scroll and screen rects

        float frameDt;

        void Place(UiNode n, float px, float py, UiRect clip)
        {
            var s = n.Style;
            if (n != root) n.Rect = new UiRect(px + n.X, py + n.Y, n.W, n.H);
            n.ClipRect = UiRect.Intersect(clip, n.Rect);
            n.Visible = n.ClipRect.W > 0 && n.ClipRect.H > 0;
            if (s.Scroll != UiScroll.None)
            {
                float maxY = MathF.Max(0, n.ContentH - n.H), maxX = MathF.Max(0, n.ContentW - n.W);
                n.ScrollTargetY = Math.Clamp(n.ScrollTargetY, 0, maxY);
                n.ScrollTargetX = Math.Clamp(n.ScrollTargetX, 0, maxX);
                float k = 1 - MathF.Exp(-frameDt * 16f);
                n.ScrollY += (n.ScrollTargetY - n.ScrollY) * k;
                n.ScrollX += (n.ScrollTargetX - n.ScrollX) * k;
                if (MathF.Abs(n.ScrollY - n.ScrollTargetY) < 0.25f) n.ScrollY = n.ScrollTargetY;
                if (MathF.Abs(n.ScrollX - n.ScrollTargetX) < 0.25f) n.ScrollX = n.ScrollTargetX;
            }
            else { n.ScrollX = n.ScrollY = 0; }
            var childClip = (s.Clip || s.Scroll != UiScroll.None) ? n.ClipRect : clip;
            float cx = n.Rect.X - n.ScrollX, cy = n.Rect.Y - n.ScrollY;
            for (var c = n.FirstChild; c != null; c = c.Next) Place(c, cx, cy, childClip);
        }
    }
}
