using System.Numerics;

namespace Kettle.Render;

/// <summary>Which way a <see cref="LineRenderer"/>'s strip faces (Unity's LineAlignment).</summary>
public enum LineAlignment { View, TransformZ }

/// <summary>How a line's texture runs along it (Unity's LineTextureMode). Kept; UVs are always stretched.</summary>
public enum LineTextureMode { Stretch, Tile, DistributePerSegment, RepeatPerSegment, Static }

/// <summary>A component the renderer draws once it knows where the view is (lines that face the camera).</summary>
public interface IFacesView
{
    /// <summary>Called after the scene is gathered, with the view's position in world space.</summary>
    void Draw(SceneRenderer renderer, in Matrix4x4 world, Vector3 eye);
}

/// <summary>
/// A strip through points (Unity's LineRenderer): its width from <see cref="widthCurve"/> × <see cref="widthMultiplier"/>
/// along its length, facing the camera (<see cref="LineAlignment.View"/>) or its object's Z axis. Drawn with its
/// material like a mesh, lit. Its mesh is rebuilt only when the points, the width or the view change; nothing allocates
/// once its point count is set.
/// </summary>
public sealed class LineRenderer : Renderer, IFacesView
{
    static readonly int GlassArcId = Shader.PropertyToID("_GlassArc");
    /// <summary>The points (Unity's saved names): the first <see cref="m_PositionCount"/> are the line's; the array
    /// can be longer, as a buffer.</summary>
    [SerializeField] Vector3[] m_Positions = new Vector3[2];
    [SerializeField] int m_PositionCount = 2;
    Vector3[] settledFor;

    // after a load or a command set the saved fields: the count fits the points, and the mesh is rebuilt
    void Settle()
    {
        if (ReferenceEquals(settledFor, m_Positions) && m_PositionCount <= (m_Positions?.Length ?? 0) && m_PositionCount >= 0) return;
        m_Positions ??= [];
        m_PositionCount = Math.Clamp(m_PositionCount, 0, m_Positions.Length);
        settledFor = m_Positions;
        dirty = true;
    }
    bool casts = true;
    internal override bool CastsShadows { get => casts; set => casts = value; }

    protected override void CopiedFrom(Behaviour source, IReadOnlyDictionary<Object, Object> copies)
    {
        var s = (LineRenderer)source;
        m_Positions = (Vector3[])s.m_Positions.Clone();
        m_PositionCount = s.m_PositionCount;
        casts = s.casts;
    }

    /// <summary>Points in world space (true, Unity's default) or in the object's space.</summary>
    public bool useWorldSpace = true;
    /// <summary>Joins the last point back to the first.</summary>
    public bool loop;
    public LineAlignment alignment = LineAlignment.View;
    public LineTextureMode textureMode = LineTextureMode.Stretch;
    /// <summary>Kept: caps and corners are square here.</summary>
    public int numCapVertices, numCornerVertices;
    public bool generateLightingData;
    public float widthMultiplier = 1;
    public AnimationCurve widthCurve = new(new Keyframe(0, 1), new Keyframe(1, 1));
    /// <summary>The colour along the line. Kettle's meshes have no vertex colours yet, so the line is drawn in the
    /// colour halfway along, times its material.</summary>
    public Gradient colorGradient = new();

    public int positionCount
    {
        get { Settle(); return m_PositionCount; }
        set
        {
            Settle();
            value = Math.Max(0, value);
            if (value > m_Positions.Length) Array.Resize(ref m_Positions, Math.Max(value, m_Positions.Length * 2));
            if (value != m_PositionCount) { m_PositionCount = value; dirty = true; }
        }
    }

    public float startWidth
    {
        get => widthCurve.Evaluate(0) * widthMultiplier;
        set => SetWidths(value, endWidth);
    }
    public float endWidth
    {
        get => widthCurve.Evaluate(1) * widthMultiplier;
        set => SetWidths(startWidth, value);
    }

    void SetWidths(float start, float end)
    {
        widthMultiplier = 1;
        widthCurve = new AnimationCurve(new Keyframe(0, start), new Keyframe(1, end));
    }

    public Color startColor
    {
        get => colorGradient.Evaluate(0);
        set => SetColors(value, endColor);
    }
    public Color endColor
    {
        get => colorGradient.Evaluate(1);
        set => SetColors(startColor, value);
    }

    void SetColors(Color start, Color end) => colorGradient.SetKeys(
        [new GradientColorKey(start, 0), new GradientColorKey(end, 1)], [new GradientAlphaKey(start.a, 0), new GradientAlphaKey(end.a, 1)]);

