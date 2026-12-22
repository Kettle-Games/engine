using System.Numerics;

namespace Kettle.Render;

/// <summary>
/// Kettle's own prop field: many copies of a few prefabs (trees, bushes, rocks) drawn by GPU instancing, for a game
/// without a prop field of its own (Meadow). Each of <see cref="kinds"/> names a prefab; each of
/// <see cref="instances"/> places one copy of a kind (a position in the object's space, a turn, a scale). The terrain's
/// scatter and erase strokes and its woods generator fill it as they fill a game's field (the list saved here is the
/// base they replay over), then call <see cref="Rebuild"/>. A kind's prefab is drawn from its <see cref="Shape"/>s
/// (each part's mesh, colour and place under the prefab's root). The copies' matrices are made again only when the
/// list or the object's place changes: a frame that changes neither allocates nothing.
/// </summary>
public sealed class Props : Renderer, IDrawsMeshes
{
    [Serializable]
    public sealed class Kind
    {
        /// <summary>The name strokes give it ("pine").</summary>
        public string name = "";
        /// <summary>The prefab drawn for it (prefabs/pine.prefab.json).</summary>
        public string prefab = "";
    }

    [Serializable]
    public sealed class Prop
    {
        public int kind;
        public Vector3 position;
        public Quaternion rotation = Quaternion.Identity;
        public float scale = 1;
    }

    public List<Kind> kinds = new();
    public List<Prop> instances = new();
    /// <summary>Whether the copies darken what is behind them from the sun.</summary>
    public bool castShadows = true;
    /// <summary>Copies further from the camera than this (metres) are drawn with simpler meshes (a few sides to a
    /// cone, cylinder or sphere); 0: always the full ones.</summary>
    public float lodDistance = 35;
    /// <summary>Copies further than this (metres) aren't drawn; 0: all of them.</summary>
    public float drawDistance = 250;

    internal override bool CastsShadows { get => castShadows; set => castShadows = value; }

    // a kind's parts: a shape of its prefab, where it sits under the prefab's root
    struct Part
    {
        public int Kind;
        public string Mesh;
        public Matrix4x4 Local;
        public Color Color, Emissive;
        public float Metallic, Roughness;
        public bool Shadows;
        public Matrix4x4[] Worlds;   // one per copy of its kind, in the world
        public int Count;
    }

    Part[] parts = [];
    int partCount;
    int version = -1, built = -2, builtCount = -1;
    Matrix4x4 builtWorld;
    readonly Dictionary<string, int> meshes = new();   // part mesh name → the renderer's index
    object meshesOf;
    Bounds placedBounds;

    /// <summary>The list changed (a stroke placed or took props): its copies are placed again at the next draw.</summary>
    public void Rebuild() => version++;

    private protected override Bounds OwnBounds { get { Place(Matrix4x4.Identity, false); return placedBounds; } }

    // this frame's copies of a part, near and far (grown to the most copies a part has, never shrunk)
    Matrix4x4[] near = [], far = [];

    void IDrawsMeshes.Draw(SceneRenderer renderer, in Matrix4x4 world)
    {
        Place(world, true);
        if (!ReferenceEquals(meshesOf, renderer)) { meshes.Clear(); meshesOf = renderer; }
        var eye = renderer.LodEye;
        float lod2 = lodDistance > 0 ? lodDistance * lodDistance : float.MaxValue;
        float draw2 = drawDistance > 0 ? drawDistance * drawDistance : float.MaxValue;
        for (int i = 0; i < partCount; i++)
        {
            ref var p = ref parts[i];
            if (p.Count == 0) continue;
            if (!meshes.TryGetValue(p.Mesh, out int index)) meshes[p.Mesh] = index = renderer.MeshNamed(p.Mesh);
            if (index < 0) continue;
            if (near.Length < p.Count) { near = new Matrix4x4[p.Worlds.Length]; far = new Matrix4x4[p.Worlds.Length]; }
            var simple = Simple(p.Mesh);
            int n = 0, f = 0;
            for (int c = 0; c < p.Count; c++)
            {
                ref readonly var m = ref p.Worlds[c];
                float d2 = Vector3.DistanceSquared(m.Translation, eye);
                if (d2 > draw2) continue;
                if (d2 > lod2 && simple != null) far[f++] = m; else near[n++] = m;
            }
            bool shadows = castShadows && p.Shadows;
            if (n > 0) renderer.DrawInstancedAt(index, near.AsSpan(0, n), p.Color, p.Emissive, p.Metallic, p.Roughness, shadows);
            if (f > 0) renderer.DrawMeshInstanced(simple, 0, far.AsSpan(0, f), default, p.Color, p.Emissive, p.Metallic, p.Roughness, shadows);
        }
    }

