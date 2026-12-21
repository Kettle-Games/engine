using System.Numerics;
using Kettle.UI;

namespace Kettle.Shells;

/// <summary>The shell's icons, one per file in <c>Icons/</c> (docs/editor-look/icons): <c>camera-speed.svg</c> is
/// <see cref="CameraSpeed"/>.</summary>
public enum Icon
{
    None,
    Add, Build, Camera, CameraSpeed, Check, ChevronDown, ChevronLeft, ChevronRight, ChevronUp, Clone, Close,
    Colliders, Console, CursorRemote, EditorView, Effect, Empty, Erode, Error, Eye, FieldOfView, Flatten, Folder,
    GameView, Gizmos, Grab, Grass, Help, History, Import, Info, Kettle, Keyboard, Library, Light, LiveEdit, Lower,
    Material, Move, Mow, Music, Navmesh, Object, Paint, PanelLeft, PanelRight, Pause, PickHeight, Plane, Play,
    Profile, Quit, Raise, Relax, Remove, Rotate, Roughen, Scale, Scatter, Scene, Script, Search, Select, SetHeight,
    Settings, Sharpen, Sky, Smooth, Snap, Sound, SpaceLocalWorld, Sphere, Step, Stop, Sun, SwitchProject, Terrace,
    Terrain, Theme, ViewGrid, ViewList, Warning, Water, Wireframe,
}

/// <summary>Draws icons from the UI font's atlas, where <see cref="Sprites"/> baked them (EditorSpec §5): each a
/// tinted quad, so colour is free and drawing allocates nothing.</summary>
public static class Icons
{
    /// <summary>The sizes (points) the icons are baked at; a size between draws the nearest.</summary>
    public static readonly float[] Sizes = { 9, 10, 11, 12, 13, 14, 15, 16, 17, 18, 19, 20, 24 };

    /// <summary>The file name an icon comes from: <c>CameraSpeed</c> → <c>camera-speed</c>.</summary>
    public static string FileName(Icon icon)
    {
        var s = icon.ToString();
        var b = new System.Text.StringBuilder(s.Length + 4);
        for (int i = 0; i < s.Length; i++)
        {
            if (char.IsUpper(s[i]) && i > 0) b.Append('-');
            b.Append(char.ToLowerInvariant(s[i]));
        }
        return b.ToString();
    }

    /// <summary>The stroke rule: clamp(1.3 × 24 / size, 1.8, 2.6), as a multiple of the files' 1.8.</summary>
    public static float StrokeScale(float points) => Math.Clamp(1.3f * 24 / points, 1.8f, 2.6f) / UiVectorImage.BaseStroke;

    static UiVectorImage[] images;
    static UiSpriteSet sprites;

    /// <summary>Every icon read from its SVG, in enum order (index = icon - 1). Read once.</summary>
    public static UiVectorImage[] Images => images ??= Load();

    /// <summary>What <see cref="Theme.BakeFont"/> hands the font to bake.</summary>
    public static UiSpriteSet Sprites => sprites ??= new UiSpriteSet(Images, Sizes, StrokeScale);

    static UiVectorImage[] Load()
    {
        var all = Enum.GetValues<Icon>();
        var list = new UiVectorImage[all.Length - 1];
        var asm = typeof(Icons).Assembly;
        for (int i = 1; i < all.Length; i++)
        {
            string name = FileName(all[i]);
            using var s = asm.GetManifestResourceStream("Kettle.Shells.Icons." + name + ".svg")
                          ?? throw new InvalidDataException("no icon file " + name + ".svg");
            using var r = new StreamReader(s);
            list[i - 1] = UiVectorImage.Parse(name, r.ReadToEnd());
        }
        return list;
    }

    /// <summary>Draws <paramref name="icon"/> centred on <paramref name="at"/>, about <paramref name="size"/> points
    /// across (the nearest baked size), tinted <paramref name="color"/>. An icon with a white edge (the remote cursor)
    /// gets it drawn over.</summary>
    public static void Draw(UiCanvas c, Icon icon, Vector2 at, float size, Color color)
    {
        if (icon == Icon.None) return;
        int i = (int)icon - 1;
        if (c.Sprite(i, 0, at, size, color)) c.Sprite(i, 1, at, size, new Color(1, 1, 1, color.a));
    }
}
