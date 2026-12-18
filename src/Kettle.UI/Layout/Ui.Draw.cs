using System;
using System.Numerics;

namespace Kettle.UI
{
    // Drawing the tree into the canvas, and the declarative transitions: each element's look is a target computed
    // from its style and state (hover / focus / press / disabled, enter / exit), approached by a tween or a spring.
    public sealed partial class Ui
    {
        void Draw()
        {
            Canvas.Begin(width, height, Scale);
            Canvas.Time = time;
            for (var c = root.FirstChild; c != null; c = c.Next) DrawNode(c, root.Rect, false);
            for (int i = exiting.Count - 1; i >= 0; i--)
            {
                var n = exiting[i];
                n.ExitTime += frameDt;
                DrawNode(n, n.Parent?.Rect ?? root.Rect, true);
                bool done = n.Style.Transition.Spring ? (n.ExitTime > 2f || UiVisual.Same(n.Current, n.Target)) : n.TweenT >= n.Style.Transition.Duration;
                if (done || n.ExitTime > 5f)
                {
                    exiting.RemoveAt(i);
                    RemoveSubtree(n);
                    layoutDirty = true;
                }
            }
        }

        void RemoveSubtree(UiNode n)
        {
            for (var c = n.FirstChild; c != null; c = c.Next) RemoveSubtree(c);
            if (n == focused) focused = null;
            n.Exiting = false;
            nodes.Remove(n.Id);
        }

        static void Apply(ref UiVisual v, UiStateStyle o)
        {
            if (o == null) return;
            if (o.Background.HasValue) UiVisual.SetColor(ref v, UiVisual.Bg, o.Background.Value);
            if (o.BorderColor.HasValue) UiVisual.SetColor(ref v, UiVisual.Border, o.BorderColor.Value);
            if (o.TextColor.HasValue) UiVisual.SetColor(ref v, UiVisual.Text, o.TextColor.Value);
            if (o.ShadowColor.HasValue) UiVisual.SetColor(ref v, UiVisual.Shadow, o.ShadowColor.Value);
            if (o.BorderWidth.HasValue) v[UiVisual.BorderW] = o.BorderWidth.Value;
            if (o.Scale.HasValue) v[UiVisual.Scale] = o.Scale.Value;
            if (o.Opacity.HasValue) v[UiVisual.Opacity] = o.Opacity.Value;
            if (o.OffsetX.HasValue) v[UiVisual.OffX] = o.OffsetX.Value;
            if (o.OffsetY.HasValue) v[UiVisual.OffY] = o.OffsetY.Value;
        }

        static float Ease(UiEase e, float t)
        {
            t = Math.Clamp(t, 0f, 1f);
            switch (e)
            {
                case UiEase.Linear: return t;
                case UiEase.OutCubic: { float u = 1 - t; return 1 - u * u * u; }
                case UiEase.InOutCubic: return t < 0.5f ? 4 * t * t * t : 1 - MathF.Pow(-2 * t + 2, 3) / 2;
                case UiEase.OutQuint: { float u = 1 - t; return 1 - u * u * u * u * u; }
                case UiEase.OutBack: { const float c1 = 1.70158f, c3 = c1 + 1; float u = t - 1; return 1 + c3 * u * u * u + c1 * u * u; }
            }
            return t;
        }

        void Animate(UiNode n, bool exitingNow)
        {
            var s = n.Style;
            UiVisual target = default;
            UiVisual.SetColor(ref target, UiVisual.Bg, s.Background);
            UiVisual.SetColor(ref target, UiVisual.Border, s.BorderColor);
            UiVisual.SetColor(ref target, UiVisual.Text, TextStyleOf(n).Color);
            UiVisual.SetColor(ref target, UiVisual.Shadow, s.ShadowColor);
            target[UiVisual.Scale] = 1; target[UiVisual.Opacity] = 1; target[UiVisual.BorderW] = s.BorderWidth;
            if (exitingNow) Apply(ref target, s.Exit);
            else
            {
                if (n.Hovered) Apply(ref target, s.Hover);
                if (n.Focused) Apply(ref target, s.Focus);
                if (n.Pressed) Apply(ref target, s.Press);
                if (n.Disabled) Apply(ref target, s.Disabled);
            }
            var tr = s.Transition;
            if (!n.HasVisual)
            {
                n.HasVisual = true;
                n.Current = target;
                if (s.Enter != null) Apply(ref n.Current, s.Enter);
                n.From = n.Current; n.Target = target; n.TweenT = 0;
                n.Velocity = default;
            }
            else if (!UiVisual.Same(target, n.Target))
            {
                n.From = n.Current; n.Target = target; n.TweenT = 0;
            }
            float dt = MathF.Min(frameDt, 1f / 20f);
            if (tr.Spring)
            {
                float k = MathF.Max(1, tr.Stiffness), c = MathF.Max(0, tr.Damping);
                // two half steps, semi-implicit Euler (stable for UI stiffnesses at 30+ fps)
                for (int step = 0; step < 2; step++)
                {
                    float h = dt * 0.5f;
                    for (int i = 0; i < UiVisual.Count; i++)
                    {
                        float a = k * (n.Target[i] - n.Current[i]) - c * n.Velocity[i];
                        n.Velocity[i] += a * h;
                        n.Current[i] += n.Velocity[i] * h;
                    }
                }
            }
            else
            {
                n.TweenT += dt;
                float f = tr.Duration <= 0 ? 1 : Ease(tr.Ease, n.TweenT / tr.Duration);
                for (int i = 0; i < UiVisual.Count; i++) n.Current[i] = n.From[i] + (n.Target[i] - n.From[i]) * f;
            }
        }

