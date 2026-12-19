using Kettle;
using Kettle.GameUI;

// Bards' GlassPanel, rewritten for Kettle (a clean rewrite: the original swaps in a URP glass shader and writes the
// pane's size into the mesh's uv1 for it). Makes a UI graphic frosted glass: Kettle's game UI draws it as a glass pane
// (Graphic.frost), the renderer's blurred picture of the world behind with UiStyle.frost's look, tinted by the
// graphic's colour (its alpha: how much the tint covers the world), the whole pane faded with any CanvasGroup.
// `round` makes it a circle (or a pill on a long rect): half its shorter side as its corner radius, not frost's
// cornerRadius. A screen's dark backdrop (GlassUnderlay) is laid over the world behind every pane.
// With UiStyle.frost off the graphic draws as usual.
//
// What changed from the Unity version: no shader or mesh channel (the game UI draws glass itself), and the renderer
// makes the blurred backdrop whenever glass is on screen, so GlassBackdropFeature is dropped. The claim on
// GlassBackdrop is kept: the radial menus read it.
[RequireComponent(typeof(Graphic))]
public class GlassPanel : Behaviour
{
    // Bards' canvases are laid out 1080 tall; frost's refraction is a share of the screen's height
    const float CanvasHeight = 1080f;

    [Tooltip("A circle (half the shorter side as its corner radius), not frost's rectangle.")]
    [Placement] public bool round;

    Graphic graphic;
    bool claimed;

    protected override void OnEnable()
    {
        graphic = GetComponent<Graphic>();
        if (UiStyle.Current.frost.enabled) { GlassBackdrop.Acquire(); claimed = true; }
        Refresh();
    }

    protected override void OnDisable()
    {
        if (claimed) GlassBackdrop.Release();
        claimed = false;
        if (graphic != null) graphic.frost = null;
    }

    // each frame: style edits show at once, and a screen's underlay follows its fade
    protected override void LateUpdate() => Refresh();

    void Refresh()
    {
        if (graphic == null) return;
        var f = UiStyle.Current.frost;
        if (!claimed || !f.enabled) { graphic.frost = null; return; }
        graphic.frost = new UiGlass
        {
            Saturation = f.saturation,
            Brightness = f.brightness,
            Grain = f.grain,
            Refraction = f.refraction * CanvasHeight,
            Opacity = f.opacity,
        };
        var rect = ((RectTransform)transform).rect;
        graphic.frostCorner = round ? Mathf.Max(0.5f, 0.5f * Mathf.Min(rect.width, rect.height)) : f.cornerRadius;
        graphic.frostBendWidth = f.refractionWidth;
        Canvas.frostUnderlay = GlassUnderlay.Combined();
    }

    // Add (once) to a glass graphic.
    public static GlassPanel On(Graphic graphic) =>
        graphic.TryGetComponent<GlassPanel>(out var panel) ? panel : graphic.entity.AddComponent<GlassPanel>();

    // Add (once) to a round glass graphic: a circle of glass.
    public static GlassPanel Round(Graphic graphic)
    {
        var panel = On(graphic);
        panel.round = true;
        return panel;
    }
}
