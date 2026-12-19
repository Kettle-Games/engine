using System.Numerics;

namespace Kettle.GameUI;

/// <summary>Where content sits in its box (Unity's TextAnchor).</summary>
public enum TextAnchor { UpperLeft, UpperCenter, UpperRight, MiddleLeft, MiddleCenter, MiddleRight, LowerLeft, LowerCenter, LowerRight }

/// <summary>Space inside a layout group's edges (Unity's RectOffset).</summary>
public sealed class RectOffset
{
    public int left, right, top, bottom;
    public RectOffset() { }
    public RectOffset(int left, int right, int top, int bottom) { this.left = left; this.right = right; this.top = top; this.bottom = bottom; }
    public int horizontal => left + right;
    public int vertical => top + bottom;
}

/// <summary>Overrides the sizes a layout group gives its object (Unity's LayoutElement); −1 leaves one to the content.</summary>
public sealed class LayoutElement : Behaviour
{
    public bool ignoreLayout;
    public float minWidth = -1, minHeight = -1, preferredWidth = -1, preferredHeight = -1, flexibleWidth = -1, flexibleHeight = -1;
    public int layoutPriority = 1;
}

/// <summary>Sets its object's size to its content's (Unity's ContentSizeFitter).</summary>
public sealed class ContentSizeFitter : Behaviour
{
    public enum FitMode { Unconstrained, MinSize, PreferredSize }
    public FitMode horizontalFit, verticalFit;
    public void SetLayoutHorizontal() { }
    public void SetLayoutVertical() { }
}

/// <summary>Unity's LayoutRebuilder: layouts are worked out each frame as the canvas draws, so these do nothing.</summary>
public static class LayoutRebuilder
{
    public static void ForceRebuildLayoutImmediate(RectTransform layoutRoot) { }
    public static void MarkLayoutForRebuild(RectTransform rect) { }
}

/// <summary>Places its children (Unity's LayoutGroup): the canvas calls it before laying them out, and it drives
/// their RectTransforms (anchored to the top left, as Unity's does).</summary>
public abstract class LayoutGroup : Behaviour
{
    public RectOffset padding { get => pad; set => pad = value ?? new RectOffset(); }
    RectOffset pad = new();
    public TextAnchor childAlignment = TextAnchor.UpperLeft;

    internal abstract void Arrange(Entity e, Vector2 size);
    internal abstract float Size(Entity e, int axis, bool preferred);

    protected static float Align(TextAnchor a, int axis) => axis == 0 ? (int)a % 3 * 0.5f : (int)a / 3 * 0.5f;

    /// <summary>Puts a child at <paramref name="pos"/> from the top-left along an axis, <paramref name="size"/> long.</summary>
    internal static void Place(RectTransform rt, int axis, float pos, float size)
    {
        var min = rt.anchorMin; var max = rt.anchorMax;
        var ap = rt.anchoredPosition;
        var sd = rt.sizeDelta;
        if (axis == 0) { min.X = max.X = 0; sd.X = size; ap.X = pos + size * rt.pivot.X; }
        else { min.Y = max.Y = 1; sd.Y = size; ap.Y = -pos - size * (1 - rt.pivot.Y); }
        rt.anchorMin = min; rt.anchorMax = max; rt.sizeDelta = sd; rt.anchoredPosition = ap;
    }

    /// <summary>The min, preferred and flexible size of an element along an axis, as a layout sees it.</summary>
    internal static (float min, float pref, float flex) Sizes(Entity e, int axis)
    {
        float min = 0, pref = 0, flex = 0;
        var group = Enabled<LayoutGroup>(e);
        if (group != null) { min = group.Size(e, axis, false); pref = group.Size(e, axis, true); }
        else if (Enabled<TMP_Text>(e) is { } t)
        {
            var rt = e.transform as RectTransform;
            var v = axis == 0 ? t.GetPreferredValues() : t.GetPreferredValues(rt != null ? rt.rect.width : 0, 0);
            pref = axis == 0 ? v.X : v.Y;
        }
        else if (Enabled<Image>(e) is { overrideSprite: { } s }) pref = axis == 0 ? s.rect.width : s.rect.height;
        if (Enabled<LayoutElement>(e) is { } le)
        {
            float m = axis == 0 ? le.minWidth : le.minHeight, p = axis == 0 ? le.preferredWidth : le.preferredHeight, f = axis == 0 ? le.flexibleWidth : le.flexibleHeight;
            if (m >= 0) min = m;
            if (p >= 0) pref = p;
            if (f >= 0) flex = f;
        }
        return (min, MathF.Max(min, pref), flex);
    }