    public void SetPosition(int index, Vector3 position)
    {
        Settle();
        if ((uint)index >= (uint)m_PositionCount) throw new ArgumentOutOfRangeException(nameof(index), $"{this}: point {index} of {m_PositionCount}");
        if (m_Positions[index] != position) { m_Positions[index] = position; dirty = true; }
    }

    public Vector3 GetPosition(int index) { Settle(); return m_Positions[index]; }

    /// <summary>Sets the first <see cref="positionCount"/> points (as in Unity, the count isn't changed).</summary>
    public void SetPositions(Vector3[] positions)
    {
        Settle();
        int n = Math.Min(m_PositionCount, positions?.Length ?? 0);
        for (int i = 0; i < n; i++) m_Positions[i] = positions[i];
        dirty = true;
    }

    /// <summary>Copies the points into <paramref name="positions"/>; returns how many.</summary>
    public int GetPositions(Vector3[] positions)
    {
        Settle();
        int n = Math.Min(m_PositionCount, positions.Length);
        Array.Copy(m_Positions, positions, n);
        return n;
    }

    private protected override Bounds OwnBounds
    {
        get
        {
            Settle();
            if (m_PositionCount == 0) return default;
            var b = new Bounds(m_Positions[0], Vector3.Zero);
            for (int i = 1; i < m_PositionCount; i++) b.Encapsulate(m_Positions[i]);
            float w = widthMultiplier * MaxWidth() / 2;
            b.Expand(w * 2);
            if (!useWorldSpace) return b;
            // world points: the box in the object's space
            Matrix4x4.Invert(transform.localToWorldMatrix, out var toLocal);
            var lb = new Bounds(Vector3.Transform(b.center, toLocal), Vector3.Zero);
            var e = b.extents;
            for (int i = 0; i < 8; i++)
                lb.Encapsulate(Vector3.Transform(b.center + new Vector3((i & 1) != 0 ? e.X : -e.X, (i & 2) != 0 ? e.Y : -e.Y, (i & 4) != 0 ? e.Z : -e.Z), toLocal));
            return lb;
        }
    }

    float MaxWidth()
    {
        widthCurve ??= new(new Keyframe(0, 1), new Keyframe(1, 1));   // a script set it to null
        float m = 0;
        for (int i = 0; i < widthCurve.length; i++) m = MathF.Max(m, widthCurve[i].value);
        return m;
    }

    // ---- the mesh ----

    readonly MeshData mesh = new("line");
    bool dirty = true;
    Vector3 builtEye, builtForward;
    float builtMultiplier;
    AnimationCurve builtCurve;
    Matrix4x4 builtWorld;
    LineAlignment builtAlignment;
    bool builtLoop, builtWorldSpace;
    SceneRenderer drawnBy;

    void IFacesView.Draw(SceneRenderer renderer, in Matrix4x4 world, Vector3 eye)
    {
        Settle();
        if (m_PositionCount < 2) return;
        widthCurve ??= new(new Keyframe(0, 1), new Keyframe(1, 1)); colorGradient ??= new();   // a script set them to null
        drawnBy = renderer;
        var drawWorld = useWorldSpace ? Matrix4x4.Identity : world;
        Vector3 localEye = eye, forward = Vector3.UnitZ;
        if (!useWorldSpace && Matrix4x4.Invert(world, out var toLocal)) localEye = Vector3.Transform(eye, toLocal);
        if (alignment == LineAlignment.TransformZ)
        {
            forward = Vector3.Normalize(new Vector3(world.M31, world.M32, world.M33));
            if (!useWorldSpace) forward = Vector3.UnitZ;
        }
        bool viewMoved = alignment == LineAlignment.View ? localEye != builtEye : forward != builtForward;
        if (dirty || viewMoved || builtAlignment != alignment || builtLoop != loop || builtWorldSpace != useWorldSpace || builtMultiplier != widthMultiplier || !ReferenceEquals(builtCurve, widthCurve) || (useWorldSpace && builtWorld != world))
        {
            Build(localEye, forward);
            builtEye = localEye; builtForward = forward; builtMultiplier = widthMultiplier; builtCurve = widthCurve; builtWorld = world;
            builtAlignment = alignment; builtLoop = loop; builtWorldSpace = useWorldSpace;
            dirty = false;
        }
        if (SceneRenderer.IsGlassLine(MaterialAt(0)))
        {
            // Bards' wheel wedge: frosted glass over the finished picture, its arc a distance field in this object's space
            var arc = block != null && block.values.TryGetValue(GlassArcId, out var b) ? b
                : MaterialAt(0).values.TryGetValue(GlassArcId, out var mv) ? mv : new Vector4(1.5708f, 0.3f, 1, 0.1f);
            renderer.DrawGlassLine(world, arc, colorGradient.Evaluate(0.5f), sortingOrder);
            return;
        }
        Color color = colorGradient.Evaluate(0.5f), emissive = Color.black;
        float metallic = 0, roughness = 0.5f;
        if (HasInputs)
        {
            Color m = Color.white;
            Inputs(0, ref m, ref emissive, ref metallic, ref roughness);
            color = new Color(color.r * m.r, color.g * m.g, color.b * m.b, color.a * m.a);
        }
        if (SceneRenderer.IsRing(MaterialAt(0)))
        {
            // Bards' composer ring: its colour × the material's _Color, added to the picture by its alpha
            renderer.DrawRing(mesh, drawWorld, color);
            return;
        }
        if (MaterialAt(0)?.shader?.name == SceneRenderer.OverlayLineShader)
        {
            // Bards' plain wheel line: unlit, its colour × the material's _Color, see-through
            renderer.DrawMesh(mesh, 0, drawWorld, new Color(0, 0, 0, color.a), new Color(color.r, color.g, color.b), 0, 1, false, color.a < 1);
            return;
        }
        renderer.DrawMesh(mesh, 0, drawWorld, color, emissive, metallic, roughness, casts);
    }