        void DrawNode(UiNode n, UiRect parentRect, bool exitingNow)
        {
            var s = n.Style;
            if (!n.Visible && !exitingNow) return;
            Animate(n, exitingNow || n.Exiting);
            ref var v = ref n.Current;
            float opacity = s.Opacity * v[UiVisual.Opacity];
            if (opacity <= 0.002f) return;
            var r = n.Rect;
            float scale = v[UiVisual.Scale], ox = v[UiVisual.OffX], oy = v[UiVisual.OffY];
            bool xf = MathF.Abs(scale - 1) > 1e-4f || ox != 0 || oy != 0;
            if (xf) Canvas.PushTransform(scale, r.CenterX, r.CenterY, ox, oy);
            bool op = opacity < 0.999f;
            if (op) Canvas.PushOpacity(opacity);

            var shadow = UiVisual.GetColor(v, UiVisual.Shadow);
            float radius = MathF.Max(MathF.Max(s.Radius.TL, s.Radius.TR), MathF.Max(s.Radius.BR, s.Radius.BL));
            if (shadow.IsVisible && (s.ShadowBlur > 0 || s.ShadowSpread > 0 || s.ShadowOffset != Vector2.Zero))
                Canvas.Shadow(r, radius, s.ShadowBlur, shadow, s.ShadowOffset.X, s.ShadowOffset.Y, s.ShadowSpread);
            bool clipsChildren = (s.Clip || s.Scroll != UiScroll.None) && n.FirstChild != null;
            var bg = UiVisual.GetColor(v, UiVisual.Bg);
            var border = UiVisual.GetColor(v, UiVisual.Border);
            float bw = v[UiVisual.BorderW];
            if (s.Glass)
            {
                Canvas.Glass(r, s.Radius, s.GlassLook, clipsChildren ? 0 : bw, border);
                if (bg.IsVisible) Canvas.RoundRect(r, s.Radius, Paint(s, bg, r));
            }
            else if (bg.IsVisible || (bw > 0 && border.IsVisible && !clipsChildren))
                Canvas.RoundRect(r, s.Radius, Paint(s, bg, r), clipsChildren ? 0 : bw, border);

            if (n.Kind == UiKind.Image && n.Image != null)
                Canvas.Image(n.Image, r.Inset(s.Padding.L, s.Padding.T, s.Padding.R, s.Padding.B), s.ImageTint, s.Radius, n.ImageUv);
            if (n.Shaped != null)
            {
                var ts = TextStyleOf(n);
                var box = r.Inset(s.Padding.L, s.Padding.T, s.Padding.R, s.Padding.B);
                float ty = box.Y + AlignOffset(s.AlignItems == UiAlign.Stretch ? UiAlign.Start : s.AlignItems, box.H, n.Shaped.Height);
                Canvas.Text(n.Shaped, box.X, MathF.Round(ty), ts, UiVisual.GetColor(v, UiVisual.Text), box.W);
            }
            if (n.Kind == UiKind.Custom && n.Drawable != null)
                n.Drawable.Draw(Canvas, new UiDrawContext(r, parentRect, n.Focused, n.Hovered, n.Pressed, n.Data, time));

            bool clip = s.Clip || s.Scroll != UiScroll.None;
            if (clip)
            {
                var f = s.ClipFeather;
                if (s.Scroll == UiScroll.Vertical)
                {
                    float maxY = MathF.Max(0, n.ContentH - n.H);
                    f.T *= Math.Clamp(n.ScrollY / MathF.Max(1, f.T), 0, 1);
                    f.B *= Math.Clamp((maxY - n.ScrollY) / MathF.Max(1, f.B), 0, 1);
                }
                else if (s.Scroll == UiScroll.Horizontal)
                {
                    float maxX = MathF.Max(0, n.ContentW - n.W);
                    f.L *= Math.Clamp(n.ScrollX / MathF.Max(1, f.L), 0, 1);
                    f.R *= Math.Clamp((maxX - n.ScrollX) / MathF.Max(1, f.R), 0, 1);
                }
                Canvas.PushClip(r, s.Radius, f);
            }
            for (var c = n.FirstChild; c != null; c = c.Next) DrawNode(c, r, exitingNow);
            if (clip) Canvas.PopClip();
            // a clipping element's border goes over its content (a framed picture, the map's ring)
            if (clipsChildren && bw > 0 && border.IsVisible) Canvas.RoundRect(r, s.Radius, UiColor.Transparent, bw, border);

            if (s.Scroll == UiScroll.Vertical && n.ContentH > n.H + 1)
            {
                float track = r.H - 8, thumb = MathF.Max(24, track * n.H / n.ContentH);
                float t = (n.ScrollY / (n.ContentH - n.H)) * (track - thumb);
                Canvas.RoundRect(new UiRect(r.Right - 6, r.Y + 4 + t, 3, thumb), 1.5f, new UiColor(255, 255, 255, 70));
            }
            if (op) Canvas.PopOpacity();
            if (xf) Canvas.PopTransform();
        }

        static UiPaint Paint(UiStyle s, UiColor bg, UiRect r)
        {
            if (s.Gradient == UiGradient.None) return bg;
            var c = r.Center;
            if (s.Gradient == UiGradient.Radial) return UiPaint.Radial(c, MathF.Max(r.W, r.H) * 0.5f, bg, s.Background2);
            if (s.Gradient == UiGradient.Conic) return UiPaint.Conic(c, s.GradientAngle, bg, s.Background2);
            float a = s.GradientAngle * MathF.PI / 180f;
            var d = new Vector2(MathF.Sin(a), -MathF.Cos(a));
            float ext = MathF.Abs(d.X) * r.W * 0.5f + MathF.Abs(d.Y) * r.H * 0.5f;
            return UiPaint.Linear(c - d * ext, bg, c + d * ext, s.Background2);
        }
    }
}
