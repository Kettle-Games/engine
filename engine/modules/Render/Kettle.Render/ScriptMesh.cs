using System.Numerics;
using System.Runtime.InteropServices;

namespace Kettle.Render;

/// <summary>How a mesh's indices are stored in Unity (16 or 32 bits). Kettle's are always 32-bit, so this is kept
/// only for code that sets it.</summary>
public enum IndexFormat { UInt16, UInt32 }

/// <summary>One mesh for <see cref="Mesh.CombineMeshes"/>: which mesh, which of its sub-meshes, and where it goes.</summary>
public struct CombineInstance
{
    public Mesh mesh;
    public int subMeshIndex;
    public Matrix4x4 transform;
}

/// <summary>
/// A mesh made in code, with Unity's API (written from Unity's documentation): vertices, normals, UVs, colours and
/// triangles per sub-mesh. Triangles wind clockwise seen from the front, as in Unity. The renderer gets a
/// <see cref="MeshData"/> built from it when it changes. Kettle's lit shader reads no vertex colour, so each sub-mesh is
/// drawn with its vertices' average colour multiplied into the material's (as the converter does for imported meshes);
/// the colours and UV channels 1 and 2 are kept per vertex too (<see cref="MeshData.Extras"/>) for the shaders that
/// read them (Bards' foliage).
/// </summary>
public sealed class Mesh : Object, ITriangleSource
{
    /// <summary>Kept for code that sets it; Kettle's indices are always 32-bit.</summary>
    public IndexFormat indexFormat;

    Vector3[] positions = [], normalArray = [];
    Vector4[] tangentArray = [];
    Vector2[] uv0 = [];
    Vector4[] channel1 = [], channel2 = [];
    Color[] colorArray = [];
    BoneWeight[] weightArray = [];
    Matrix4x4[] poseArray = [];
    List<int>[] subs = [new()];
    Bounds box;

    readonly MeshData data;
    bool dirty = true;
    int changes;
    Color[] subColors = [Color.white];

    public Mesh() { data = new MeshData("mesh"); }
    Mesh(MeshData adopted) { data = adopted; }

    /// <summary>A mesh asset's Mesh, made from the <see cref="MeshData"/> just read from its file and kept as what the
    /// renderer draws (UVs and tangents turned into Unity's convention in place, as <see cref="Data"/> would build
    /// them): the script's arrays are filled once, and nothing is rebuilt until a script changes the mesh.</summary>
    internal static Mesh Loaded(MeshData d, string name)
    {
        int n = d.Vertices.Count;
        foreach (var i in d.Indices) if (i >= (uint)n) throw new FormatException($"{name}: an index past its {n} vertices");
        d.Skin.Clear(); d.BindPoses.Clear();   // a mesh asset as a script's mesh: rigid (as MeshAsset.From made it)
        var m = new Mesh(d) { name = name };
        m.positions = new Vector3[n]; m.normalArray = new Vector3[n]; m.uv0 = new Vector2[n];
        var tangents = new Vector4[n];
        bool hasTangents = false;
        var verts = CollectionsMarshal.AsSpan(d.Vertices);
        for (int i = 0; i < n; i++)
        {
            ref var v = ref verts[i];
            v.UV.Y = 1 - v.UV.Y;            // V flipped back
            v.Tangent.W = -v.Tangent.W;
            m.positions[i] = v.Position; m.normalArray[i] = v.Normal; m.uv0[i] = v.UV; tangents[i] = v.Tangent;
            hasTangents |= v.Tangent != default;
        }
        if (hasTangents) m.tangentArray = tangents;
        bool hasColours = d.Extras.Count == n && n > 0;
        if (hasColours)
        {
            m.colorArray = new Color[n]; m.channel1 = new Vector4[n]; m.channel2 = new Vector4[n];
            for (int i = 0; i < n; i++)
            {
                var e = d.Extras[i];
                m.colorArray[i] = new Color(e.Color.X, e.Color.Y, e.Color.Z, e.Color.W); m.channel1[i] = e.Uv1; m.channel2[i] = e.Uv2;
            }
        }
        else d.Extras.Clear();
        if (d.SubMeshes.Count == 0) d.SubMeshes.Add(new SubMesh { FirstIndex = 0, IndexCount = d.Indices.Count });
        m.subs = new List<int>[d.SubMeshes.Count];
        m.subColors = new Color[d.SubMeshes.Count];
        for (int s = 0; s < d.SubMeshes.Count; s++)
        {
            var sm = d.SubMeshes[s];
            var list = new List<int>(sm.IndexCount);
            Vector4 sum = default;
            for (int i = 0; i < sm.IndexCount; i++)
            {
                int k = (int)d.Indices[sm.FirstIndex + i];
                list.Add(k);
                if (hasColours) sum += (Vector4)m.colorArray[k];
            }
            m.subs[s] = list;
            m.subColors[s] = hasColours && sm.IndexCount > 0 ? (Color)(sum / sm.IndexCount) : Color.white;
            sm.Material = s;
            d.SubMeshes[s] = sm;
        }
        m.RecalculateBounds();
        if (!hasTangents && n > 0) d.ComputeTangents();
        d.Version++;
        m.dirty = false;
        m.changes = 1;
        return m;
    }