    /// <summary>Two vertices a point, either side of the line; quads between them, facing the view (or Z).</summary>
    void Build(Vector3 eye, Vector3 forward)
    {
        var verts = mesh.Vertices;
        var idx = mesh.Indices;
        verts.Clear(); idx.Clear();
        if (mesh.SubMeshes.Count == 0) mesh.SubMeshes.Add(default);
        int n = m_PositionCount + (loop ? 1 : 0);
        float total = 0;
        for (int i = 1; i < n; i++) total += Vector3.Distance(P(i - 1), P(i));
        float along = 0;
        for (int i = 0; i < n; i++)
        {
            var p = P(i);
            if (i > 0) along += Vector3.Distance(P(i - 1), p);
            var prev = i > 0 ? P(i - 1) : loop ? P(m_PositionCount - 1) : p;
            var next = i < n - 1 ? P(i + 1) : loop ? P(1) : p;
            var dir = next - prev;
            dir = dir.LengthSquared() > 1e-12f ? Vector3.Normalize(dir) : Vector3.UnitY;
            var facing = alignment == LineAlignment.View ? eye - p : -forward;
            var side = Vector3.Cross(dir, facing);
            if (side.LengthSquared() < 1e-12f) side = Vector3.Cross(dir, MathF.Abs(dir.Y) < 0.9f ? Vector3.UnitY : Vector3.UnitX);
            side = Vector3.Normalize(side);
            var normal = Vector3.Normalize(Vector3.Cross(side, dir));   // toward the view, across the strip
            if (Vector3.Dot(normal, facing) < 0) normal = -normal;
            float t = total > 0 ? along / total : 0;
            float w = widthCurve.Evaluate(t) * widthMultiplier * 0.5f;
            verts.Add(new Vertex(p - side * w, normal, new Vector2(t, 0)));
            verts.Add(new Vertex(p + side * w, normal, new Vector2(t, 1)));
            if (i == 0) continue;
            int a = (i - 1) * 2, b = i * 2;
            Tri(a, b, a + 1, normal);
            Tri(a + 1, b, b + 1, normal);
            if (alignment == LineAlignment.TransformZ) { Tri(a, a + 1, b, -normal); Tri(a + 1, b + 1, b, -normal); }   // both sides
        }
        var s = mesh.SubMeshes[0];
        s.FirstIndex = 0; s.IndexCount = idx.Count; s.Material = 0;
        mesh.SubMeshes[0] = s;
        mesh.Version++;

        Vector3 P(int i) => m_Positions[i >= m_PositionCount ? i - m_PositionCount : i];
    }

    /// <summary>A triangle wound clockwise seen from the side <paramref name="outward"/> points to.</summary>
    void Tri(int a, int b, int c, Vector3 outward)
    {
        var v = mesh.Vertices;
        var n = Vector3.Cross(v[b].Position - v[a].Position, v[c].Position - v[a].Position);
        if (Vector3.Dot(n, outward) < 0) (b, c) = (c, b);
        mesh.Indices.Add((uint)a); mesh.Indices.Add((uint)b); mesh.Indices.Add((uint)c);
    }

    protected override void OnDestroy() => drawnBy?.Forget(mesh);
}

/// <summary>Unity's TrailRenderer, as far as Bards uses it: a type its renderer loops skip. It draws nothing yet.</summary>
public sealed class TrailRenderer : Renderer
{
    internal override bool CastsShadows { get; set; }
    public float time = 5, widthMultiplier = 1;
    public bool emitting = true;
    public void Clear() { }
}
