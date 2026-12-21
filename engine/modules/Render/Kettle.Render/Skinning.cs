using System.Numerics;

namespace Kettle.Render;

/// <summary>How many bones may move each vertex (Unity's SkinQuality). Kettle always uses up to four, the most a
/// glTF or Unity vertex has; the setting is kept for scripts that set it.</summary>
public enum SkinQuality { Auto = 0, Bone1 = 1, Bone2 = 2, Bone4 = 4 }

/// <summary>Unity's per-vertex bone weights (up to four bones; the weights sum to 1).</summary>
public struct BoneWeight
{
    public int boneIndex0, boneIndex1, boneIndex2, boneIndex3;
    public float weight0, weight1, weight2, weight3;
}

/// <summary>
/// Draws a mesh bent by a skeleton (Unity's SkinnedMeshRenderer), skinned on the GPU with up to four bones a vertex.
/// The bones are ordinary objects in the scene: whatever moves their transforms (an <c>Animator</c>, a script,
/// physics) bends the mesh, and the renderer's own transform is ignored, as in Unity.
/// <para>Two ways to give it a mesh:</para>
/// <list type="bullet">
/// <item>Saved: <see cref="model"/> names a model file with a skinned mesh (glTF, or a .kmodel the converter wrote),
/// drawn with the model's materials; its bones are found by name under <see cref="rootBone"/> (or, without one,
/// under this object's topmost parent). A bone that isn't found stays where the model has it.</item>
/// <item>In code: <see cref="sharedMesh"/> (with <c>boneWeights</c> and <c>bindposes</c>) and <see cref="bones"/>, in
/// the same order as the bind poses.</item>
/// </list>
/// </summary>
public sealed class SkinnedMeshRenderer : Renderer
{
    /// <summary>A model file holding a skinned mesh (a path relative to the project, as <see cref="Model.model"/>).</summary>
    public string model;
    /// <summary>Which of the model's skinned meshes, by its node's name (empty: the first one).</summary>
    public string mesh = "";
    /// <summary>Where the bones are looked for, and what Unity's bounds are relative to.</summary>
    public Transform rootBone;
    /// <summary>Multiplies the model's base colours (sRGB).</summary>
    public Color color = Color.white;
    public bool castShadows = true;
    internal override bool CastsShadows { get => castShadows; set => castShadows = value; }

    Mesh shared;
    Transform[] boneList = [];

    /// <summary>A mesh made in code (or by the converter) with bone weights and bind poses; drawn instead of
    /// <see cref="model"/> while set.</summary>
    public Mesh sharedMesh { get => shared; set => shared = value; }

    /// <summary>The bones, in the order of the mesh's bind poses (and of a model skin's joints, when set for a
    /// model). Unity hands out a copy, and so does this.</summary>
    public Transform[] bones
    {
        get => (Transform[])boneList.Clone();
        set { boneList = value == null ? [] : (Transform[])value.Clone(); bonesChanged++; }
    }

    /// <summary>Kept for scripts that set them: Kettle always skins with four bones and always skins what it draws
    /// (culling uses bounds round every bone).</summary>
    public SkinQuality quality { get; set; }
    public bool updateWhenOffscreen { get; set; }
    public bool skinnedMotionVectors { get; set; }

    private protected override Bounds OwnBounds => shared?.bounds ?? default;

    /// <summary>Unity's BakeMesh: the mesh as the bones have it now, in this object's space (positions and normals).</summary>
    public void BakeMesh(Mesh into) => BakeMesh(into, false);

    public void BakeMesh(Mesh into, bool useScale)
    {
        if (into == null) return;
        if (shared == null) { into.Clear(); return; }
        var data = shared.Data;
        var pose = shared.bindposes;
        var palette = new Matrix4x4[pose.Length];
        Matrix4x4.Invert(useScale ? transform.localToWorldMatrix : Matrix4x4.CreateFromQuaternion(transform.rotation) * Matrix4x4.CreateTranslation(transform.position), out var toLocal);
        for (int j = 0; j < pose.Length; j++)
            palette[j] = pose[j] * (j < boneList.Length && boneList[j] != null ? boneList[j].localToWorldMatrix : transform.localToWorldMatrix) * toLocal;
        var positions = new Vector3[data.Vertices.Count];
        var normals = new Vector3[data.Vertices.Count];
        for (int i = 0; i < positions.Length; i++)
        {
            var v = data.Vertices[i];
            var m = data.IsSkinned ? Blend(palette, data.Skin[i]) : Matrix4x4.Identity;
            positions[i] = Vector3.Transform(v.Position, m);
            normals[i] = Vector3.NormalizeSafe(Vector3.TransformNormal(v.Normal, m));
        }
        into.Clear();
        into.vertices = positions;
        into.normals = normals;
        into.uv = shared.uv;
        into.subMeshCount = shared.subMeshCount;
        for (int s = 0; s < shared.subMeshCount; s++) into.SetTriangles(shared.GetTriangles(s), s);
    }

    /// <summary>A vertex's skinning matrix: its bones' matrices mixed by weight (what the vertex shader does).</summary>
    internal static Matrix4x4 Blend(ReadOnlySpan<Matrix4x4> palette, in SkinVertex s)
    {
        static Matrix4x4 At(ReadOnlySpan<Matrix4x4> p, int i) => (uint)i < (uint)p.Length ? p[i] : Matrix4x4.Identity;
        return At(palette, s.Joint0) * s.Weights.X + At(palette, s.Joint1) * s.Weights.Y
             + At(palette, s.Joint2) * s.Weights.Z + At(palette, s.Joint3) * s.Weights.W;
    }

    // what the renderer resolved (one renderer at a time, as for Model)
    internal object resolvedBy, loaded;
    internal int resolvedAt;   // as Model's
    internal string resolvedModel, resolvedMesh;
    internal Transform resolvedRoot;
    internal int part = -1;                  // the model part drawn
    internal Transform[] modelBones = [];    // the model skin's joints, found by name
    internal int bonesChanged, resolvedBonesChanged = -1;
    internal Transform[] BoneList => boneList;

    /// <summary>The object named <paramref name="name"/> at or under <paramref name="t"/> (depth first), or null.</summary>
    internal static Transform FindBone(Transform t, string name)
    {
        if (t == null) return null;
        if (t.entity.name == name) return t;
        var children = t.entity.children;
        for (int i = 0; i < children.Count; i++)
            if (FindBone(children[i].transform, name) is { } found) return found;
        return null;
    }
}