    /// <summary>Takes a mesh asset's fresh copy as its own, in place (its file read again): its arrays, and what the
    /// renderer draws (the data's lists, a new version).</summary>
    internal void Take(Mesh from)
    {
        indexFormat = from.indexFormat; positions = from.positions; normalArray = from.normalArray; tangentArray = from.tangentArray;
        uv0 = from.uv0; channel1 = from.channel1; channel2 = from.channel2; colorArray = from.colorArray; weightArray = from.weightArray;
        poseArray = from.poseArray; subs = from.subs; subColors = from.subColors; box = from.box;
        var d = from.data;
        data.Vertices.Clear(); data.Vertices.AddRange(d.Vertices);
        data.Indices.Clear(); data.Indices.AddRange(d.Indices);
        data.SubMeshes.Clear(); data.SubMeshes.AddRange(d.SubMeshes);
        data.Skin.Clear(); data.Skin.AddRange(d.Skin);
        data.BindPoses.Clear(); data.BindPoses.AddRange(d.BindPoses);
        data.Extras.Clear(); data.Extras.AddRange(d.Extras);
        data.Version++;
        dirty = from.dirty;
        changes++;
    }

    protected override Object Copy()
    {
        var m = new Mesh
        {
            indexFormat = indexFormat, positions = Copy(positions), normalArray = Copy(normalArray), tangentArray = Copy(tangentArray),
            uv0 = Copy(uv0), channel1 = Copy(channel1), channel2 = Copy(channel2), colorArray = Copy(colorArray), box = box, weightArray = Copy(weightArray), poseArray = Copy(poseArray),
        };
        m.subs = new List<int>[subs.Length];
        for (int i = 0; i < subs.Length; i++) m.subs[i] = new List<int>(subs[i]);
        return m;
    }

    public int vertexCount => positions.Length;
    /// <summary>Kettle keeps every mesh's data: always true.</summary>
    public bool isReadable => true;

    // Unity's getters hand out copies, and so do these; the setters copy into the arrays already held when the length
    // is the same (Bards rewrites cloth and hair every frame: no allocation then)
    public Vector3[] vertices { get => (Vector3[])positions.Clone(); set { positions = Into(positions, value); Touch(); } }
    public Vector3[] normals { get => (Vector3[])normalArray.Clone(); set { normalArray = Into(normalArray, value); Touch(); } }
    public Vector4[] tangents { get => (Vector4[])tangentArray.Clone(); set { tangentArray = Into(tangentArray, value); Touch(); } }
    public Vector2[] uv { get => (Vector2[])uv0.Clone(); set { uv0 = Into(uv0, value); Touch(); } }
    /// <summary>UV channel 1 (Unity's second; the first two numbers of <see cref="SetUVs(int, List{Vector4})"/>'s).</summary>
    public Vector2[] uv2 { get => Two(channel1); set { channel1 = Four(value); Touch(); } }
    /// <summary>UV channel 2 (Unity's third).</summary>
    public Vector2[] uv3 { get => Two(channel2); set { channel2 = Four(value); Touch(); } }
    public Color[] colors { get => (Color[])colorArray.Clone(); set { colorArray = Into(colorArray, value); Touch(); } }

    /// <summary>Each vertex's bones and weights, for a <see cref="SkinnedMeshRenderer"/> (one per vertex).</summary>
    public BoneWeight[] boneWeights { get => (BoneWeight[])weightArray.Clone(); set { weightArray = Into(weightArray, value); Touch(); } }

