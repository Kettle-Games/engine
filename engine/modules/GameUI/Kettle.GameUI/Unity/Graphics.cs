using System.Numerics;

namespace Kettle.GameUI;

/// <summary>Something a canvas draws in its RectTransform's rectangle (Unity's Graphic).</summary>
[RequireComponent(typeof(RectTransform))]
public abstract partial class Graphic : Behaviour
{
    public Color color = Color.white;
    /// <summary>Kept for when Unity's UI takes pointer input.</summary>
    public bool raycastTarget = true;
    public Kettle.Render.Material material { get; set; }
    public RectTransform rectTransform => transform as RectTransform;
    /// <summary>The nearest canvas above it (itself included), or null.</summary>
    public Canvas canvas => GetComponentInParent<Canvas>();
    /// <summary>Its object's CanvasRenderer, if it has one (converted scenes don't keep them).</summary>
    public CanvasRenderer canvasRenderer => renderer ??= GetComponent<CanvasRenderer>();
    internal CanvasRenderer renderer;
    /// <summary>The texture it draws with (null: none, white).</summary>
    public virtual Texture mainTexture => null;
    public int depth => -1;

    public void SetAllDirty() => dirtyAt++;
    /// <summary>Its mesh is built again before it is next drawn (a <see cref="MaskableGraphic"/>'s).</summary>
    public void SetVerticesDirty() => dirtyAt++;
    internal long dirtyAt;
    public void SetMaterialDirty() { }
    public virtual void SetNativeSize() { }

    /// <summary>Kettle's own (not Unity's): draw it as frosted glass, the scene behind it blurred and adjusted by these,
    /// with its <see cref="color"/> as the tint (its alpha: how much the tint covers the scene), instead of its sprite
    /// or texture. Null: drawn as usual. An <see cref="Image"/> or <see cref="RawImage"/> honours it.</summary>
    public UiGlass? frost;
    /// <summary>The frosted pane's corner radius and how far in from its edge the refraction reaches (canvas units).</summary>
    public float frostCorner, frostBendWidth;

    /// <summary>Draws it as frosted glass when <see cref="frost"/> is set; false otherwise.</summary>
    internal bool DrawFrost(UiCanvas canvas, UiRect r, float alpha)
    {
        if (frost is not { } g) return false;
        // the tint keeps the colour's own alpha; what fades the whole pane (a group, a selectable) fades its opacity
        var rgb = Ui(new Color(color.r, color.g, color.b, 1), 1);
        float fade = Ui(Color.white, alpha).Alpha;
        if (fade <= 0) return true;
        g.Tint = new UiColor(rgb.R, rgb.G, rgb.Bl, (byte)Math.Clamp(color.a * 255f + 0.5f, 0, 255));
        g.Opacity = (g.Opacity > 0 ? g.Opacity : 1) * fade;
        canvas.Glass(r, new UiCorners(frostCorner), g, 0, default, frostBendWidth);
        return true;
    }

    internal abstract void Draw(UiCanvas canvas, UiRect r, float alpha, CanvasDrawer drawer);

    /// <summary>A Selectable's state tint (Unity's CanvasRenderer colour), multiplied over <see cref="color"/>.</summary>
    internal Color tint = Color.white;
    internal UiColor Ui(Color c, float alpha)
    {
        var t = tint;
        if (renderer is { } cr && !cr.isDestroyed)
        {
            if (cr.cull) return default;
            t = new Color(t.r * cr.color.r, t.g * cr.color.g, t.b * cr.color.b, t.a * cr.color.a * cr.alpha);
        }
        return UiColor.Rgba(c.r * t.r, c.g * t.g, c.b * t.b, c.a * t.a * alpha);
    }
    /// <summary>Unity's CrossFadeColor, applied at once.</summary>
    public void CrossFadeColor(Color targetColor, float duration, bool ignoreTimeScale, bool useAlpha) => tint = useAlpha ? targetColor : new Color(targetColor.r, targetColor.g, targetColor.b, tint.a);
    public void CrossFadeAlpha(float alpha, float duration, bool ignoreTimeScale) => tint = new Color(tint.r, tint.g, tint.b, alpha);
}

