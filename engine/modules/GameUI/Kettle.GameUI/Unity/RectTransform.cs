using System.Numerics;

namespace Kettle.GameUI;

/// <summary>
/// A UI element's rectangle in its parent's (Unity's RectTransform, written from Unity's documentation): anchors as
/// fractions of the parent's rectangle, a pivot as a fraction of its own, and a position and size relative to those.
/// Y goes up. <see cref="anchoredPosition"/> is what's kept; <see cref="Transform.localPosition"/> follows it, and a
/// script that sets localPosition moves the anchored position to match, as in Unity.
/// </summary>
public sealed class RectTransform : Transform
{
    public enum Axis { Horizontal, Vertical }
    public enum Edge { Left, Right, Top, Bottom }

    public Vector2 anchorMin = new(0.5f, 0.5f);
    public Vector2 anchorMax = new(0.5f, 0.5f);
    public Vector2 pivot = new(0.5f, 0.5f);
    public Vector2 sizeDelta = new(100, 100);
    /// <summary>What's saved (Unity's own name for it); <see cref="anchoredPosition"/> reads it.</summary>
    [SerializeField] Vector2 m_AnchoredPosition;
    Vector3 written;   // the localPosition last written from the anchored position

    public Vector2 anchoredPosition
    {
        get { Follow(); return m_AnchoredPosition; }
        set { Follow(); m_AnchoredPosition = value; Place(); }
    }

    public Vector3 anchoredPosition3D
    {
        get { Follow(); return new Vector3(m_AnchoredPosition, localPosition.Z); }
        set { Follow(); m_AnchoredPosition = new Vector2(value.X, value.Y); localPosition.Z = value.Z; Place(); }
    }

    /// <summary>The lower-left corner relative to the lower-left anchor.</summary>
    public Vector2 offsetMin
    {
        get { Follow(); return m_AnchoredPosition - pivot * sizeDelta; }
        set { var max = offsetMax; sizeDelta = max - value; m_AnchoredPosition = value + pivot * sizeDelta; Place(); }
    }

    /// <summary>The upper-right corner relative to the upper-right anchor.</summary>
    public Vector2 offsetMax
    {
        get { Follow(); return m_AnchoredPosition + (Vector2.One - pivot) * sizeDelta; }
        set { var min = offsetMin; sizeDelta = value - min; m_AnchoredPosition = min + pivot * sizeDelta; Place(); }
    }

    /// <summary>The rectangle in its own space (the pivot at 0, 0).</summary>
    public Rect rect
    {
        get
        {
            var size = Size(ParentSize());
            return new Rect(-pivot.X * size.X, -pivot.Y * size.Y, size.X, size.Y);
        }
    }

    public void SetSizeWithCurrentAnchors(Axis axis, float size)
    {
        var parent = ParentSize();
        int i = (int)axis;
        var d = sizeDelta;
        float span = (i == 0 ? anchorMax.X - anchorMin.X : anchorMax.Y - anchorMin.Y) * (i == 0 ? parent.X : parent.Y);
        if (i == 0) d.X = size - span; else d.Y = size - span;
        Follow();
        sizeDelta = d;
        Place();
    }

    /// <summary>Anchors to one edge of the parent with an inset from it and a size along that axis.</summary>
    public void SetInsetAndSizeFromParentEdge(Edge edge, float inset, float size)
    {
        bool horizontal = edge is Edge.Left or Edge.Right;
        bool far = edge is Edge.Right or Edge.Top;
        int i = horizontal ? 0 : 1;
        float a = far ? 1 : 0;
        Follow();
        if (i == 0) { anchorMin.X = anchorMax.X = a; sizeDelta.X = size; m_AnchoredPosition.X = far ? -inset - size * (1 - pivot.X) : inset + size * pivot.X; }
        else { anchorMin.Y = anchorMax.Y = a; sizeDelta.Y = size; m_AnchoredPosition.Y = far ? -inset - size * (1 - pivot.Y) : inset + size * pivot.Y; }
        Place();
    }

    /// <summary>The four corners in canvas space (bottom-left, top-left, top-right, bottom-right), as of the last frame
    /// the UI was drawn.</summary>
    public void GetWorldCorners(Vector3[] corners)
    {
        var r = drawn;
        corners[0] = new Vector3(r.x, r.y, 0); corners[1] = new Vector3(r.x, r.y + r.height, 0);
        corners[2] = new Vector3(r.x + r.width, r.y + r.height, 0); corners[3] = new Vector3(r.x + r.width, r.y, 0);
    }

    /// <summary>Where it was last drawn, in its canvas's units (y up from the bottom).</summary>
    public Rect canvasRect => drawn;
    internal Rect drawn;

    internal Vector2 Size(Vector2 parentSize) => (anchorMax - anchorMin) * parentSize + sizeDelta;

    Vector2 ParentSize()
    {
        if (entity.parent?.transform is not RectTransform p) return Vector2.Zero;
        var r = p.rect;   // read once: it asks its own parent, so twice a level would double with every level
        return new Vector2(r.width, r.height);
    }

    // the anchor reference point in the parent's space: between the anchors, by the pivot
    Vector2 Reference()
    {
        if (entity.parent?.transform is not RectTransform p) return Vector2.Zero;
        var pr = p.rect;
        var min = new Vector2(pr.x, pr.y) + anchorMin * new Vector2(pr.width, pr.height);
        var max = new Vector2(pr.x, pr.y) + anchorMax * new Vector2(pr.width, pr.height);
        return min + (max - min) * pivot;
    }

    // a script moved localPosition: the anchored position follows
    void Follow()
    {
        if (localPosition.X == written.X && localPosition.Y == written.Y) return;   // depth isn't the layout's
        m_AnchoredPosition = new Vector2(localPosition.X, localPosition.Y) - Reference();
        written = localPosition;
    }

    void Place()
    {
        var at = Reference() + m_AnchoredPosition;
        localPosition = new Vector3(at, localPosition.Z);
        written = localPosition;
    }

    /// <summary>Lays it out in a parent of this size: localPosition from the anchored position (called by the UI
    /// each frame, top down).</summary>
    internal void Layout(Rect parentRect)
    {
        Follow();
        var min = new Vector2(parentRect.x, parentRect.y) + anchorMin * new Vector2(parentRect.width, parentRect.height);
        var max = new Vector2(parentRect.x, parentRect.y) + anchorMax * new Vector2(parentRect.width, parentRect.height);
        var at = min + (max - min) * pivot + m_AnchoredPosition;
        if (at.X != localPosition.X || at.Y != localPosition.Y) localPosition = new Vector3(at, localPosition.Z);
        written = localPosition;
    }

    /// <summary>The root canvas's own rectangle: the screen in canvas units, centred.</summary>
    internal void Fill(Vector2 size)
    {
        anchorMin = anchorMax = Vector2.Zero;
        pivot = new Vector2(0.5f, 0.5f);
        sizeDelta = size;
        m_AnchoredPosition = size * 0.5f;
        localPosition = new Vector3(m_AnchoredPosition, 0);
        written = localPosition;
    }
}