    internal static T Enabled<T>(Entity e) where T : Behaviour
    {
        var cs = e.components;
        for (int i = 0; i < cs.Count; i++) if (cs[i] is T t && t.enabled && !t.isDestroyed) return t;
        return null;
    }

    internal static bool InLayout(Entity child) => child.activeSelf && child.transform is RectTransform && Enabled<LayoutElement>(child) is not { ignoreLayout: true };
}

/// <summary>Unity's HorizontalOrVerticalLayoutGroup: children in a row or a column, with spacing, sizes the group
/// controls or leaves to them, and spare room shared out by flexible size.</summary>
public abstract class HorizontalOrVerticalLayoutGroup : LayoutGroup
{
    public float spacing;
    public bool childForceExpandWidth = true, childForceExpandHeight = true;
    public bool childControlWidth = true, childControlHeight = true;
    public bool childScaleWidth, childScaleHeight;
    public bool reverseArrangement;
    internal abstract int MainAxis { get; }

    (float min, float pref, float flex) Child(Entity c, int axis)
    {
        bool control = axis == 0 ? childControlWidth : childControlHeight;
        bool expand = axis == 0 ? childForceExpandWidth : childForceExpandHeight;
        float min, pref, flex;
        if (control) (min, pref, flex) = Sizes(c, axis);
        else { var r = ((RectTransform)c.transform).rect; min = pref = axis == 0 ? r.width : r.height; flex = 0; }
        if (expand) flex = MathF.Max(flex, 1);
        return (min, pref, flex);
    }

    internal override float Size(Entity e, int axis, bool preferred)
    {
        float total = axis == 0 ? padding.horizontal : padding.vertical;
        int n = 0;
        float sum = 0, most = 0;
        foreach (var c in e.children)
        {
            if (!InLayout(c)) continue;
            var (min, pref, _) = Child(c, axis);
            float v = preferred ? pref : min;
            sum += v; most = MathF.Max(most, v); n++;
        }
        return axis == MainAxis ? total + sum + spacing * Math.Max(0, n - 1) : total + most;
    }

    internal override void Arrange(Entity e, Vector2 size)
    {
        for (int axis = 0; axis < 2; axis++)
        {
            float inner = (axis == 0 ? size.X - padding.horizontal : size.Y - padding.vertical);
            float start = axis == 0 ? padding.left : padding.top;
            float align = Align(childAlignment, axis);
            bool control = axis == 0 ? childControlWidth : childControlHeight;
            if (axis != MainAxis)
            {
                foreach (var c in e.children)
                {
                    if (!InLayout(c)) continue;
                    var rt = (RectTransform)c.transform;
                    var (min, pref, flex) = Child(c, axis);
                    float s = control ? Math.Clamp(inner, min, flex > 0 ? inner : pref) : (axis == 0 ? rt.rect.width : rt.rect.height);
                    Place(rt, axis, start + (inner - s) * align, s);
                }
                continue;
            }
            int n = 0;
            float mins = 0, prefs = 0, flexes = 0;
            foreach (var c in e.children)
            {
                if (!InLayout(c)) continue;
                var (min, pref, flex) = Child(c, axis);
                mins += min; prefs += pref; flexes += flex; n++;
            }
            if (n == 0) continue;
            float gaps = spacing * (n - 1);
            float t = prefs > mins ? Math.Clamp((inner - gaps - mins) / (prefs - mins), 0, 1) : 1;
            float spare = MathF.Max(0, inner - gaps - prefs);
            float flexShare = flexes > 0 ? spare / flexes : 0;
            float used = gaps;
            foreach (var c in e.children)
            {
                if (!InLayout(c)) continue;
                var (min, pref, flex) = Child(c, axis);
                used += float.Lerp(min, pref, t) + flex * flexShare;
            }
            float pos = start + (flexes > 0 ? 0 : MathF.Max(0, inner - used) * align);
            for (int k = 0; k < e.children.Count; k++)
            {
                var c = e.children[reverseArrangement ? e.children.Count - 1 - k : k];
                if (!InLayout(c)) continue;
                var rt = (RectTransform)c.transform;
                var (min, pref, flex) = Child(c, axis);
                float s = float.Lerp(min, pref, t) + flex * flexShare;
                if (control) Place(rt, axis, pos, s);
                else
                {
                    float own = axis == 0 ? rt.rect.width : rt.rect.height;   // left its size: placed in its share
                    Place(rt, axis, pos + (s - own) * align, own);
                }
                pos += s + spacing;
            }
        }
    }
}

public sealed class HorizontalLayoutGroup : HorizontalOrVerticalLayoutGroup { internal override int MainAxis => 0; }
public sealed class VerticalLayoutGroup : HorizontalOrVerticalLayoutGroup { internal override int MainAxis => 1; }
