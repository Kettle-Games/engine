using System.Numerics;

namespace Kettle.GameUI;

/// <summary>One vertex of a UI mesh (Unity's UIVertex): a position in the graphic's own rectangle (the pivot at 0, 0,
/// y up), a colour and up to four texture coordinates (Kettle draws with uv0).</summary>
public struct UIVertex
{
    public Vector3 position, normal;
    public Vector4 tangent;
    public Color32 color;
    public Vector4 uv0, uv1, uv2, uv3;
    public static readonly UIVertex simpleVert = new() { normal = new Vector3(0, 0, -1), tangent = new Vector4(1, 0, 0, -1), color = new Color32(255, 255, 255, 255) };
}

/// <summary>Builds a graphic's mesh (Unity's VertexHelper): vertices, then triangles by index. Reused between
/// rebuilds, so a graphic that rebuilds each frame allocates nothing once its lists have grown.</summary>
public sealed class VertexHelper : IDisposable
{
    internal readonly List<UIVertex> verts = new();
    internal readonly List<int> indices = new();

    public int currentVertCount => verts.Count;
    public int currentIndexCount => indices.Count;

    public void Clear() { verts.Clear(); indices.Clear(); }
    public void Dispose() => Clear();

    public void AddVert(Vector3 position, Color32 color, Vector4 uv0) =>
        verts.Add(new UIVertex { position = position, color = color, uv0 = uv0, normal = new Vector3(0, 0, -1), tangent = new Vector4(1, 0, 0, -1) });
    public void AddVert(Vector3 position, Color32 color, Vector4 uv0, Vector4 uv1, Vector3 normal, Vector4 tangent) =>
        verts.Add(new UIVertex { position = position, color = color, uv0 = uv0, uv1 = uv1, normal = normal, tangent = tangent });
    public void AddVert(Vector3 position, Color32 color, Vector2 uv0) => AddVert(position, color, new Vector4(uv0, 0, 0));
    public void AddVert(UIVertex v) => verts.Add(v);
    public void AddTriangle(int idx0, int idx1, int idx2) { indices.Add(idx0); indices.Add(idx1); indices.Add(idx2); }

    /// <summary>Four vertices, as two triangles (0, 1, 2) and (2, 3, 0).</summary>
    public void AddUIVertexQuad(UIVertex[] verts)
    {
        int start = this.verts.Count;
        for (int i = 0; i < 4; i++) this.verts.Add(verts[i]);
        AddTriangle(start, start + 1, start + 2);
        AddTriangle(start + 2, start + 3, start);
    }

    /// <summary>Vertices three by three, each three a triangle.</summary>
    public void AddUIVertexTriangleStream(List<UIVertex> verts)
    {
        int start = this.verts.Count;
        this.verts.AddRange(verts);
        for (int i = 0; i + 2 < verts.Count; i += 3) AddTriangle(start + i, start + i + 1, start + i + 2);
    }

    public void PopulateUIVertex(ref UIVertex vertex, int i) => vertex = verts[i];
    public void SetUIVertex(UIVertex vertex, int i) => verts[i] = vertex;

    /// <summary>The mesh as a triangle stream: three vertices a triangle.</summary>
    public void GetUIVertexStream(List<UIVertex> stream)
    {
        stream.Clear();
        foreach (int i in indices) stream.Add(verts[i]);
    }
}

/// <summary>Something that changes a graphic's mesh after it is built (Unity's IMeshModifier).</summary>
public interface IMeshModifier
{
    void ModifyMesh(VertexHelper verts);
}

/// <summary>Unity's BaseMeshEffect: a behaviour on a graphic's object that changes its mesh (an outline, a gradient).
/// Kettle calls it for graphics built from a mesh (<see cref="MaskableGraphic"/>s); images and text draw their own way
/// and pass it by.</summary>
public abstract class BaseMeshEffect : Behaviour, IMeshModifier
{
    Graphic g;
    protected Graphic graphic => g ??= GetComponent<Graphic>();
    public bool IsActive() => isActiveAndEnabled;
    protected override void OnEnable() => graphic?.SetVerticesDirty();
    protected override void OnDisable() => graphic?.SetVerticesDirty();
    public abstract void ModifyMesh(VertexHelper vh);
}