    /// <summary>Each bone's matrix from the mesh's space into the bone's at the pose the mesh was modelled in, in
    /// Kettle's row-vector (System.Numerics) order: the transpose of how Unity prints it. Indexed as the renderer's
    /// <see cref="SkinnedMeshRenderer.bones"/>.</summary>
    public Matrix4x4[] bindposes { get => (Matrix4x4[])poseArray.Clone(); set { poseArray = Into(poseArray, value); Touch(); } }

    public void GetBoneWeights(List<BoneWeight> into) { into.Clear(); into.AddRange(weightArray); }
    public void GetBindposes(List<Matrix4x4> into) { into.Clear(); into.AddRange(poseArray); }
    public void SetBoneWeights(BoneWeight[] weights) => boneWeights = weights;
    public void SetBindposes(Matrix4x4[] poses) => bindposes = poses;

    public Color32[] colors32
    {
        get { var c = new Color32[colorArray.Length]; for (int i = 0; i < c.Length; i++) c[i] = colorArray[i]; return c; }
        set { colorArray = new Color[value?.Length ?? 0]; for (int i = 0; i < colorArray.Length; i++) colorArray[i] = value[i]; Touch(); }
    }

    /// <summary>Every sub-mesh's triangles, one after another. Setting it leaves one sub-mesh.</summary>
    public int[] triangles
    {
        get { var all = new List<int>(); foreach (var s in subs) all.AddRange(s); return all.ToArray(); }
        set { subs = [new List<int>(value ?? [])]; RecalculateBounds(); Touch(); }
    }

    public int subMeshCount
    {
        get => subs.Length;
        set
        {
            if (value < 0) throw new ArgumentOutOfRangeException(nameof(value));
            int old = subs.Length;
            Array.Resize(ref subs, value);
            for (int i = old; i < value; i++) subs[i] = new List<int>();
            Touch();
        }
    }

    void Touch() { dirty = true; changes++; }

    int ITriangleSource.TriangleVersion => changes;

    /// <summary>Every sub-mesh's triangles over the vertices (for a physics mesh collider).</summary>
    void ITriangleSource.GetTriangles(List<Vector3> into, List<int> indices)
    {
        into.AddRange(positions);
        foreach (var sub in subs) indices.AddRange(sub);
    }

    public Bounds bounds { get => box; set => box = value; }

    public void SetVertices(List<Vector3> list) { positions = Fill(positions, list); Touch(); }
    public void SetVertices(Vector3[] array) => vertices = array;
    public void SetNormals(List<Vector3> list) { normalArray = Fill(normalArray, list); Touch(); }
    public void SetNormals(Vector3[] array) => normals = array;
    public void SetTangents(List<Vector4> list) { tangentArray = Fill(tangentArray, list); Touch(); }
    public void SetTangents(Vector4[] array) => tangents = array;
    public void SetColors(List<Color> list) { colorArray = Fill(colorArray, list); Touch(); }
    public void SetColors(Color[] array) => colors = array;

    /// <summary>UV channel 0 is drawn with; channels 1 and 2 are kept for the shaders that read them (Bards'
    /// foliage: a leaf card's centre and corner); the others are taken and dropped.</summary>
    public void SetUVs(int channel, List<Vector2> list)
    {
        if (channel == 0) uv0 = Fill(uv0, list);
        else SetChannel(channel, list?.Count ?? 0, i => new Vector4(list[i], 0, 0));
        Touch();
    }
    public void SetUVs(int channel, Vector2[] array) => SetUVs(channel, array == null ? null : new List<Vector2>(array));
    public void SetUVs(int channel, List<Vector3> list)
    {
        if (channel == 0) { uv0 = new Vector2[list?.Count ?? 0]; for (int i = 0; i < uv0.Length; i++) uv0[i] = new Vector2(list[i].X, list[i].Y); }
        else SetChannel(channel, list?.Count ?? 0, i => new Vector4(list[i], 0));
        Touch();
    }
    public void SetUVs(int channel, List<Vector4> list)
    {
        if (channel == 0) { uv0 = new Vector2[list?.Count ?? 0]; for (int i = 0; i < uv0.Length; i++) uv0[i] = new Vector2(list[i].X, list[i].Y); }
        else SetChannel(channel, list?.Count ?? 0, i => list[i]);
        Touch();
    }

