using System.Numerics;
using Kettle.Render;

namespace Kettle.GameUI;

/// <summary>
/// A World Space canvas is drawn in the scene by every camera that renders it, as flat see-through quads in its
/// RectTransforms' planes (a bard's face: eyes, pupils, brows and mouth on the head). Its elements are laid out as on
/// screen, but placed with their full transforms (rotation too), and its graphics keep their hierarchy order: the
/// canvas as a whole is sorted far to near with the scene's other see-through quads, by its own position. Images
/// (drawn simple: sliced, tiled and filled ones are stretched whole) and RawImages of a Texture2D are drawn; text,
/// masks and frosted glass aren't yet. A camera draws it when its culling mask has the canvas's layer (Bards' main
/// camera leaves out the Face layer its old remote-player face is on). Allocates nothing.
/// </summary>
public sealed partial class Canvas : IFacesView
{
    void IFacesView.Draw(SceneRenderer renderer, in Matrix4x4 world, Vector3 eye)
    {
        if (renderMode != RenderMode.WorldSpace || entity.transform is not RectTransform rt || !isRootCanvas) return;
        // under a plain Transform: its anchored position is its position (anchors on a point at the parent's origin)
        if (entity.parent?.transform is not RectTransform) rt.Layout(default);
        var at = rt.localToWorldMatrix;
        WorldNode(renderer, entity, rt, at, 1, at.Translation);
    }

    void WorldNode(SceneRenderer renderer, Entity e, RectTransform rt, in Matrix4x4 world, float alpha, Vector3 sortFrom)
    {
        var cs = e.components;
        for (int i = 0; i < cs.Count; i++)
            if (cs[i] is CanvasGroup g && g.enabled && !g.isDestroyed) alpha = (g.ignoreParentGroups ? 1 : alpha) * Math.Clamp(g.alpha, 0, 1);
        if (alpha <= 0) return;
        var r = rt.rect;
        for (int i = 0; i < cs.Count; i++)
            if (cs[i] is Graphic gr && gr.enabled && !gr.isDestroyed) gr.DrawWorld(renderer, r, world, alpha, sortingOrder, sortFrom);
        for (int i = 0; i < e.children.Count; i++)
        {
            var child = e.children[i];
            if (!child.activeSelf || child.transform is not RectTransform crt) continue;
            crt.Layout(r);
            WorldNode(renderer, child, crt, crt.localMatrix * world, alpha, sortFrom);
        }
    }
}

public abstract partial class Graphic
{
    /// <summary>Draws it in a World Space canvas: <paramref name="r"/> is its rectangle in its own space, placed by
    /// <paramref name="world"/>. Nothing by default.</summary>
    internal virtual void DrawWorld(SceneRenderer renderer, Rect r, in Matrix4x4 world, float alpha, int order, Vector3 sortFrom) { }

    /// <summary>Its colour times its state tint, its CanvasRenderer's colour and <paramref name="alpha"/> (clear when culled).</summary>
    internal Color WorldColor(float alpha)
    {
        var t = tint;
        if (renderer is { } cr && !cr.isDestroyed)
        {
            if (cr.cull) return default;
            t = new Color(t.r * cr.color.r, t.g * cr.color.g, t.b * cr.color.b, t.a * cr.color.a * cr.alpha);
        }
        return new Color(color.r * t.r, color.g * t.g, color.b * t.b, color.a * t.a * alpha);
    }

    /// <summary>One quad over <paramref name="r"/> in the plane <paramref name="world"/> places it in.</summary>
    internal static void WorldQuad(SceneRenderer renderer, Rect r, in Matrix4x4 world, Vector2 uvMin, Vector2 uvMax, Color c, Texture2D texture, int order, Vector3 sortFrom)
    {
        if (c.a <= 0 || r.width <= 0 || r.height <= 0) return;
        var centre = Vector3.Transform(new Vector3(r.x + r.width * 0.5f, r.y + r.height * 0.5f, 0), world);
        var right = Vector3.TransformNormal(new Vector3(r.width * 0.5f, 0, 0), world);
        var up = Vector3.TransformNormal(new Vector3(0, r.height * 0.5f, 0), world);
        renderer.DrawQuad(centre, right, up, uvMin, uvMax, c, texture, order, sortFrom);
    }
}

public sealed partial class Image
{
    internal override void DrawWorld(SceneRenderer renderer, Rect r, in Matrix4x4 world, float alpha, int order, Vector3 sortFrom)
    {
        var c = WorldColor(alpha);
        if (c.a <= 0) return;
        var s = overrideSprite;
        if (s?.texture == null) { if (s == null) WorldQuad(renderer, r, world, Vector2.Zero, Vector2.One, c, null, order, sortFrom); return; }
        float tw = s.texture.width, th = s.texture.height;
        var sr = s.rect;
        if (preserveAspect && sr.height > 0 && r.height > 0)
        {
            float aspect = sr.width / sr.height;
            if (r.width / r.height > aspect) { float w = r.height * aspect; r = new Rect(r.x + (r.width - w) * 0.5f, r.y, w, r.height); }
            else { float h = r.width / aspect; r = new Rect(r.x, r.y + (r.height - h) * 0.5f, r.width, h); }
        }
        // the sprite's region, v down (the renderer uploads Unity's bottom-up rows flipped)
        WorldQuad(renderer, r, world, new Vector2(sr.x / tw, 1 - (sr.y + sr.height) / th), new Vector2((sr.x + sr.width) / tw, 1 - sr.y / th), c, s.texture, order, sortFrom);
    }
}

public sealed partial class RawImage
{
    internal override void DrawWorld(SceneRenderer renderer, Rect r, in Matrix4x4 world, float alpha, int order, Vector3 sortFrom)
    {
        var c = WorldColor(alpha);
        if (c.a <= 0) return;
        if (texture is Texture2D t)
            WorldQuad(renderer, r, world, new Vector2(uvRect.x, 1 - uvRect.y - uvRect.height), new Vector2(uvRect.x + uvRect.width, 1 - uvRect.y), c, t, order, sortFrom);
        else if (texture == null) WorldQuad(renderer, r, world, Vector2.Zero, Vector2.One, c, null, order, sortFrom);
    }
}
