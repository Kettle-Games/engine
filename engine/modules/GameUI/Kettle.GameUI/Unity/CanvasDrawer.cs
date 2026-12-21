using System.Numerics;
using Kettle.Platform;

namespace Kettle.GameUI;

/// <summary>
/// Draws Unity-style canvases into the game UI's canvas each frame, after the UI declared in code: lays each
/// RectTransform out in its parent's rectangle, top down, and draws its Graphics in hierarchy order. A turn about z
/// turns images and children's places (sliced images and text stay upright); scale is applied. Allocates nothing once its lists have grown.
/// </summary>
public sealed class CanvasDrawer
{
    readonly GameUiSystem system;
    readonly List<Canvas> roots = new();
    UiFontFamily bold;
    float rootHeight, k;
    // what the pointer can hit, in drawing order (screen pixels from the bottom left)
    readonly List<(Graphic graphic, Rect rect, Rect clip)> hits = new();

    /// <summary>Draws so far (a Selectable drawn in the latest one is on screen).</summary>
    internal long Draws { get; private set; }

    /// <summary>The topmost raycast target under a point (screen pixels from the bottom left), as last drawn.</summary>
    internal Graphic HitTest(Vector2 p)
    {
        for (int i = hits.Count - 1; i >= 0; i--)
        {
            var (g, r, c) = hits[i];
            if (Inside(r, p) && Inside(c, p) && !g.isDestroyed && g.isActiveAndEnabled) return g;
        }
        return null;
    }

    static bool Inside(Rect r, Vector2 p) => p.X >= r.x && p.X < r.x + r.width && p.Y >= r.y && p.Y < r.y + r.height;
    Rect Pixels(Rect r) => new(r.x * k, r.y * k, r.width * k, r.height * k);
    static Rect Intersect(Rect a, Rect b)
    {
        float x0 = MathF.Max(a.x, b.x), y0 = MathF.Max(a.y, b.y), x1 = MathF.Min(a.x + a.width, b.x + b.width), y1 = MathF.Min(a.y + a.height, b.y + b.height);
        return new Rect(x0, y0, MathF.Max(0, x1 - x0), MathF.Max(0, y1 - y0));
    }

    /// <summary>Makes a GPU texture of a Texture2D (the overlay's <see cref="GameUiOverlay.Resolve"/>); until it is set,
    /// sprites aren't drawn.</summary>
    public Func<Texture2D, GpuTexture> Textures;

    internal CanvasDrawer(GameUiSystem system) { this.system = system; }

    internal UiTextEngine Text => system.Text;
    internal float ReferencePixelsPerUnit { get; private set; } = 100;
    internal UiFontFamily Font(bool isBold) => isBold ? bold ??= UiFontFamily.SystemSans(bold: true) : null;

    /// <summary>The project's TextMesh Pro default font (TMP Settings, through Resources), its face read from the
    /// project with Kettle's sans behind it for what it lacks (Japanese, symbols); null when the project has none.
    /// Looked for once.</summary>
    internal TMP_FontAsset TmpDefault
    {
        get
        {
            if (tmpLooked) return tmpDefault;
            var runtime = system.Runtime;
            if (runtime == null) return null;
            tmpLooked = true;
            if (runtime.Resource("TMP Settings", typeof(TMP_FontAsset.Settings)) is TMP_FontAsset.Settings settings
                && runtime.Asset(settings.defaultFontAsset, typeof(TMP_FontAsset)) is TMP_FontAsset font && font.source != null)
            {
                try
                {
                    if (runtime.ReadFile?.Invoke(font.source) is { } bytes)
                    {
                        var face = new UiFont(font.source, bytes);
                        var behind = Text.DefaultFamily;
                        var fonts = new UiFont[1 + (behind?.Fonts.Length ?? 0)];
                        fonts[0] = face;
                        behind?.Fonts.CopyTo(fonts, 1);
                        font.family = new UiFontFamily("TMP " + font.name, fonts);
                        Text.Add(font.family);
                        tmpDefault = font;
                    }
                }
                catch (Exception e) when (e is IOException or InvalidDataException)
                {
                    Log.Warn($"TMP font {font.source}: {e.Message}");
                }
            }
            return tmpDefault;
        }
    }
    TMP_FontAsset tmpDefault;
    bool tmpLooked;
    internal GpuTexture Texture(Texture2D t) => Textures?.Invoke(t);