    void SetChannel(int channel, int count, Func<int, Vector4> at)
    {
        if (channel != 1 && channel != 2) return;
        var into = new Vector4[count];
        for (int i = 0; i < count; i++) into[i] = at(i);
        if (channel == 1) channel1 = into; else channel2 = into;
    }

    static Vector2[] Two(Vector4[] a) { var r = new Vector2[a.Length]; for (int i = 0; i < a.Length; i++) r[i] = new Vector2(a[i].X, a[i].Y); return r; }
    static Vector4[] Four(Vector2[] a) { var r = new Vector4[a?.Length ?? 0]; for (int i = 0; i < r.Length; i++) r[i] = new Vector4(a[i], 0, 0); return r; }

    public void SetTriangles(int[] indices, int submesh, bool calculateBounds = true, int baseVertex = 0)
        => SetTriangles((IReadOnlyList<int>)(indices ?? []), submesh, calculateBounds, baseVertex);
    public void SetTriangles(List<int> indices, int submesh, bool calculateBounds = true, int baseVertex = 0)
        => SetTriangles((IReadOnlyList<int>)(indices ?? []), submesh, calculateBounds, baseVertex);

    void SetTriangles(IReadOnlyList<int> indices, int submesh, bool calculateBounds, int baseVertex)
    {
        if ((uint)submesh >= (uint)subs.Length) throw new IndexOutOfRangeException($"sub-mesh {submesh} of {subs.Length}");
        var s = subs[submesh];
        s.Clear();
        for (int i = 0; i < indices.Count; i++) s.Add(indices[i] + baseVertex);
        if (calculateBounds) RecalculateBounds();
        Touch();
    }

    /// <summary>Indices of a sub-mesh. Kettle draws triangles: other topologies are kept (and read back) but not
    /// drawn as lines or points yet.</summary>
    public void SetIndices(int[] indices, MeshTopology topology, int submesh, bool calculateBounds = true, int baseVertex = 0)
        => SetIndices((IReadOnlyList<int>)(indices ?? []), topology, submesh, calculateBounds, baseVertex);
    public void SetIndices(List<int> indices, MeshTopology topology, int submesh, bool calculateBounds = true, int baseVertex = 0)
        => SetIndices((IReadOnlyList<int>)(indices ?? []), topology, submesh, calculateBounds, baseVertex);

    void SetIndices(IReadOnlyList<int> indices, MeshTopology topology, int submesh, bool calculateBounds, int baseVertex)
    {
        if (topology == MeshTopology.Quads)
        {
            // each quad as two triangles
            var tris = new List<int>(indices.Count / 4 * 6);
            for (int i = 0; i + 3 < indices.Count; i += 4)
                tris.AddRange(new[] { indices[i], indices[i + 1], indices[i + 2], indices[i], indices[i + 2], indices[i + 3] });
            indices = tris;
        }
        else if (topology != MeshTopology.Triangles) NotTriangles(topology);
        while (subs.Length <= submesh) subs = [.. subs, new()];
        if (topology == MeshTopology.Triangles || topology == MeshTopology.Quads) { SetTriangles(indices, submesh, calculateBounds, baseVertex); topologies[submesh & 63] = topology; return; }
        var s = subs[submesh];
        s.Clear();
        topologies[submesh & 63] = topology;
        Touch();
    }

    readonly MeshTopology[] topologies = new MeshTopology[64];
    public MeshTopology GetTopology(int submesh) => topologies[submesh & 63];

    static readonly HashSet<MeshTopology> warned = new();
    static void NotTriangles(MeshTopology t) { lock (warned) if (warned.Add(t)) Log.Info($"not yet: meshes of {t} (drawn as nothing)"); }

    public int[] GetTriangles(int submesh) => subs[submesh].ToArray();
    public int[] GetIndices(int submesh) => subs[submesh].ToArray();
    public uint GetIndexCount(int submesh) => (uint)subs[submesh].Count;

    /// <summary>Empties the mesh (Unity keeps the vertex layout; there is only one here).</summary>
    public void Clear(bool keepVertexLayout = true)
    {
        positions = []; normalArray = []; tangentArray = []; uv0 = []; channel1 = []; channel2 = []; colorArray = []; weightArray = []; poseArray = [];
        subs = [new()];
        box = default;
        Touch();
    }

