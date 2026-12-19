using System.Numerics;

namespace Kettle.Render;

/// <summary>Unity's SpriteDrawMode. Sliced and Tiled draw the sprite stretched to <see cref="SpriteRenderer.size"/>
/// (its borders aren't kept yet).</summary>
public enum SpriteDrawMode { Simple, Sliced, Tiled }

/// <summary>
/// A sprite drawn in the world (Unity's SpriteRenderer): a flat picture in its object's XY plane, sized by the
/// sprite's pixels per unit, tinted by <see cref="color"/>, unlit and see-through, sorted with particles by
/// <see cref="Renderer.sortingOrder"/> and then far to near. The sprite is live only (made by scripts).
/// </summary>
public sealed class SpriteRenderer : Renderer, IFacesView
{
    [NonSerialized] public Sprite sprite;
    public Color color = Color.white;
    public bool flipX, flipY;
    public SpriteDrawMode drawMode = SpriteDrawMode.Simple;
    /// <summary>The drawn size in units, for Sliced and Tiled.</summary>
    public Vector2 size = Vector2.One;

    internal override bool CastsShadows { get; set; }

    private protected override Bounds OwnBounds
    {
        get
        {
            if (sprite == null) return default;
            var b = sprite.bounds;
            return drawMode == SpriteDrawMode.Simple ? b : new Bounds(b.center, new Vector3(size, 0));
        }
    }

    void IFacesView.Draw(SceneRenderer renderer, in Matrix4x4 world, Vector3 eye)
    {
        var s = sprite;
        if (s == null || s.texture == null) return;
        var b = localBounds;
        var centre = Vector3.Transform(b.center, world);
        var right = Vector3.TransformNormal(new Vector3(b.extents.X, 0, 0), world);
        var up = Vector3.TransformNormal(new Vector3(0, b.extents.Y, 0), world);
        // the sprite's rectangle in the texture: u right, v down (the renderer flips Unity's bottom-up rows)
        float tw = s.texture.width, th = s.texture.height;
        var r = s.rect;
        var uvMin = new Vector2(r.x / tw, 1 - (r.y + r.height) / th);
        var uvMax = new Vector2((r.x + r.width) / tw, 1 - r.y / th);
        if (flipX) (uvMin.X, uvMax.X) = (uvMax.X, uvMin.X);
        if (flipY) (uvMin.Y, uvMax.Y) = (uvMax.Y, uvMin.Y);
        var tint = color;
        if (HasInputs)
        {
            Color c = Color.white, e = Color.black; float m = 0, ro = 0;
            Inputs(0, ref c, ref e, ref m, ref ro);
            tint = new Color(tint.r * c.r, tint.g * c.g, tint.b * c.b, tint.a * c.a);
        }
        renderer.DrawQuad(centre, right, up, uvMin, uvMax, tint, s.texture, sortingOrder);
    }
}