/// <summary>A sprite, or a plain colour without one (Unity's Image): simple, nine-sliced from the sprite's border,
/// filled along an axis, or tiled (drawn as simple).</summary>
public sealed partial class Image : Graphic
{
    public enum Type { Simple, Sliced, Tiled, Filled }
    public enum FillMethod { Horizontal, Vertical, Radial90, Radial180, Radial360 }
    public enum OriginHorizontal { Left, Right }
    public enum OriginVertical { Bottom, Top }
    public enum Origin90 { BottomLeft, TopLeft, TopRight, BottomRight }
    public enum Origin180 { Bottom, Left, Top, Right }
    public enum Origin360 { Bottom, Right, Top, Left }

    [SerializeField] Sprite m_Sprite;
    public Sprite sprite { get => m_Sprite; set => m_Sprite = value; }
    public Sprite overrideSprite { get => over ?? sprite; set => over = value; }
    Sprite over;
    public Type type = Type.Simple;
    public FillMethod fillMethod = FillMethod.Radial360;
    public float fillAmount = 1;
    public int fillOrigin;
    public bool fillClockwise = true;
    public bool fillCenter = true;
    public bool preserveAspect;
    public float pixelsPerUnitMultiplier = 1;
    public override Texture mainTexture => overrideSprite?.texture;

    public override void SetNativeSize()
    {
        var s = overrideSprite;
        if (s != null && rectTransform is { } rt) rt.sizeDelta = new Vector2(s.rect.width, s.rect.height);
    }

    internal override void Draw(UiCanvas canvas, UiRect r, float alpha, CanvasDrawer drawer)
    {
        if (DrawFrost(canvas, r, alpha)) return;
        var tint = Ui(color, alpha);
        if (!tint.IsVisible) return;
        var s = overrideSprite;
        var tex = s?.texture != null ? drawer.Texture(s.texture) : null;
        if (tex == null)
        {
            if (s == null)   // no sprite: the colour alone, as in Unity
            {
                if (drawer.Spin != 0) Turned(canvas, null, r, tint, Vector4.Zero, drawer);
                else canvas.Rect(r, tint);
            }
            return;
        }
        float tw = s.texture.width, th = s.texture.height;
        var sr = s.rect;
        // Unity's rows go up from the bottom; the GPU's go down (the texture was uploaded flipped)
        float u0 = sr.x / tw, u1 = (sr.x + sr.width) / tw, v0 = 1 - (sr.y + sr.height) / th, v1 = 1 - sr.y / th;

        if (preserveAspect && type is Type.Simple or Type.Filled && sr.height > 0 && r.H > 0)
        {
            float aspect = sr.width / sr.height;
            if (r.W / r.H > aspect) { float w = r.H * aspect; r = new UiRect(r.X + (r.W - w) * 0.5f, r.Y, w, r.H); }
            else { float h = r.W / aspect; r = new UiRect(r.X, r.Y + (r.H - h) * 0.5f, r.W, h); }
        }

        if (type == Type.Sliced && s.border != Vector4.Zero)
        {
            // the border in canvas units: sprite pixels over the sprite's pixels per unit against the canvas's
            float k = (s.pixelsPerUnit / drawer.ReferencePixelsPerUnit) * (pixelsPerUnitMultiplier > 0 ? pixelsPerUnitMultiplier : 1);
            float l = s.border.X / k, b = s.border.Y / k, rt = s.border.Z / k, t = s.border.W / k;
            float fx = l + rt > r.W ? r.W / (l + rt) : 1, fy = t + b > r.H ? r.H / (t + b) : 1;   // too small: shrink the corners
            l *= fx; rt *= fx; t *= fy; b *= fy;
            float bu0 = u0 + s.border.X / tw, bu1 = u1 - s.border.Z / tw, bv0 = v0 + s.border.W / th, bv1 = v1 - s.border.Y / th;
            Span<float> xs = [r.X, r.X + l, r.Right - rt, r.Right];
            Span<float> ys = [r.Y, r.Y + t, r.Bottom - b, r.Bottom];
            Span<float> us = [u0, bu0, bu1, u1];
            Span<float> vs = [v0, bv0, bv1, v1];
            for (int j = 0; j < 3; j++)
                for (int i = 0; i < 3; i++)
                {
                    if (i == 1 && j == 1 && !fillCenter) continue;
                    float w = xs[i + 1] - xs[i], h = ys[j + 1] - ys[j];
                    if (w <= 0 || h <= 0) continue;
                    canvas.Image(tex, new UiRect(xs[i], ys[j], w, h), tint, default, new Vector4(us[i], vs[j], us[i + 1], vs[j + 1]));
                }
            return;
        }

        if (type == Type.Filled && fillAmount < 1)
        {
            float f = Math.Clamp(fillAmount, 0, 1);
            if (f <= 0) return;
            if (fillMethod == FillMethod.Horizontal)
            {
                float w = r.W * f, du = (u1 - u0) * f;
                if (fillOrigin == (int)OriginHorizontal.Right) { r = new UiRect(r.Right - w, r.Y, w, r.H); u0 = u1 - du; }
                else { r = new UiRect(r.X, r.Y, w, r.H); u1 = u0 + du; }
            }
            else if (fillMethod == FillMethod.Vertical)
            {
                float h = r.H * f, dv = (v1 - v0) * f;
                if (fillOrigin == (int)OriginVertical.Top) { r = new UiRect(r.X, r.Y, r.W, h); v1 = v0 + dv; }
                else { r = new UiRect(r.X, r.Bottom - h, r.W, h); v0 = v1 - dv; }
            }
            // radial fills are drawn whole (see QUESTIONS.md)
        }
        if (drawer.Spin != 0) Turned(canvas, tex, r, tint, new Vector4(u0, v0, u1, v1), drawer);
        else canvas.Image(tex, r, tint, default, new Vector4(u0, v0, u1, v1));
    }