    static readonly Dictionary<string, MeshData> simpler = new();

    /// <summary>A built-in shape's far mesh: a few sides where the full one has 32 (null: the shape is simple already).</summary>
    static MeshData Simple(string mesh)
    {
        lock (simpler)
        {
            if (simpler.TryGetValue(mesh, out var m)) return m;
            m = mesh switch
            {
                "cone" => MeshData.Cone(7),
                "cylinder" => MeshData.Cylinder(6),
                "sphere" => MeshData.Sphere(8, 5),
                "capsule" => MeshData.Capsule(6, 2),
                _ => null,
            };
            return simpler[mesh] = m;
        }
    }

    /// <summary>Each part's copies placed (only when the list, its count or the object's place changed).</summary>
    void Place(in Matrix4x4 world, bool inWorld)
    {
        if (built != version || builtCount != instances.Count || (inWorld && builtWorld != world))
        {
            if (PartsStale()) FindParts();
            built = version; builtCount = instances.Count; builtWorld = world;
            for (int i = 0; i < partCount; i++) parts[i].Count = 0;
            var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
            // copies in squares of the ground, so each instanced group of copies is near each other and culls well
            order.Clear();
            for (int i = 0; i < instances.Count; i++) if (instances[i] != null) order.Add(i);
            order.Sort((a, b) => Cell(instances[a].position).CompareTo(Cell(instances[b].position)));
            foreach (int i in order)
            {
                var c = instances[i];
                var m = Matrix4x4.CreateScale(c.scale <= 0 ? 0 : c.scale) * Matrix4x4.CreateFromQuaternion(c.rotation) * Matrix4x4.CreateTranslation(c.position);
                min = Vector3.Min(min, c.position); max = Vector3.Max(max, c.position);
                for (int k = 0; k < partCount; k++)
                {
                    ref var p = ref parts[k];
                    if (p.Kind != c.kind) continue;
                    if (p.Count == p.Worlds.Length) Array.Resize(ref p.Worlds, Math.Max(16, p.Worlds.Length * 2));
                    p.Worlds[p.Count++] = p.Local * m * (inWorld ? world : Matrix4x4.Identity);
                }
            }
            placedBounds = order.Count == 0 ? default : new Bounds((min + max) / 2, max - min + new Vector3(8, 16, 8));
            if (!inWorld) built = -3;   // the bounds' own pass: placed in the object's space, so the next draw places again
        }
    }

    readonly List<int> order = new();
    static long Cell(Vector3 p) => ((long)MathF.Floor(p.Z / 32) << 32) + (long)MathF.Floor(p.X / 32) + int.MaxValue;

    string[] partsFrom = [];

    bool PartsStale()
    {
        if (partsFrom.Length != kinds.Count) return true;
        for (int i = 0; i < kinds.Count; i++) if (partsFrom[i] != kinds[i]?.prefab) return true;
        return false;
    }

    /// <summary>Each kind's prefab read for its shapes (made again when the kinds change).</summary>
    void FindParts()
    {
        partCount = 0;
        partsFrom = new string[kinds.Count];
        var runtime = scene?.runtime;
        for (int k = 0; k < kinds.Count; k++)
        {
            string path = partsFrom[k] = kinds[k]?.prefab;
            var root = runtime?.Prefab(path);
            if (root == null) continue;
            Matrix4x4.Invert(root.transform.localToWorldMatrix, out var toRoot);
            Walk(root, k, toRoot);
        }
    }

    void Walk(Entity e, int kind, in Matrix4x4 toRoot)
    {
        foreach (var c in e.components)
        {
            if (c is not Shape s || string.IsNullOrEmpty(s.mesh)) continue;
            if (partCount == parts.Length) Array.Resize(ref parts, Math.Max(4, parts.Length * 2));
            parts[partCount++] = new Part
            {
                Kind = kind, Mesh = s.mesh, Local = e.transform.localToWorldMatrix * toRoot,
                Color = s.color, Emissive = s.emissive, Metallic = s.metallic, Roughness = s.roughness, Shadows = s.castShadows,
                Worlds = new Matrix4x4[16],
            };
        }
        foreach (var child in e.children) Walk(child, kind, toRoot);
    }
}