    /// <summary>Normals from the triangles: each vertex takes the area-weighted sum of its faces' normals.</summary>
    public void RecalculateNormals()
    {
        var n = normalArray.Length == positions.Length ? normalArray : new Vector3[positions.Length];
        Array.Clear(n);
        foreach (var s in subs)
            for (int t = 0; t + 2 < s.Count; t += 3)
            {
                int a = s[t], b = s[t + 1], c = s[t + 2];
                if ((uint)a >= n.Length || (uint)b >= n.Length || (uint)c >= n.Length) continue;
                var face = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
                n[a] += face; n[b] += face; n[c] += face;
            }
        for (int i = 0; i < n.Length; i++) n[i] = Vector3.NormalizeSafe(n[i]);
        normalArray = n;
        Touch();
    }

    public void RecalculateBounds()
    {
        if (positions.Length == 0) { box = default; return; }
        var min = positions[0]; var max = positions[0];
        foreach (var p in positions) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
        box = new Bounds((min + max) * 0.5f, max - min);
    }

    /// <summary>Tangents are made from the UVs when the mesh is drawn, so this only asks for that.</summary>
    public void RecalculateTangents() { tangentArray = []; Touch(); }
    public void MarkDynamic() { }
    public void UploadMeshData(bool markNoLongerReadable) { }
    public void Optimize() { }

    /// <summary>Joins meshes into this one, transformed by each one's matrix when useMatrices is true; one sub-mesh per
    /// instance unless mergeSubMeshes.</summary>
    public void CombineMeshes(CombineInstance[] combine, bool mergeSubMeshes = true, bool useMatrices = true)
    {
        var pos = new List<Vector3>(); var nor = new List<Vector3>(); var uvs = new List<Vector2>(); var col = new List<Color>();
        var tris = new List<List<int>>();
        bool anyNormals = false, anyColours = false, anyUvs = false;
        foreach (var ci in combine) if (ci.mesh != null)
            {
                anyNormals |= ci.mesh.normalArray.Length > 0; anyColours |= ci.mesh.colorArray.Length > 0; anyUvs |= ci.mesh.uv0.Length > 0;
            }
        foreach (var ci in combine)
        {
            var m = ci.mesh;
            if (m == null || (uint)ci.subMeshIndex >= (uint)m.subs.Length) continue;
            var matrix = useMatrices ? ci.transform : Matrix4x4.Identity;
            int first = pos.Count;
            for (int i = 0; i < m.positions.Length; i++)
            {
                pos.Add(Vector3.Transform(m.positions[i], matrix));
                if (anyNormals) nor.Add(i < m.normalArray.Length ? Vector3.NormalizeSafe(Vector3.TransformNormal(m.normalArray[i], matrix)) : Vector3.UnitY);
                if (anyUvs) uvs.Add(i < m.uv0.Length ? m.uv0[i] : default);
                if (anyColours) col.Add(i < m.colorArray.Length ? m.colorArray[i] : Color.white);
            }
            if (!mergeSubMeshes || tris.Count == 0) tris.Add(new List<int>());
            var target = tris[^1];
            foreach (int index in m.subs[ci.subMeshIndex]) target.Add(index + first);
        }
        positions = pos.ToArray(); normalArray = nor.ToArray(); uv0 = uvs.ToArray(); colorArray = col.ToArray(); tangentArray = [];
        subs = tris.Count > 0 ? tris.ToArray() : [new()];
        RecalculateBounds();
        Touch();
    }