    internal static CanvasDrawer For(Behaviour b) => GameUi.Current?.Drawer;

    /// <summary>Whether this runtime has a canvas to draw.</summary>
    public bool Any()
    {
        foreach (var c in Canvas.live) if (Mine(c)) return true;
        return false;
    }

    bool Mine(Canvas c) => c.scene != null && (system.Runtime == null || c.scene.runtime == system.Runtime) && c.isActiveAndEnabled;

    /// <summary>Canvases drawn last frame.</summary>
    public int Drawn { get; private set; }

    internal void Draw(UiCanvas canvas, float screenWidth, float screenHeight)
    {
        Canvas.RaiseWillRender();
        canvas.GlassUnderlay = Canvas.frostUnderlay;
        roots.Clear();
        hits.Clear();
        Draws++;
        EventSystem.ApplyStates(this);
        foreach (var c in Canvas.live)
            if (Mine(c) && c.renderMode != RenderMode.WorldSpace && c.isRootCanvas)
            {
                int i = roots.Count;
                roots.Add(c);
                while (i > 0 && roots[i - 1].sortingOrder > c.sortingOrder) { roots[i] = roots[i - 1]; i--; }
                roots[i] = c;
            }
        Drawn = roots.Count;
        var screen = new Vector2(screenWidth, screenHeight);
        foreach (var root in roots)
        {
            if (root.entity.transform is not RectTransform rt) continue;
            var scaler = root.GetComponent<CanvasScaler>();
            k = scaler != null && scaler.enabled ? scaler.ScaleFor(screen) : root.scaleFactor;
            if (k <= 0) k = 1;
            root.scaleFactor = k;
            ReferencePixelsPerUnit = scaler != null ? scaler.referencePixelsPerUnit : root.referencePixelsPerUnit;
            var size = screen / k;
            rt.Fill(size);
            rootHeight = size.Y;
            // canvas units to the UI canvas's units (its pixels over its base scale)
            canvas.PushTransform(k / canvas.BaseScale, 0, 0);
            Node(canvas, root.entity, rt, new Rect(0, 0, size.X, size.Y), Vector2.One, 1, new Rect(0, 0, screen.X, screen.Y), true, 0);
            canvas.PopTransform();
        }
    }

    UiRect ToUi(Rect r) => new(r.x, rootHeight - r.y - r.height, r.width, r.height);

    /// <summary>The turn of the graphic being drawn, about the z axis (radians, counter-clockwise as Unity's), its
    /// parents' turns included; 0 for nearly every graphic. A turned one draws as a parallelogram about <see cref="SpinPivot"/>.</summary>
    internal float Spin;
    /// <summary>The point the graphic being drawn turns about (its pivot), in the UI canvas's units.</summary>
    internal Vector2 SpinPivot;

    /// <summary>A rectangle's corner turned by <see cref="Spin"/> about <see cref="SpinPivot"/> (the UI's y grows down).</summary>
    internal Vector2 Spun(float x, float y)
    {
        float c = MathF.Cos(Spin), s = MathF.Sin(Spin), dx = x - SpinPivot.X, dy = y - SpinPivot.Y;
        return new Vector2(SpinPivot.X + c * dx + s * dy, SpinPivot.Y - s * dx + c * dy);
    }

    /// <summary>A RectTransform's turn about z (its local rotation's; a turn about x or y isn't drawn).</summary>
    static float ZTurn(Quaternion q) => MathF.Atan2(2 * (q.W * q.Z + q.X * q.Y), 1 - 2 * (q.Y * q.Y + q.Z * q.Z));

