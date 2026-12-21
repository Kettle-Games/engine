using System.Numerics;

namespace Kettle.Render;

/// <summary>
/// A river's water: a ribbon along <see cref="points"/> (its centre line downstream, in the object's space, each at its
/// surface's height) as wide as <see cref="widths"/> says there, drawn with <see cref="water"/>. On "Kettle/Water"
/// it is drawn in the water pass, its waves running downstream (the mesh's uv1, as Bards' generated river meshes
/// carry it); without a material it is a plain <see cref="color"/>. The ribbon is made again when the points or
/// widths change (the terrain's river generator writes them), never in a frame that doesn't change them.
/// </summary>
public sealed class River : Renderer, IDrawsMeshes
{
    /// <summary>The centre line, downstream, in the object's space: x and z where it runs, y the water's surface.</summary>
    public Vector3[] points = [];
    /// <summary>The water's width at each point (metres); the last one given goes on to the end, 4 without any.</summary>
    public float[] widths = [];
    /// <summary>How far in from each side the water fades into the shallows (metres; at least 0.6): the terrain's
    /// river generator gives a cell of the ground, so where the water meets the ground's triangles it is already faint.</summary>
    public float edge = 1;
    /// <summary>The water's look: a material file (one on "Kettle/Water" draws as water).</summary>
    public Material water;
    public Color color = new(0.24f, 0.44f, 0.52f);

    internal override bool CastsShadows { get => false; set { } }
    readonly Mesh ribbon = new() { name = "river" };
    bool made;
    Vector3[] builtPoints = [];
    float[] builtWidths = [];
    float builtEdge;

    private protected override Bounds OwnBounds { get { Build(); return ribbon.bounds; } }

    void IDrawsMeshes.Draw(SceneRenderer renderer, in Matrix4x4 world)
    {
        Build();
        if ((points?.Length ?? 0) < 2) return;
        var data = ribbon.Data;
        if (SceneRenderer.IsWater(water)) { renderer.DrawWater(data, 0, world, water); return; }
        Color c = color, emissive = Color.black;
        float metallic = 0, roughness = 0.2f;
        water?.Apply(ref c, ref emissive, ref metallic, ref roughness);
        renderer.DrawMesh(data, 0, world, c, emissive, metallic, roughness, false, false);
    }

    /// <summary>The ribbon made again if its points or widths changed (a scene edit sets new arrays).</summary>
    void Build()
    {
        if (made && ReferenceEquals(points, builtPoints) && ReferenceEquals(widths, builtWidths) && edge == builtEdge) return;
        var p = points ?? [];
        var w = widths ?? [];
        builtPoints = points; builtWidths = widths; builtEdge = edge; made = true;
        ribbon.Clear();
        if (p.Length < 2) return;
        int n = p.Length;
        var verts = new Vector3[n * 2];
        var normals = new Vector3[n * 2];
        var uv = new Vector2[n * 2];
        var flow = new Vector2[n * 2];
        var fades = new List<Vector4>(n * 2);   // uv2: across (0 left, 1 right), the width (m), the fade (m), Kettle's ribbon mark (1)
        float fade = Math.Max(0.6f, edge);
        float along = 0;
        for (int i = 0; i < n; i++)
        {
            var a = p[Math.Max(0, i - 1)]; var b = p[Math.Min(n - 1, i + 1)];
            var dir = new Vector2(b.X - a.X, b.Z - a.Z);
            dir = dir.LengthSquared() > 1e-8f ? Vector2.Normalize(dir) : new Vector2(0, 1);
            float width = w.Length == 0 ? 4 : w[Math.Min(i, w.Length - 1)];
            var side = new Vector3(dir.Y, 0, -dir.X) * (width / 2);   // to the right, looking downstream
            if (i > 0) along += Vector2.Distance(new Vector2(p[i].X, p[i].Z), new Vector2(p[i - 1].X, p[i - 1].Z));
            verts[2 * i] = p[i] - side; verts[2 * i + 1] = p[i] + side;
            normals[2 * i] = normals[2 * i + 1] = Vector3.UnitY;
            uv[2 * i] = new Vector2(0, along / Math.Max(width, 0.1f)); uv[2 * i + 1] = new Vector2(1, along / Math.Max(width, 0.1f));
            flow[2 * i] = flow[2 * i + 1] = dir;
            fades.Add(new Vector4(0, width, fade, 1)); fades.Add(new Vector4(1, width, fade, 1));
        }
        var tris = new int[(n - 1) * 6];
        for (int i = 0, t = 0; i < n - 1; i++)
        {
            int l0 = 2 * i, r0 = l0 + 1, l1 = l0 + 2, r1 = l0 + 3;
            // facing up: left, next left, right; right, next left, next right
            tris[t++] = l0; tris[t++] = l1; tris[t++] = r0;
            tris[t++] = r0; tris[t++] = l1; tris[t++] = r1;
        }
        ribbon.vertices = verts;
        ribbon.normals = normals;
        ribbon.uv = uv;
        ribbon.SetUVs(1, flow);
        ribbon.SetUVs(2, fades);   // the water shader fades the ribbon's edges into the shallows by these
        ribbon.triangles = tris;
        ribbon.RecalculateBounds();
    }
}