/// <summary>
/// A graphic whose mesh a script builds (Unity's MaskableGraphic): <see cref="OnPopulateMesh"/> fills a
/// <see cref="VertexHelper"/> with vertices in the graphic's own rectangle, then mesh effects on the object change it,
/// and the canvas draws the triangles with <see cref="Graphic.mainTexture"/> and each vertex's colour times the
/// graphic's tint. The mesh is built again after <see cref="Graphic.SetVerticesDirty"/>, or when the rectangle's size
/// changes. Without an override it is a quad over the rectangle.
/// </summary>
public abstract class MaskableGraphic : Graphic
{
    public bool maskable = true;
    public bool isMaskingGraphic { get; set; }
    public Kettle.Render.Material defaultMaterial => null;

    readonly VertexHelper mesh = new();
    Vector2 builtFor = new(float.NaN);
    long builtAt = -1;

    /// <summary>Fills <paramref name="vh"/> with the mesh, in the rectangle's own space (the pivot at 0, 0).</summary>
    protected virtual void OnPopulateMesh(VertexHelper vh)
    {
        vh.Clear();
        var r = rectTransform?.rect ?? new Rect(0, 0, 0, 0);
        Color32 c = color;
        vh.AddVert(new Vector3(r.x, r.y, 0), c, new Vector4(0, 0, 0, 0));
        vh.AddVert(new Vector3(r.x, r.y + r.height, 0), c, new Vector4(0, 1, 0, 0));
        vh.AddVert(new Vector3(r.x + r.width, r.y + r.height, 0), c, new Vector4(1, 1, 0, 0));
        vh.AddVert(new Vector3(r.x + r.width, r.y, 0), c, new Vector4(1, 0, 0, 0));
        vh.AddTriangle(0, 1, 2);
        vh.AddTriangle(2, 3, 0);
    }

    internal override void Draw(UiCanvas canvas, UiRect r, float alpha, CanvasDrawer drawer)
    {
        var local = rectTransform?.rect ?? new Rect(0, 0, r.W, r.H);
        var size = new Vector2(local.width, local.height);
        if (dirtyAt != builtAt || size != builtFor)
        {
            builtAt = dirtyAt;
            builtFor = size;
            Behaviour making = this;
            try
            {
                OnPopulateMesh(mesh);
                for (int i = 0; i < entity.components.Count; i++)
                    if (entity.components[i] is IMeshModifier m && (making = entity.components[i]).enabled) m.ModifyMesh(mesh);
            }
            catch (Exception e)
            {
                // a game's own graphic: it draws nothing, and the rest of the UI goes on
                mesh.Clear();
                Runtime.CallbackThrew(making, "making its mesh", e);
            }
        }
        if (mesh.indices.Count < 3 || local.width <= 0 || local.height <= 0) return;
        var tint = Ui(Color.white, alpha);
        if (!tint.IsVisible) return;
        float tr = tint.R / 255f, tg = tint.G / 255f, tb = tint.Bl / 255f, ta = tint.A / 255f;
        var tex = mainTexture is Texture2D t2 ? drawer.Texture(t2) : null;
        // the rectangle's own space (y up) to the UI canvas's (y down)
        float sx = r.W / local.width, sy = r.H / local.height;
        var verts = mesh.verts;
        var idx = mesh.indices;
        for (int i = 0; i + 2 < idx.Count; i += 3)
        {
            if ((uint)idx[i] >= (uint)verts.Count || (uint)idx[i + 1] >= (uint)verts.Count || (uint)idx[i + 2] >= (uint)verts.Count) continue;   // a corner it never added
            canvas.MeshTriangle(tex, Vertex(verts[idx[i]]), Vertex(verts[idx[i + 1]]), Vertex(verts[idx[i + 2]]));
        }

        UiVertex Vertex(in UIVertex v)
        {
            var p = new Vector2(r.X + (v.position.X - local.x) * sx, r.Y + r.H - (v.position.Y - local.y) * sy);
            Color c = v.color;
            // uv0's v goes up in Unity's textures; the GPU's rows go down (textures are uploaded flipped)
            return new UiVertex(p, new Vector2(v.uv0.X, 1 - v.uv0.Y), UiColor.Rgba(c.r * tr, c.g * tg, c.b * tb, c.a * ta));
        }
    }
}