    /// <summary>What the renderer draws, rebuilt when the mesh changed (into the same lists, so a mesh changed every
    /// frame doesn't allocate once they're big enough).</summary>
    public MeshData Data
    {
        get
        {
            if (!dirty) return data;
            dirty = false;
            data.Vertices.Clear(); data.Indices.Clear(); data.SubMeshes.Clear(); data.Skin.Clear(); data.BindPoses.Clear(); data.Extras.Clear();
            bool hasNormals = normalArray.Length == positions.Length, hasUv = uv0.Length == positions.Length;
            bool hasTangents = tangentArray.Length == positions.Length;
            for (int i = 0; i < positions.Length; i++)
                data.Vertices.Add(new Vertex(positions[i], hasNormals ? normalArray[i] : Vector3.UnitY, hasUv ? uv0[i] : default)
                {
                    Tangent = hasTangents ? tangentArray[i] : default,
                });
            bool hasColours = colorArray.Length == positions.Length, hasUv1 = channel1.Length == positions.Length, hasUv2 = channel2.Length == positions.Length;
            if (positions.Length > 0 && (hasColours || hasUv1 || hasUv2))
                for (int i = 0; i < positions.Length; i++)
                    data.Extras.Add(new VertexExtra
                    {
                        Color = hasColours ? (Vector4)colorArray[i] : Vector4.One,
                        Uv1 = hasUv1 ? channel1[i] : default, Uv2 = hasUv2 ? channel2[i] : default,
                    });
            if (weightArray.Length == positions.Length && positions.Length > 0)
            {
                // weights normalized, bones beyond the bind poses dropped (they would read past the frame's bones)
                int bones = poseArray.Length;
                foreach (var w in weightArray)
                {
                    var wv = new Vector4(Ok(w.boneIndex0) ? w.weight0 : 0, Ok(w.boneIndex1) ? w.weight1 : 0, Ok(w.boneIndex2) ? w.weight2 : 0, Ok(w.boneIndex3) ? w.weight3 : 0);
                    float sum = wv.X + wv.Y + wv.Z + wv.W;
                    data.Skin.Add(new SkinVertex
                    {
                        Joint0 = J(w.boneIndex0), Joint1 = J(w.boneIndex1), Joint2 = J(w.boneIndex2), Joint3 = J(w.boneIndex3),
                        Weights = sum > 1e-6f ? wv / sum : Vector4.UnitX,
                    });
                }
                data.BindPoses.AddRange(poseArray);
                bool Ok(int b) => b >= 0 && b < bones;
                ushort J(int b) => Ok(b) ? (ushort)b : (ushort)0;
            }
            if (subColors.Length != subs.Length) subColors = new Color[subs.Length];
            for (int s = 0; s < subs.Length; s++)
            {
                int first = data.Indices.Count;
                Vector4 sum = default; int count = 0;
                var list = subs[s];
                for (int t = 0; t + 2 < list.Count; t += 3)
                {
                    int a = list[t], b = list[t + 1], c = list[t + 2];
                    if ((uint)a >= positions.Length || (uint)b >= positions.Length || (uint)c >= positions.Length) continue;
                    data.Indices.Add((uint)a); data.Indices.Add((uint)b); data.Indices.Add((uint)c);
                    if (hasColours)
                    {
                        sum += (Vector4)colorArray[a] + (Vector4)colorArray[b] + (Vector4)colorArray[c];
                        count += 3;
                    }
                }
                subColors[s] = count > 0 ? (Color)(sum / count) : Color.white;
                data.SubMeshes.Add(new SubMesh { FirstIndex = first, IndexCount = data.Indices.Count - first, Material = s });
            }
            if (!hasTangents && hasUv) data.ComputeTangents();
            data.Version++;
            return data;
        }
    }

    /// <summary>A sub-mesh's average vertex colour (white without colours), as of the last <see cref="Data"/>.</summary>
    public Color SubMeshColor(int submesh) => (uint)submesh < (uint)subColors.Length ? subColors[submesh] : Color.white;

    public override string ToString() => $"{name} (Mesh)";

    static T[] Copy<T>(T[] a) => a == null ? [] : (T[])a.Clone();

    static T[] Into<T>(T[] into, T[] value)
    {
        if (value == null) return [];
        if (into.Length != value.Length) return (T[])value.Clone();
        Array.Copy(value, into, value.Length);
        return into;
    }

    static T[] Fill<T>(T[] into, List<T> list)
    {
        int n = list?.Count ?? 0;
        if (into.Length != n) into = new T[n];
        list?.CopyTo(into);
        return into;
    }
}

/// <summary>Holds the mesh an object draws (Unity's MeshFilter): a <see cref="MeshRenderer"/> on the same object draws it.</summary>
public sealed class MeshFilter : Behaviour
{
    Mesh shared;

    public Mesh sharedMesh { get => shared; set => shared = value; }
    /// <summary>Unity copies an asset mesh the first time this is read; meshes here are all made in code, so it is the
    /// same mesh as <see cref="sharedMesh"/>.</summary>
    public Mesh mesh { get => shared ??= new Mesh(); set => shared = value; }
}

public enum MeshTopology { Triangles = 0, Quads = 2, Lines = 3, LineStrip = 4, Points = 5 }