    void Node(UiCanvas canvas, Entity e, RectTransform rt, Rect at, Vector2 scale, float alpha, Rect clip, bool blocks, float spin)
    {
        rt.drawn = at;
        var cs = e.components;
        for (int i = 0; i < cs.Count; i++)
            if (cs[i] is CanvasGroup g && g.enabled)
            {
                alpha = (g.ignoreParentGroups ? 1 : alpha) * Math.Clamp(g.alpha, 0, 1);
                blocks = (g.ignoreParentGroups || blocks) && g.blocksRaycasts;
            }
        var pixels = Pixels(at);
        for (int i = 0; i < cs.Count; i++)
            if (cs[i] is Selectable sel)
            {
                sel.screenRect = Intersect(pixels, clip);
                sel.drawnBy = this;
                sel.drawnFrame = alpha > 0 && sel.screenRect.width > 0 && sel.screenRect.height > 0 ? Draws : -1;
            }
        if (alpha <= 0) return;
        RectMask2D mask = null;
        Mask shapeMask = null;
        for (int i = 0; i < cs.Count; i++)
            if (cs[i] is Mask sm && sm.enabled && !sm.isDestroyed) shapeMask = sm;
        var pivotAt = new Vector2(at.x, at.y) + rt.pivot * new Vector2(at.width, at.height);
        Spin = spin;
        SpinPivot = new Vector2(pivotAt.X, rootHeight - pivotAt.Y);
        for (int i = 0; i < cs.Count; i++)
        {
            var c = cs[i];
            if (c.isDestroyed || !c.enabled) continue;
            if (c is Graphic gr)
            {
                if (shapeMask == null || shapeMask.showMaskGraphic) gr.Draw(canvas, ToUi(at), alpha, this);
                if (gr.raycastTarget && blocks) hits.Add((gr, pixels, clip));
            }
            else if (c is RectMask2D m) mask = m;
        }
        bool clipped = false;
        if (mask != null)
        {
            var p = mask.padding;
            var inner = new Rect(at.x + p.X, at.y + p.Y, MathF.Max(0, at.width - p.X - p.Z), MathF.Max(0, at.height - p.Y - p.W));
            canvas.PushClip(ToUi(inner));
            clip = Intersect(clip, Pixels(inner));
            clipped = true;
        }
        else if (shapeMask != null && shapeMask.graphic is { } mg && mg.enabled)
        {
            var u = ToUi(at);
            if (mg is Image { overrideSprite: { } ms } && Mask.Round(ms))
            {
                float radius = MathF.Min(u.W, u.H) * 0.5f;
                canvas.PushClip(u, new UiCorners(radius, radius, radius, radius));
            }
            else canvas.PushClip(u);
            clip = Intersect(clip, pixels);
            clipped = true;
        }

        // children: laid out in this rectangle (relative to this pivot), then placed in canvas space
        Spin = 0;
        var local = rt.rect;
        float turnCos = MathF.Cos(spin), turnSin = MathF.Sin(spin);
        var parentSize = new Vector2(local.width, local.height);
        if (LayoutGroup.Enabled<LayoutGroup>(e) is { } group) group.Arrange(e, parentSize);
        for (int i = 0; i < e.children.Count; i++)
        {
            var child = e.children[i];
            if (!child.activeSelf || child.transform is not RectTransform crt) continue;
            if (LayoutGroup.Enabled<ContentSizeFitter>(child) is { } fit) Fit(child, crt, fit);
            crt.Layout(local);
            var s = scale * new Vector2(crt.localScale.X, crt.localScale.Y);
            var size = crt.Size(parentSize) * s;
            var offset = new Vector2(crt.localPosition.X, crt.localPosition.Y) * scale;
            if (spin != 0) offset = new Vector2(turnCos * offset.X - turnSin * offset.Y, turnSin * offset.X + turnCos * offset.Y);   // a turned parent turns where its children sit
            var p = pivotAt + offset;
            var q = crt.localRotation;
            float childSpin = q.Z == 0 && q.X == 0 && q.Y == 0 ? spin : spin + ZTurn(q);
            Node(canvas, child, crt, new Rect(p.X - crt.pivot.X * size.X, p.Y - crt.pivot.Y * size.Y, size.X, size.Y), s, alpha, clip, blocks, childSpin);
        }
        if (clipped) canvas.PopClip();
    }

    static void Fit(Entity e, RectTransform rt, ContentSizeFitter fit)
    {
        if (fit.horizontalFit != ContentSizeFitter.FitMode.Unconstrained)
        {
            var (min, pref, _) = LayoutGroup.Sizes(e, 0);
            rt.SetSizeWithCurrentAnchors(RectTransform.Axis.Horizontal, fit.horizontalFit == ContentSizeFitter.FitMode.MinSize ? min : pref);
        }
        if (fit.verticalFit != ContentSizeFitter.FitMode.Unconstrained)
        {
            var (min, pref, _) = LayoutGroup.Sizes(e, 1);
            rt.SetSizeWithCurrentAnchors(RectTransform.Axis.Vertical, fit.verticalFit == ContentSizeFitter.FitMode.MinSize ? min : pref);
        }
    }
}
