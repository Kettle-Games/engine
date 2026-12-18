using System;
using System.Collections.Generic;
using UnityEngine;
using UnityEngine.UI;

namespace Kettle.Compat
{
    /// <summary>
    /// What a uGUI Mask's graphic covers, when a shape clip can stand for its stencil: a rectangle (no sprite, or an
    /// opaque one) or a circle (a disc sprite on a square rect, like Bards' map circle). Sprites are classified once, by
    /// sampling their alpha against both shapes away from the edge's anti-aliasing. Anything else is Unknown, and the
    /// mask keeps the stencil path.
    /// </summary>
    public static class UIMaskShapes
    {
        static readonly Dictionary<(Texture2D, Rect), UIMaskShape> spriteShapes = new Dictionary<(Texture2D, Rect), UIMaskShape>();

        public static UIMaskShape Of(Graphic g, in Matrix4x4 m, float alpha)
        {
            // the stencil is written where the graphic's alpha clears ~0: a see-through mask graphic cuts everything
            if (alpha <= 0.002f) return UIMaskShape.Unknown;
            // rotated or skewed in the canvas: not an axis-aligned shape any more
            if (Mathf.Abs(m.m01) > 1e-4f || Mathf.Abs(m.m10) > 1e-4f) return UIMaskShape.Unknown;
            switch (g)
            {
                case Image img:
                {
                    var sprite = img.overrideSprite;
                    if (sprite == null) return img.color.a > 0.002f ? UIMaskShape.Rect : UIMaskShape.Unknown;
                    if (img.type == Image.Type.Filled && img.fillAmount < 1f) return UIMaskShape.Unknown;
                    var shape = SpriteShape(sprite);
                    if (shape == UIMaskShape.Circle)
                    {
                        var r = img.rectTransform.rect;
                        if (img.type != Image.Type.Simple || Mathf.Abs(r.width - r.height) > 0.01f * Mathf.Max(1f, r.width)) return UIMaskShape.Unknown;
                    }
                    return shape;
                }
                case RawImage raw:
                    return raw.texture == null ? UIMaskShape.Rect : UIMaskShape.Unknown;
            }
            return UIMaskShape.Unknown;
        }

        static UIMaskShape SpriteShape(Sprite s)
        {
            var tex = s.texture;
            if (tex == null) return UIMaskShape.Rect;
            var key = (tex, s.textureRect);
            if (spriteShapes.TryGetValue(key, out var shape)) return shape;
            try { shape = Classify(tex, s.textureRect); }
            catch (Exception e) { Log.Warn($"UI: mask sprite '{s.name}' unreadable ({e.Message}): stencil"); shape = UIMaskShape.Unknown; }
            spriteShapes[key] = shape;
            return shape;
        }

        /// <summary>Samples alpha on a 24×24 grid of the sprite's rect: all opaque = a rectangle; opaque inside 0.9 of the
        /// inscribed circle's radius and clear outside 1.1 of it = a circle.</summary>
        static UIMaskShape Classify(Texture2D tex, Rect r)
        {
            const int N = 24;
            bool rect = true, circle = r.width > 4 && r.height > 4;
            for (int j = 0; j < N; j++)
                for (int i = 0; i < N; i++)
                {
                    float u = (i + 0.5f) / N, v = (j + 0.5f) / N;
                    int x = Mathf.Clamp((int)(r.x + u * r.width), 0, tex.width - 1), y = Mathf.Clamp((int)(r.y + v * r.height), 0, tex.height - 1);
                    float a = tex.GetPixel(x, y).a;
                    if (a < 0.75f) rect = false;
                    float d = Mathf.Sqrt((u - 0.5f) * (u - 0.5f) + (v - 0.5f) * (v - 0.5f)) * 2f;   // 1 = the inscribed circle
                    if (d < 0.9f && a < 0.75f) circle = false;
                    if (d > 1.1f && a > 0.25f) circle = false;
                }
            return rect ? UIMaskShape.Rect : circle ? UIMaskShape.Circle : UIMaskShape.Unknown;
        }
    }
}