    /// <summary>A turned image (Bards' diamonds are squares on their corners) as a parallelogram: its top-left, top-right
    /// and bottom-left corners turned about the pivot. (A sliced one is drawn unturned: Bards turns none.)</summary>
    static void Turned(UiCanvas canvas, GpuTexture tex, UiRect r, UiColor tint, Vector4 uv, CanvasDrawer drawer)
    {
        var mode = tex != null && tex.Format == GpuFormat.Rgba8 ? UiMeshMode.TextureDecodeSrgb : UiMeshMode.Texture;
        canvas.MeshParallelogram(tex,
            new UiVertex(drawer.Spun(r.X, r.Y), new Vector2(uv.X, uv.Y), tint),
            new UiVertex(drawer.Spun(r.Right, r.Y), new Vector2(uv.Z, uv.Y), tint),
            new UiVertex(drawer.Spun(r.X, r.Bottom), new Vector2(uv.X, uv.W), tint), mode);
    }
}

/// <summary>A texture drawn whole or by a UV rectangle (Unity's RawImage).</summary>
public sealed partial class RawImage : Graphic
{
    [SerializeField] Texture m_Texture;
    public Texture texture { get => m_Texture; set => m_Texture = value; }
    public Rect uvRect = new(0, 0, 1, 1);
    public override Texture mainTexture => texture;

    internal override void Draw(UiCanvas canvas, UiRect r, float alpha, CanvasDrawer drawer)
    {
        if (DrawFrost(canvas, r, alpha)) return;
        var tint = Ui(color, alpha);
        if (!tint.IsVisible) return;
        // a render texture is its camera's last picture (rows top to bottom, as an uploaded Texture2D's)
        var tex = texture switch { Texture2D t2 => drawer.Texture(t2), Kettle.Render.RenderTexture rt => rt.gpuTexture, _ => null };
        if (tex == null) { canvas.Rect(r, tint); return; }
        canvas.Image(tex, r, tint, default, new Vector4(uvRect.x, 1 - uvRect.y - uvRect.height, uvRect.x + uvRect.width, 1 - uvRect.y));
    }
}

/// <summary>Unity's CanvasRenderer: a colour and alpha multiplied over its object's graphics, and <see cref="cull"/> to
/// hide them. Optional here (the canvas draws graphics without one).</summary>
public sealed class CanvasRenderer : Behaviour
{
    internal Color color = Color.white;
    internal float alpha = 1;
    public bool cull { get; set; }
    public bool cullTransparentMesh { get; set; }
    public bool hasMoved => false;
    public int absoluteDepth => -1;

    protected override void Awake()
    {
        foreach (var c in entity.components) if (c is Graphic g) g.renderer = this;
    }

    public void SetColor(Color value) => color = value;
    public Color GetColor() => color;
    public void SetAlpha(float value) => alpha = value;
    public float GetAlpha() => alpha;
    /// <summary>Its alpha times every CanvasGroup's above it (up to one that ignores its parents).</summary>
    public float GetInheritedAlpha()
    {
        float a = alpha;
        for (var e = entity; e != null; e = e.parent)
            foreach (var c in e.components)
                if (c is CanvasGroup g && g.enabled)
                {
                    a *= Math.Clamp(g.alpha, 0, 1);
                    if (g.ignoreParentGroups) return a;
                }
        return a;
    }
    public void Clear() { }
}
