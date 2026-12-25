using System.Numerics;

namespace Kettle.GameUI;

public enum RenderMode { ScreenSpaceOverlay, ScreenSpaceCamera, WorldSpace }

[Flags]
public enum AdditionalCanvasShaderChannels { None = 0, TexCoord1 = 1, TexCoord2 = 2, TexCoord3 = 4, Normal = 8, Tangent = 16 }

/// <summary>
/// The root of a UI drawn over the screen (Unity's Canvas). Its RectTransform is the screen in canvas units (the
/// screen's pixels over <see cref="scaleFactor"/>); the elements under it draw in order, later siblings on top, over
/// the game UI declared in code. Root canvases draw by <see cref="sortingOrder"/>. Screen Space Camera draws as an
/// overlay too. World Space draws in the scene (CanvasWorld.cs).
/// </summary>
[RequireComponent(typeof(RectTransform))]
public sealed partial class Canvas : Behaviour
{
    public RenderMode renderMode = RenderMode.ScreenSpaceOverlay;
    public int sortingOrder;
    public bool overrideSorting;
    public bool pixelPerfect;
    public float planeDistance = 100;
    public float referencePixelsPerUnit = 100;
    public AdditionalCanvasShaderChannels additionalShaderChannels;
    /// <summary>Canvas units to screen pixels (a CanvasScaler sets it each frame).</summary>
    public float scaleFactor { get; set; } = 1;
    public Kettle.Render.Camera worldCamera { get; set; }

    public bool isRootCanvas => entity.parent == null || entity.parent.GetComponentInParent<Canvas>() == null;
    public Canvas rootCanvas { get { var c = this; for (var e = entity.parent; e != null; e = e.parent) { var p = e.GetComponent<Canvas>(); if (p != null) c = p; } return c; } }

    internal static readonly List<Canvas> live = new();

    /// <summary>Kettle's own (not Unity's): a see-through layer between the scene and every frosted graphic (a screen's
    /// dark backdrop), linear colour and alpha; see <see cref="UiCanvas.GlassUnderlay"/>.</summary>
    public static Vector4 frostUnderlay;

    protected override void Awake()
    {
        if (entity.transform is not RectTransform) entity.AddComponent<RectTransform>();
    }
    protected override void OnEnable() { if (!live.Contains(this)) live.Add(this); }
    protected override void OnDisable() => live.Remove(this);
    protected override void OnDestroy() => live.Remove(this);

    public static void ForceUpdateCanvases() { }

    public delegate void WillRenderCanvases();
    /// <summary>Raised each frame just before the canvases are laid out and drawn (after every LateUpdate).</summary>
    public static event WillRenderCanvases willRenderCanvases;
    static Canvas() => ScriptHandlers.Owner(a => willRenderCanvases = ScriptHandlers.Without(willRenderCanvases, a));
    internal static void RaiseWillRender()
    {
        // one script's handler that throws stops itself, not the UI's drawing (this allocates nothing)
        foreach (var h in Delegate.EnumerateInvocationList(willRenderCanvases))
            try { h(); }
            catch (Exception e) { Runtime.CallbackThrew(h.Target, "Canvas.willRenderCanvases", e); }
    }
}

/// <summary>
/// Clips what's under it to its graphic's shape (Unity's Mask, which uses a stencil): its rectangle, or the round shape in
/// it (a circle, or a pill when it is not square) when the graphic is an Image whose sprite is clear at its corners and solid in the middle (a disc). The graphic
/// itself is drawn only with <see cref="showMaskGraphic"/>.
/// </summary>
[RequireComponent(typeof(RectTransform))]
public sealed class Mask : Behaviour
{
    public bool showMaskGraphic = true;
    public Graphic graphic => GetComponent<Graphic>();
    public RectTransform rectTransform => transform as RectTransform;
    public bool MaskEnabled() => isActiveAndEnabled && graphic != null;

    static readonly Dictionary<Sprite, bool> round = new();

    /// <summary>Whether a sprite is a disc: clear at its four corners, solid in the middle.</summary>
    internal static bool Round(Sprite s)
    {
        if (s?.texture == null) return false;
        if (round.TryGetValue(s, out bool known)) return known;
        var t = s.texture;
        var r = s.rect;
        float A(float u, float v) => t.GetPixel((int)Math.Clamp(r.x + u * (r.width - 1), 0, t.width - 1), (int)Math.Clamp(r.y + v * (r.height - 1), 0, t.height - 1)).a;
        bool disc = A(0.5f, 0.5f) > 0.5f && A(0, 0) < 0.1f && A(1, 0) < 0.1f && A(0, 1) < 0.1f && A(1, 1) < 0.1f;
        round[s] = disc;
        return disc;
    }
}

/// <summary>Screen points and UI rectangles (Unity's RectTransformUtility), by where the canvases were last drawn.
/// Screen points are in pixels from the bottom left; the camera is ignored (overlay canvases).</summary>
public static class RectTransformUtility
{
    static float ScaleOf(RectTransform rt) => rt.GetComponentInParent<Canvas>()?.rootCanvas.scaleFactor is > 0 and var k ? k : 1;

