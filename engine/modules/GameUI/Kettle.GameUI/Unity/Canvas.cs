using System.Numerics;

namespace Kettle.GameUI;

public enum RenderMode { ScreenSpaceOverlay, ScreenSpaceCamera, WorldSpace }

[Flags]
public enum AdditionalCanvasShaderChannels { None = 0, TexCoord1 = 1, TexCoord2 = 2, TexCoord3 = 4, Normal = 8, Tangent = 16 }

/// <summary>
/// The root of a UI drawn over the screen (Unity's Canvas). Its RectTransform is the screen in canvas units (the
/// screen's pixels over <see cref="scaleFactor"/>); the elements under it draw in order, later siblings on top, over
/// the game UI declared in code. Root canvases draw by <see cref="sortingOrder"/>. Screen Space Camera draws as an
/// overlay too; World Space isn't drawn yet.
/// </summary>
public sealed class Canvas : Behaviour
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

    internal static readonly List<Canvas> enabled = new();

    protected override void Awake()
    {
        if (entity.transform is not RectTransform) entity.AddComponent<RectTransform>();
    }
    protected override void OnEnable() { if (!enabled.Contains(this)) enabled.Add(this); }
    protected override void OnDisable() => enabled.Remove(this);
    protected override void OnDestroy() => enabled.Remove(this);

    public static void ForceUpdateCanvases() { }
}

/// <summary>Sets its canvas's scale from the screen (Unity's CanvasScaler).</summary>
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
public sealed class RectMask2D : Behaviour
{
    public Vector4 padding;
}

/// <summary>Unity's pointer input for a canvas. Kept for code that adds it; Unity's UI takes no input here yet.</summary>
public sealed class GraphicRaycaster : Behaviour
{
    public bool ignoreReversedGraphics = true;
}
