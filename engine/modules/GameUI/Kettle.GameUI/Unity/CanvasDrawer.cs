using System.Numerics;
using Kettle.Platform;

namespace Kettle.GameUI;

/// <summary>
/// Draws Unity-style canvases into the game UI's canvas each frame, after the UI declared in code: lays each
/// RectTransform out in its parent's rectangle, top down, and draws its Graphics in hierarchy order. Rotation under a
/// canvas isn't applied; scale is. Allocates nothing once its lists have grown.
/// </summary>
public sealed class CanvasDrawer
{
    readonly GameUiSystem system;
    readonly List<Canvas> roots = new();
    UiFontFamily bold;
    float rootHeight;

    /// <summary>Makes a GPU texture of a Texture2D (the overlay's <see cref="GameUiOverlay.Resolve"/>); until it is set,
    /// sprites aren't drawn.</summary>
    public Func<Texture2D, GpuTexture> Textures;

    internal CanvasDrawer(GameUiSystem system) { this.system = system; }

    internal UiTextEngine Text => system.Text;
    internal float ReferencePixelsPerUnit { get; private set; } = 100;
    internal UiFontFamily Font(bool isBold) => isBold ? bold ??= UiFontFamily.SystemSans(bold: true) : null;
    internal GpuTexture Texture(Texture2D t) => Textures?.Invoke(t);

    internal static CanvasDrawer For(Behaviour b) => GameUi.Current?.Drawer;

    /// <summary>Whether this runtime has a canvas to draw.</summary>
    public bool Any()
    {
        foreach (var c in Canvas.enabled) if (Mine(c)) return true;
        return false;
    }

    bool Mine(Canvas c) => c.scene != null && (system.Runtime == null || c.scene.runtime == system.Runtime) && c.isActiveAndEnabled;

    /// <summary>Canvases drawn last frame.</summary>
    public int Drawn { get; private set; }

    internal void Draw(UiCanvas canvas, float screenWidth, float screenHeight)
    {
        roots.Clear();
        foreach (var c in Canvas.enabled)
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
            float k = scaler != null && scaler.enabled ? scaler.ScaleFor(screen) : root.scaleFactor;
            if (k <= 0) k = 1;
            root.scaleFactor = k;
            ReferencePixelsPerUnit = scaler != null ? scaler.referencePixelsPerUnit : root.referencePixelsPerUnit;
            var size = screen / k;
            rt.Fill(size);
            rootHeight = size.Y;
            // canvas units to the UI canvas's units (its pixels over its base scale)
            canvas.PushTransform(k / canvas.BaseScale, 0, 0);
            Node(canvas, root.entity, rt, new Rect(0, 0, size.X, size.Y), Vector2.One, 1);
            canvas.PopTransform();
        }
    }

    UiRect ToUi(Rect r) => new(r.x, rootHeight - r.y - r.height, r.width, r.height);

    void Node(UiCanvas canvas, Entity e, RectTransform rt, Rect at, Vector2 scale, float alpha)
    {
        rt.drawn = at;
        var cs = e.components;
        for (int i = 0; i < cs.Count; i++)
            if (cs[i] is CanvasGroup g && g.enabled) alpha = (g.ignoreParentGroups ? 1 : alpha) * Math.Clamp(g.alpha, 0, 1);
        if (alpha <= 0) return;
        RectMask2D mask = null;
        for (int i = 0; i < cs.Count; i++)
        {
            var c = cs[i];
            if (c.isDestroyed || !c.enabled) continue;
            if (c is Graphic gr) gr.Draw(canvas, ToUi(at), alpha, this);
            else if (c is RectMask2D m) mask = m;
        }
        if (mask != null)
        {
            var p = mask.padding;
            canvas.PushClip(ToUi(new Rect(at.x + p.X, at.y + p.Y, MathF.Max(0, at.width - p.X - p.Z), MathF.Max(0, at.height - p.Y - p.W))));
        }

        // children: laid out in this rectangle (relative to this pivot), then placed in canvas space
        var local = rt.rect;
        var pivotAt = new Vector2(at.x, at.y) + rt.pivot * new Vector2(at.width, at.height);
        var parentSize = new Vector2(local.width, local.height);
        for (int i = 0; i < e.children.Count; i++)
        {
            var child = e.children[i];
            if (!child.activeSelf || child.transform is not RectTransform crt) continue;
            crt.Layout(local);
            var s = scale * new Vector2(crt.localScale.X, crt.localScale.Y);
            var size = crt.Size(parentSize) * s;
            var p = pivotAt + new Vector2(crt.localPosition.X, crt.localPosition.Y) * scale;
            Node(canvas, child, crt, new Rect(p.X - crt.pivot.X * size.X, p.Y - crt.pivot.Y * size.Y, size.X, size.Y), s, alpha);
        }
        if (mask != null) canvas.PopClip();
    }
}