    public static bool RectangleContainsScreenPoint(RectTransform rect, Vector2 screenPoint) => RectangleContainsScreenPoint(rect, screenPoint, null);
    public static bool RectangleContainsScreenPoint(RectTransform rect, Vector2 screenPoint, Kettle.Render.Camera cam)
    {
        if (rect == null) return false;
        var p = screenPoint / ScaleOf(rect);
        var r = rect.drawn;
        return p.X >= r.x && p.X <= r.x + r.width && p.Y >= r.y && p.Y <= r.y + r.height;
    }

    /// <summary>A screen point in the rectangle's own space (the pivot at 0, 0); false if the rectangle has no size.</summary>
    public static bool ScreenPointToLocalPointInRectangle(RectTransform rect, Vector2 screenPoint, Kettle.Render.Camera cam, out Vector2 localPoint)
    {
        localPoint = Vector2.Zero;
        if (rect == null) return false;
        var p = screenPoint / ScaleOf(rect);
        var drawn = rect.drawn;
        var own = rect.rect;
        if (drawn.width <= 0 || drawn.height <= 0 || own.width <= 0 || own.height <= 0)
        {
            // not drawn yet: as if unscaled, where its layout puts it
            localPoint = p - new Vector2(drawn.x, drawn.y) - rect.pivot * new Vector2(own.width, own.height);
            return true;
        }
        var pivot = new Vector2(drawn.x, drawn.y) + rect.pivot * new Vector2(drawn.width, drawn.height);
        localPoint = (p - pivot) * new Vector2(own.width / drawn.width, own.height / drawn.height);
        return true;
    }

    /// <summary>A screen point in canvas space (z 0).</summary>
    public static bool ScreenPointToWorldPointInRectangle(RectTransform rect, Vector2 screenPoint, Kettle.Render.Camera cam, out Vector3 worldPoint)
    {
        worldPoint = rect == null ? Vector3.Zero : new Vector3(screenPoint / ScaleOf(rect), 0);
        return rect != null;
    }

    /// <summary>A point in canvas space to screen pixels.</summary>
    public static Vector2 WorldToScreenPoint(Kettle.Render.Camera cam, Vector3 worldPoint) =>
        cam != null ? new Vector2(cam.WorldToScreenPoint(worldPoint).X, cam.WorldToScreenPoint(worldPoint).Y) : new Vector2(worldPoint.X, worldPoint.Y);

    public static Rect PixelAdjustRect(RectTransform rectTransform, Canvas canvas) => rectTransform?.rect ?? default;
}

/// <summary>Sets its canvas's scale from the screen (Unity's CanvasScaler).</summary>
[RequireComponent(typeof(Canvas))]
public sealed class CanvasScaler : Behaviour
{
    public enum ScaleMode { ConstantPixelSize, ScaleWithScreenSize, ConstantPhysicalSize }
    public enum ScreenMatchMode { MatchWidthOrHeight, Expand, Shrink }
    public enum Unit { Centimeters, Millimeters, Inches, Points, Picas }

    public ScaleMode uiScaleMode = ScaleMode.ConstantPixelSize;
    public float scaleFactor = 1;
    public Vector2 referenceResolution = new(800, 600);
    public ScreenMatchMode screenMatchMode = ScreenMatchMode.MatchWidthOrHeight;
    /// <summary>0: match the width, 1: the height, between: a blend (in log space, as Unity does).</summary>
    public float matchWidthOrHeight;
    public float referencePixelsPerUnit = 100;
    public float dynamicPixelsPerUnit = 1;
    public Unit physicalUnit = Unit.Points;
    public float fallbackScreenDPI = 96, defaultSpriteDPI = 96;

    /// <summary>The scale for a screen of this many pixels.</summary>
    public float ScaleFor(Vector2 screen)
    {
        switch (uiScaleMode)
        {
            case ScaleMode.ScaleWithScreenSize:
                if (referenceResolution.X <= 0 || referenceResolution.Y <= 0) return 1;
                float w = screen.X / referenceResolution.X, h = screen.Y / referenceResolution.Y;
                return screenMatchMode switch
                {
                    ScreenMatchMode.Expand => MathF.Min(w, h),
                    ScreenMatchMode.Shrink => MathF.Max(w, h),
                    _ => MathF.Pow(2, float.Lerp(MathF.Log2(w), MathF.Log2(h), Math.Clamp(matchWidthOrHeight, 0, 1))),
                };
            case ScaleMode.ConstantPhysicalSize:
                return fallbackScreenDPI / 72f;   // points; Kettle doesn't know the screen's DPI yet
            default:
                return scaleFactor > 0 ? scaleFactor : 1;
        }
    }
}

/// <summary>Fades everything under it (Unity's CanvasGroup). <see cref="interactable"/> and
/// <see cref="blocksRaycasts"/> are kept for when the UI takes input.</summary>
public sealed class CanvasGroup : Behaviour
{
    public float alpha = 1;
    public bool interactable = true;
    public bool blocksRaycasts = true;
    public bool ignoreParentGroups;
}

/// <summary>Clips what's under it to its rectangle (Unity's RectMask2D).</summary>
[RequireComponent(typeof(RectTransform))]
public sealed class RectMask2D : Behaviour
{
    public Vector4 padding;
}

/// <summary>Unity's pointer input for a canvas. Kept for code that adds it; Unity's UI takes no input here yet.</summary>
[RequireComponent(typeof(Canvas))]
public sealed class GraphicRaycaster : Behaviour
{
    public bool ignoreReversedGraphics = true;
}
