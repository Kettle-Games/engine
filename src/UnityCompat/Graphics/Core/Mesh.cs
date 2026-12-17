using UnityEngine;
using System;
using System.Collections.Generic;
using Kettle;
using Kettle.Compat;
using UnityEngine.Rendering;

namespace UnityEngine.Rendering
{
    public struct SubMeshDescriptor
    {
        public Bounds bounds { get; set; }
        public MeshTopology topology { get; set; }
        public int indexStart { get; set; }
        public int indexCount { get; set; }
        public int baseVertex { get; set; }
        public int firstVertex { get; set; }
        public int vertexCount { get; set; }
        public SubMeshDescriptor(int indexStart, int indexCount, MeshTopology topology = MeshTopology.Triangles)
        {
            this.indexStart = indexStart; this.indexCount = indexCount; this.topology = topology;
            bounds = default; baseVertex = 0; firstVertex = 0; vertexCount = 0;
        }
        public override string ToString() => $"(topo={topology} indices={indexStart},{indexCount} vertices={firstVertex},{vertexCount} basevtx={baseVertex} bounds={bounds})";
    }

    public struct VertexAttributeDescriptor
    {
        public VertexAttribute attribute { get; set; }
        public VertexAttributeFormat format { get; set; }
        public int dimension { get; set; }
        public int stream { get; set; }
        public VertexAttributeDescriptor(VertexAttribute attribute = VertexAttribute.Position, VertexAttributeFormat format = VertexAttributeFormat.Float32, int dimension = 3, int stream = 0)
        { this.attribute = attribute; this.format = format; this.dimension = dimension; this.stream = stream; }
    }
}

namespace UnityEngine
{
    public struct BoneWeight : IEquatable<BoneWeight>
    {
        public float weight0 { get; set; }
        public float weight1 { get; set; }
        public float weight2 { get; set; }
        public float weight3 { get; set; }
        public int boneIndex0 { get; set; }
        public int boneIndex1 { get; set; }
        public int boneIndex2 { get; set; }
        public int boneIndex3 { get; set; }
        public bool Equals(BoneWeight o) => weight0 == o.weight0 && weight1 == o.weight1 && weight2 == o.weight2 && weight3 == o.weight3
            && boneIndex0 == o.boneIndex0 && boneIndex1 == o.boneIndex1 && boneIndex2 == o.boneIndex2 && boneIndex3 == o.boneIndex3;
        public override bool Equals(object o) => o is BoneWeight b && Equals(b);
        public override int GetHashCode() => HashCode.Combine(boneIndex0, boneIndex1, weight0, weight1);
        public static bool operator ==(BoneWeight a, BoneWeight b) => a.Equals(b);
        public static bool operator !=(BoneWeight a, BoneWeight b) => !a.Equals(b);
    }

    public struct BoneWeight1 { public float weight { get; set; } public int boneIndex { get; set; } }

    public struct CombineInstance
    {
        public Mesh mesh { get; set; }
        public int subMeshIndex { get; set; }
        public Matrix4x4 transform { get; set; }
        public Vector4 lightmapScaleOffset { get; set; }
        public Vector4 realtimeLightmapScaleOffset { get; set; }
    }

    /// <summary>A mesh kept on the CPU: positions, normals, tangents, colors, uv0..7 (as Vector4 with a per-channel dimension),
    /// bone weights and bind poses, one index list split into submeshes. <see cref="version"/> bumps on every change;
    /// <see cref="RendererData"/> is the renderer's GPU cache. Use the span accessors (no allocation) from engine code.</summary>
    public sealed partial class Mesh : Object
    {
        const int UvChannels = 8;
        int vertexCountValue;
        Vector3[] positions = Array.Empty<Vector3>();
        Vector3[] normalsData;
        Vector4[] tangentsData;
        Color[] colorsData;
        readonly Vector4[][] uvData = new Vector4[UvChannels][];
        readonly int[] uvDim = new int[UvChannels];
        BoneWeight[] boneWeightsData;
        Matrix4x4[] bindposesData = Array.Empty<Matrix4x4>();
        int[] indices = Array.Empty<int>();
        int indexCountValue;
        readonly List<SubMeshDescriptor> subMeshes = new List<SubMeshDescriptor> { new SubMeshDescriptor(0, 0) };
        Bounds boundsValue;
        IndexFormat indexFormatValue = IndexFormat.UInt16;
        bool readable = true;
        bool dynamic;

        /// <summary>Bumped on any change to vertices, indices, submeshes or bounds.</summary>
        public int version;
        /// <summary>Bumped only when the vertex/index data changes (not bounds or flags).</summary>
        public int dataVersion;
        /// <summary>The renderer's GPU-side cache for this mesh.</summary>
        public object RendererData;
        /// <summary>The physics engine's cache (MeshCollider cooking), keyed on <see cref="dataVersion"/>.</summary>
        public object PhysicsData;

        public Mesh() { ObjectRegistry.Register(this); }
        internal Mesh(bool register) { if (register) ObjectRegistry.Register(this); }

        void Changed() { version++; dataVersion++; }

        // ---- engine-side, allocation-free access ----
        public ReadOnlySpan<Vector3> Positions => new ReadOnlySpan<Vector3>(positions, 0, vertexCountValue);
        public ReadOnlySpan<Vector3> Normals => normalsData != null ? new ReadOnlySpan<Vector3>(normalsData, 0, vertexCountValue) : default;
        public ReadOnlySpan<Vector4> Tangents => tangentsData != null ? new ReadOnlySpan<Vector4>(tangentsData, 0, vertexCountValue) : default;
        public ReadOnlySpan<Color> Colors => colorsData != null ? new ReadOnlySpan<Color>(colorsData, 0, vertexCountValue) : default;
        public ReadOnlySpan<Vector4> UV(int channel) => uvData[channel] != null ? new ReadOnlySpan<Vector4>(uvData[channel], 0, vertexCountValue) : default;
        /// <summary>Components (2..4) the uv channel was set with; 0 when it's absent.</summary>
        public int UVDimension(int channel) => uvDim[channel];
        public ReadOnlySpan<BoneWeight> BoneWeights => boneWeightsData != null ? new ReadOnlySpan<BoneWeight>(boneWeightsData, 0, vertexCountValue) : default;
        public ReadOnlySpan<Matrix4x4> BindPoses => bindposesData;
        public ReadOnlySpan<int> Indices => new ReadOnlySpan<int>(indices, 0, indexCountValue);
        public int IndexCount => indexCountValue;
        public bool HasNormals => normalsData != null;
        public bool HasTangents => tangentsData != null;
        public bool HasColors => colorsData != null;
        public bool HasBoneWeights => boneWeightsData != null;
        public SubMeshDescriptor SubMesh(int i) => subMeshes[i];
        public bool IsDynamic => dynamic;

        // ---- storage helpers ----
        static void Ensure<T>(ref T[] a, int n, bool keep = true)
        {
            if (a == null) { a = new T[Math.Max(n, 4)]; return; }
            if (a.Length >= n) return;
            var na = new T[Math.Max(n, a.Length * 2)];
            if (keep) Array.Copy(a, na, a.Length);
            a = na;
        }
        void ResizeVertices(int n)
        {
            if (n == vertexCountValue) return;
            Ensure(ref positions, n);
            if (normalsData != null) Ensure(ref normalsData, n);
            if (tangentsData != null) Ensure(ref tangentsData, n);
            if (colorsData != null) Ensure(ref colorsData, n);
            for (int c = 0; c < UvChannels; c++) if (uvData[c] != null) Ensure(ref uvData[c], n);
            if (boneWeightsData != null) Ensure(ref boneWeightsData, n);
            if (n > vertexCountValue)
            {
                Array.Clear(positions, vertexCountValue, n - vertexCountValue);
                if (normalsData != null) Array.Clear(normalsData, vertexCountValue, n - vertexCountValue);
                if (tangentsData != null) Array.Clear(tangentsData, vertexCountValue, n - vertexCountValue);
                if (colorsData != null) Array.Clear(colorsData, vertexCountValue, n - vertexCountValue);
                for (int c = 0; c < UvChannels; c++) if (uvData[c] != null) Array.Clear(uvData[c], vertexCountValue, n - vertexCountValue);
                if (boneWeightsData != null) Array.Clear(boneWeightsData, vertexCountValue, n - vertexCountValue);
            }
            vertexCountValue = n;
        }
        static T[] CopyOut<T>(T[] a, int n) { if (a == null) return Array.Empty<T>(); var r = new T[n]; Array.Copy(a, r, n); return r; }
        static void CopyOut<T>(T[] a, int n, List<T> dst) { dst.Clear(); if (a == null) return; for (int i = 0; i < n; i++) dst.Add(a[i]); }

        bool VertexCountOk(int n, string what)
        {
            if (n == vertexCountValue) return true;
            Debug.LogError($"Mesh.{what}: the supplied array ({n}) needs to be the same size as Mesh.vertices ({vertexCountValue}).");
            return false;
        }

        // ---- vertices ----
        public int vertexCount => vertexCountValue;
        public Vector3[] vertices
        {
            get => CopyOut(positions, vertexCountValue);
            set { SetVertices(value); }
        }
        public void SetVertices(Vector3[] inVertices) => SetVertices(inVertices, 0, inVertices?.Length ?? 0);
        public void SetVertices(Vector3[] inVertices, int start, int length, MeshUpdateFlags flags = MeshUpdateFlags.Default)
        {
            int n = inVertices == null ? 0 : length;
            ResizeVertices(n);
            if (n > 0) Array.Copy(inVertices, start, positions, 0, n);
            Changed();
        }
        public void SetVertices(List<Vector3> inVertices) => SetVertices(inVertices, 0, inVertices?.Count ?? 0);
        public void SetVertices(List<Vector3> inVertices, int start, int length, MeshUpdateFlags flags = MeshUpdateFlags.Default)
        {
            int n = inVertices == null ? 0 : length;
            ResizeVertices(n);
            for (int i = 0; i < n; i++) positions[i] = inVertices[start + i];
            Changed();
        }
        public void SetVertices(ReadOnlySpan<Vector3> inVertices)
        {
            ResizeVertices(inVertices.Length);
            inVertices.CopyTo(positions);
            Changed();
        }
        public void GetVertices(List<Vector3> vertices) => CopyOut(positions, vertexCountValue, vertices);

        // ---- normals ----
        public Vector3[] normals { get => CopyOut(normalsData, normalsData != null ? vertexCountValue : 0); set => SetNormals(value); }
        public void SetNormals(Vector3[] inNormals) => SetNormals(inNormals, 0, inNormals?.Length ?? 0);
        public void SetNormals(Vector3[] inNormals, int start, int length, MeshUpdateFlags flags = MeshUpdateFlags.Default)
        {
            if (inNormals == null || length == 0) { normalsData = null; Changed(); return; }
            if (!VertexCountOk(length, "normals")) return;
            Ensure(ref normalsData, vertexCountValue, false);
            Array.Copy(inNormals, start, normalsData, 0, length);
            Changed();
        }
        public void SetNormals(List<Vector3> inNormals) => SetNormals(inNormals, 0, inNormals?.Count ?? 0);
        public void SetNormals(List<Vector3> inNormals, int start, int length, MeshUpdateFlags flags = MeshUpdateFlags.Default)
        {
            if (inNormals == null || length == 0) { normalsData = null; Changed(); return; }
            if (!VertexCountOk(length, "normals")) return;
            Ensure(ref normalsData, vertexCountValue, false);
            for (int i = 0; i < length; i++) normalsData[i] = inNormals[start + i];
            Changed();
        }
        public void GetNormals(List<Vector3> normals) => CopyOut(normalsData, normalsData != null ? vertexCountValue : 0, normals);

        // ---- tangents ----
        public Vector4[] tangents { get => CopyOut(tangentsData, tangentsData != null ? vertexCountValue : 0); set => SetTangents(value); }
        public void SetTangents(Vector4[] inTangents) => SetTangents(inTangents, 0, inTangents?.Length ?? 0);
        public void SetTangents(Vector4[] inTangents, int start, int length, MeshUpdateFlags flags = MeshUpdateFlags.Default)
        {
            if (inTangents == null || length == 0) { tangentsData = null; Changed(); return; }
            if (!VertexCountOk(length, "tangents")) return;
            Ensure(ref tangentsData, vertexCountValue, false);
            Array.Copy(inTangents, start, tangentsData, 0, length);
            Changed();
        }
        public void SetTangents(List<Vector4> inTangents) => SetTangents(inTangents?.ToArray());
        public void GetTangents(List<Vector4> tangents) => CopyOut(tangentsData, tangentsData != null ? vertexCountValue : 0, tangents);

        // ---- colors ----
        public Color[] colors { get => CopyOut(colorsData, colorsData != null ? vertexCountValue : 0); set => SetColors(value); }
        public Color32[] colors32
        {
            get
            {
                if (colorsData == null) return Array.Empty<Color32>();
                var r = new Color32[vertexCountValue];
                for (int i = 0; i < r.Length; i++) r[i] = colorsData[i];
                return r;
            }
            set => SetColors(value);
        }
        public void SetColors(Color[] inColors) => SetColors(inColors, 0, inColors?.Length ?? 0);
        public void SetColors(Color[] inColors, int start, int length, MeshUpdateFlags flags = MeshUpdateFlags.Default)
        {
            if (inColors == null || length == 0) { colorsData = null; Changed(); return; }
            if (!VertexCountOk(length, "colors")) return;
            Ensure(ref colorsData, vertexCountValue, false);
            Array.Copy(inColors, start, colorsData, 0, length);
            Changed();
        }
        public void SetColors(List<Color> inColors) => SetColors(inColors, 0, inColors?.Count ?? 0);
        public void SetColors(List<Color> inColors, int start, int length, MeshUpdateFlags flags = MeshUpdateFlags.Default)
        {
            if (inColors == null || length == 0) { colorsData = null; Changed(); return; }
            if (!VertexCountOk(length, "colors")) return;
            Ensure(ref colorsData, vertexCountValue, false);
            for (int i = 0; i < length; i++) colorsData[i] = inColors[start + i];
            Changed();
        }
        public void SetColors(Color32[] inColors) => SetColors(inColors, 0, inColors?.Length ?? 0);
        public void SetColors(Color32[] inColors, int start, int length, MeshUpdateFlags flags = MeshUpdateFlags.Default)
        {
            if (inColors == null || length == 0) { colorsData = null; Changed(); return; }
            if (!VertexCountOk(length, "colors32")) return;
            Ensure(ref colorsData, vertexCountValue, false);
            for (int i = 0; i < length; i++) colorsData[i] = inColors[start + i];
            Changed();
        }
        public void SetColors(List<Color32> inColors) => SetColors(inColors, 0, inColors?.Count ?? 0);
        public void SetColors(List<Color32> inColors, int start, int length, MeshUpdateFlags flags = MeshUpdateFlags.Default)
        {
            if (inColors == null || length == 0) { colorsData = null; Changed(); return; }
            if (!VertexCountOk(length, "colors32")) return;
            Ensure(ref colorsData, vertexCountValue, false);
            for (int i = 0; i < length; i++) colorsData[i] = inColors[start + i];
            Changed();
        }
        public void GetColors(List<Color> colors) => CopyOut(colorsData, colorsData != null ? vertexCountValue : 0, colors);
        public void GetColors(List<Color32> colors)
        {
            colors.Clear();
            if (colorsData != null) for (int i = 0; i < vertexCountValue; i++) colors.Add(colorsData[i]);
        }

        // ---- uvs ----
        Vector2[] GetUV2(int ch)
        {
            var d = uvData[ch];
            if (d == null) return Array.Empty<Vector2>();
            var r = new Vector2[vertexCountValue];
            for (int i = 0; i < r.Length; i++) r[i] = new Vector2(d[i].x, d[i].y);
            return r;
        }
        public Vector2[] uv { get => GetUV2(0); set => SetUVs(0, value); }
        public Vector2[] uv2 { get => GetUV2(1); set => SetUVs(1, value); }
        public Vector2[] uv3 { get => GetUV2(2); set => SetUVs(2, value); }
        public Vector2[] uv4 { get => GetUV2(3); set => SetUVs(3, value); }
        public Vector2[] uv5 { get => GetUV2(4); set => SetUVs(4, value); }
        public Vector2[] uv6 { get => GetUV2(5); set => SetUVs(5, value); }
        public Vector2[] uv7 { get => GetUV2(6); set => SetUVs(6, value); }
        public Vector2[] uv8 { get => GetUV2(7); set => SetUVs(7, value); }

        bool BeginUV(int channel, int length, int dim)
        {
            if ((uint)channel >= UvChannels) { Debug.LogError("Mesh.SetUVs: channel out of range"); return false; }
            if (length == 0) { uvData[channel] = null; uvDim[channel] = 0; Changed(); return false; }
            if (!VertexCountOk(length, "uv")) return false;
            Ensure(ref uvData[channel], vertexCountValue, false);
            uvDim[channel] = dim;
            return true;
        }
        public void SetUVs(int channel, Vector2[] uvs) => SetUVs(channel, uvs, 0, uvs?.Length ?? 0);
        public void SetUVs(int channel, Vector2[] uvs, int start, int length, MeshUpdateFlags flags = MeshUpdateFlags.Default)
        {
            if (!BeginUV(channel, uvs == null ? 0 : length, 2)) return;
            var d = uvData[channel];
            for (int i = 0; i < length; i++) { var v = uvs[start + i]; d[i] = new Vector4(v.x, v.y, 0, 0); }
            Changed();
        }
        public void SetUVs(int channel, Vector3[] uvs) => SetUVs(channel, uvs, 0, uvs?.Length ?? 0);
        public void SetUVs(int channel, Vector3[] uvs, int start, int length, MeshUpdateFlags flags = MeshUpdateFlags.Default)
        {
            if (!BeginUV(channel, uvs == null ? 0 : length, 3)) return;
            var d = uvData[channel];
            for (int i = 0; i < length; i++) { var v = uvs[start + i]; d[i] = new Vector4(v.x, v.y, v.z, 0); }
            Changed();
        }
        public void SetUVs(int channel, Vector4[] uvs) => SetUVs(channel, uvs, 0, uvs?.Length ?? 0);
        public void SetUVs(int channel, Vector4[] uvs, int start, int length, MeshUpdateFlags flags = MeshUpdateFlags.Default)
        {
            if (!BeginUV(channel, uvs == null ? 0 : length, 4)) return;
            Array.Copy(uvs, start, uvData[channel], 0, length);
            Changed();
        }
        public void SetUVs(int channel, List<Vector2> uvs) => SetUVs(channel, uvs, 0, uvs?.Count ?? 0);
        public void SetUVs(int channel, List<Vector2> uvs, int start, int length, MeshUpdateFlags flags = MeshUpdateFlags.Default)
        {
            if (!BeginUV(channel, uvs == null ? 0 : length, 2)) return;
            var d = uvData[channel];
            for (int i = 0; i < length; i++) { var v = uvs[start + i]; d[i] = new Vector4(v.x, v.y, 0, 0); }
            Changed();
        }
        public void SetUVs(int channel, List<Vector3> uvs) => SetUVs(channel, uvs, 0, uvs?.Count ?? 0);
        public void SetUVs(int channel, List<Vector3> uvs, int start, int length, MeshUpdateFlags flags = MeshUpdateFlags.Default)
        {
            if (!BeginUV(channel, uvs == null ? 0 : length, 3)) return;
            var d = uvData[channel];
            for (int i = 0; i < length; i++) { var v = uvs[start + i]; d[i] = new Vector4(v.x, v.y, v.z, 0); }
            Changed();
        }
        public void SetUVs(int channel, List<Vector4> uvs) => SetUVs(channel, uvs, 0, uvs?.Count ?? 0);
        public void SetUVs(int channel, List<Vector4> uvs, int start, int length, MeshUpdateFlags flags = MeshUpdateFlags.Default)
        {
            if (!BeginUV(channel, uvs == null ? 0 : length, 4)) return;
            var d = uvData[channel];
            for (int i = 0; i < length; i++) d[i] = uvs[start + i];
            Changed();
        }
        public void GetUVs(int channel, List<Vector2> uvs)
        {
            uvs.Clear();
            var d = uvData[channel];
            if (d != null) for (int i = 0; i < vertexCountValue; i++) uvs.Add(new Vector2(d[i].x, d[i].y));
        }
        public void GetUVs(int channel, List<Vector3> uvs)
        {
            uvs.Clear();
            var d = uvData[channel];
            if (d != null) for (int i = 0; i < vertexCountValue; i++) uvs.Add(new Vector3(d[i].x, d[i].y, d[i].z));
        }
        public void GetUVs(int channel, List<Vector4> uvs) => CopyOut(uvData[channel], uvData[channel] != null ? vertexCountValue : 0, uvs);
        public bool HasVertexAttribute(VertexAttribute attr) => attr switch
        {
            VertexAttribute.Position => true,
            VertexAttribute.Normal => normalsData != null,
            VertexAttribute.Tangent => tangentsData != null,
            VertexAttribute.Color => colorsData != null,
            VertexAttribute.BlendWeight or VertexAttribute.BlendIndices => boneWeightsData != null,
            _ => uvData[(int)attr - (int)VertexAttribute.TexCoord0] != null,
        };
        public int GetVertexAttributeDimension(VertexAttribute attr) => attr switch
        {
            VertexAttribute.Position or VertexAttribute.Normal => 3,
            VertexAttribute.Tangent or VertexAttribute.Color or VertexAttribute.BlendWeight or VertexAttribute.BlendIndices => HasVertexAttribute(attr) ? 4 : 0,
            _ => uvDim[(int)attr - (int)VertexAttribute.TexCoord0],
        };

        // ---- skinning ----
        public BoneWeight[] boneWeights
        {
            get => CopyOut(boneWeightsData, boneWeightsData != null ? vertexCountValue : 0);
            set
            {
                if (value == null || value.Length == 0) { boneWeightsData = null; Changed(); return; }
                if (!VertexCountOk(value.Length, "boneWeights")) return;
                Ensure(ref boneWeightsData, vertexCountValue, false);
                Array.Copy(value, boneWeightsData, value.Length);
                Changed();
            }
        }
        public void GetBoneWeights(List<BoneWeight> weights) => CopyOut(boneWeightsData, boneWeightsData != null ? vertexCountValue : 0, weights);
        public Matrix4x4[] bindposes
        {
            get => (Matrix4x4[])bindposesData.Clone();
            set { bindposesData = value != null ? (Matrix4x4[])value.Clone() : Array.Empty<Matrix4x4>(); Changed(); }
        }
        public void GetBindposes(List<Matrix4x4> bp) { bp.Clear(); bp.AddRange(bindposesData); }
        public void SetBindposes(List<Matrix4x4> bp) => bindposes = bp?.ToArray();
        public int blendShapeCount => 0;
        public int GetBlendShapeIndex(string name) => -1;
        public void ClearBlendShapes() { }

        // ---- indices & submeshes ----
        public IndexFormat indexFormat { get => indexFormatValue; set { indexFormatValue = value; version++; } }
        public int subMeshCount
        {
            get => subMeshes.Count;
            set
            {
                if (value < 0) return;
                if (value < subMeshes.Count)
                {
                    // drop the indices of the removed submeshes (they are at the end only if laid out in order; rebuild to be safe)
                    var keep = new List<int[]>(value);
                    for (int i = 0; i < value; i++) keep.Add(GetIndicesRaw(i));
                    var descs = subMeshes.GetRange(0, value);
                    subMeshes.Clear();
                    indexCountValue = 0;
                    for (int i = 0; i < value; i++)
                    {
                        var d = descs[i];
                        d.indexStart = indexCountValue;
                        AppendIndices(keep[i]);
                        subMeshes.Add(d);
                    }
                }
                else while (subMeshes.Count < value) subMeshes.Add(new SubMeshDescriptor(indexCountValue, 0));
                Changed();
            }
        }
        void AppendIndices(int[] src)
        {
            Ensure(ref indices, indexCountValue + src.Length);
            Array.Copy(src, 0, indices, indexCountValue, src.Length);
            indexCountValue += src.Length;
        }
        int[] GetIndicesRaw(int sub)
        {
            var d = subMeshes[sub];
            var r = new int[d.indexCount];
            Array.Copy(indices, d.indexStart, r, 0, d.indexCount);
            return r;
        }

        /// <summary>Replaces one submesh's index range (splicing the shared list) — the core of SetTriangles / SetIndices.</summary>
        void ReplaceSubMeshIndices(int sub, ReadOnlySpan<int> src, MeshTopology topology, int baseVertex, bool calculateBounds)
        {
            if ((uint)sub >= (uint)subMeshes.Count) { Debug.LogError($"Mesh.SetTriangles: submesh {sub} out of range (subMeshCount {subMeshes.Count})"); return; }
            var d = subMeshes[sub];
            int delta = src.Length - d.indexCount;
            if (delta != 0)
            {
                Ensure(ref indices, indexCountValue + Math.Max(0, delta));
                int tailStart = d.indexStart + d.indexCount;
                int tail = indexCountValue - tailStart;
                if (tail > 0) Array.Copy(indices, tailStart, indices, tailStart + delta, tail);
                indexCountValue += delta;
                for (int i = 0; i < subMeshes.Count; i++)
                {
                    if (i == sub) continue;
                    var o = subMeshes[i];
                    if (o.indexStart >= tailStart) { o.indexStart += delta; subMeshes[i] = o; }
                }
            }
            src.CopyTo(new Span<int>(indices, d.indexStart, src.Length));
            d.indexCount = src.Length;
            d.topology = topology;
            d.baseVertex = baseVertex;
            int minV = int.MaxValue, maxV = -1;
            for (int i = 0; i < src.Length; i++) { int v = src[i]; if (v < minV) minV = v; if (v > maxV) maxV = v; }
            d.firstVertex = maxV >= 0 ? minV + baseVertex : 0;
            d.vertexCount = maxV >= 0 ? maxV - minV + 1 : 0;
            if (maxV + baseVertex >= 65536 && indexFormatValue == IndexFormat.UInt16)
                Debug.LogError("Mesh: index exceeds 65535 with a 16-bit index format; set indexFormat = IndexFormat.UInt32.");
            d.bounds = SubBounds(src, baseVertex);
            subMeshes[sub] = d;
            if (calculateBounds) RecalculateBoundsInternal();
            Changed();
        }
        Bounds SubBounds(ReadOnlySpan<int> src, int baseVertex)
        {
            if (src.Length == 0) return default;
            Vector3 mn = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue), mx = -mn;
            for (int i = 0; i < src.Length; i++)
            {
                int v = src[i] + baseVertex;
                if ((uint)v >= (uint)vertexCountValue) continue;
                var p = positions[v];
                mn = Vector3.Min(mn, p); mx = Vector3.Max(mx, p);
            }
            if (mn.x > mx.x) return default;
            var b = new Bounds(); b.SetMinMax(mn, mx); return b;
        }

        public int[] triangles
        {
            get
            {
                int n = 0;
                foreach (var d in subMeshes) if (d.topology == MeshTopology.Triangles) n += d.indexCount;
                var r = new int[n]; int k = 0;
                foreach (var d in subMeshes)
                    if (d.topology == MeshTopology.Triangles)
                        for (int i = 0; i < d.indexCount; i++) r[k++] = indices[d.indexStart + i] + d.baseVertex;
                return r;
            }
            set
            {
                subMeshes.Clear();
                subMeshes.Add(new SubMeshDescriptor(0, 0));
                indexCountValue = 0;
                ReplaceSubMeshIndices(0, value ?? Array.Empty<int>(), MeshTopology.Triangles, 0, true);
            }
        }
        public void SetTriangles(int[] triangles, int submesh) => SetTriangles(triangles, submesh, true, 0);
        public void SetTriangles(int[] triangles, int submesh, bool calculateBounds) => SetTriangles(triangles, submesh, calculateBounds, 0);
        public void SetTriangles(int[] triangles, int submesh, bool calculateBounds, int baseVertex)
            => ReplaceSubMeshIndices(submesh, triangles ?? Array.Empty<int>(), MeshTopology.Triangles, baseVertex, calculateBounds);
        public void SetTriangles(int[] triangles, int trianglesStart, int trianglesLength, int submesh, bool calculateBounds = true, int baseVertex = 0)
            => ReplaceSubMeshIndices(submesh, new ReadOnlySpan<int>(triangles, trianglesStart, trianglesLength), MeshTopology.Triangles, baseVertex, calculateBounds);
        public void SetTriangles(List<int> triangles, int submesh) => SetTriangles(triangles, submesh, true, 0);
        public void SetTriangles(List<int> triangles, int submesh, bool calculateBounds) => SetTriangles(triangles, submesh, calculateBounds, 0);
        public void SetTriangles(List<int> triangles, int submesh, bool calculateBounds, int baseVertex)
            => ReplaceSubMeshIndices(submesh, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(triangles), MeshTopology.Triangles, baseVertex, calculateBounds);
        public void SetTriangles(List<int> triangles, int trianglesStart, int trianglesLength, int submesh, bool calculateBounds = true, int baseVertex = 0)
            => ReplaceSubMeshIndices(submesh, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(triangles).Slice(trianglesStart, trianglesLength), MeshTopology.Triangles, baseVertex, calculateBounds);
        public void SetIndices(int[] indices, MeshTopology topology, int submesh) => SetIndices(indices, topology, submesh, true, 0);
        public void SetIndices(int[] indices, MeshTopology topology, int submesh, bool calculateBounds) => SetIndices(indices, topology, submesh, calculateBounds, 0);
        public void SetIndices(int[] indices, MeshTopology topology, int submesh, bool calculateBounds, int baseVertex)
            => ReplaceSubMeshIndices(submesh, indices ?? Array.Empty<int>(), topology, baseVertex, calculateBounds);
        public void SetIndices(int[] indices, int indicesStart, int indicesLength, MeshTopology topology, int submesh, bool calculateBounds = true, int baseVertex = 0)
            => ReplaceSubMeshIndices(submesh, new ReadOnlySpan<int>(indices, indicesStart, indicesLength), topology, baseVertex, calculateBounds);
        public void SetIndices(List<int> indices, MeshTopology topology, int submesh, bool calculateBounds = true, int baseVertex = 0)
            => ReplaceSubMeshIndices(submesh, System.Runtime.InteropServices.CollectionsMarshal.AsSpan(indices), topology, baseVertex, calculateBounds);
        public void SetIndices(ushort[] indices, MeshTopology topology, int submesh, bool calculateBounds = true, int baseVertex = 0)
        {
            var tmp = new int[indices?.Length ?? 0];
            for (int i = 0; i < tmp.Length; i++) tmp[i] = indices[i];
            ReplaceSubMeshIndices(submesh, tmp, topology, baseVertex, calculateBounds);
        }

        public int[] GetTriangles(int submesh) => GetIndices(submesh, true);
        public int[] GetTriangles(int submesh, bool applyBaseVertex) => GetIndices(submesh, applyBaseVertex);
        public void GetTriangles(List<int> triangles, int submesh) => GetIndices(triangles, submesh, true);
        public void GetTriangles(List<int> triangles, int submesh, bool applyBaseVertex) => GetIndices(triangles, submesh, applyBaseVertex);
        public int[] GetIndices(int submesh) => GetIndices(submesh, true);
        public int[] GetIndices(int submesh, bool applyBaseVertex)
        {
            var d = subMeshes[submesh];
            var r = new int[d.indexCount];
            int add = applyBaseVertex ? d.baseVertex : 0;
            for (int i = 0; i < r.Length; i++) r[i] = indices[d.indexStart + i] + add;
            return r;
        }
        public void GetIndices(List<int> list, int submesh) => GetIndices(list, submesh, true);
        public void GetIndices(List<int> list, int submesh, bool applyBaseVertex)
        {
            list.Clear();
            var d = subMeshes[submesh];
            int add = applyBaseVertex ? d.baseVertex : 0;
            for (int i = 0; i < d.indexCount; i++) list.Add(indices[d.indexStart + i] + add);
        }
        public uint GetIndexStart(int submesh) => (uint)subMeshes[submesh].indexStart;
        public uint GetIndexCount(int submesh) => (uint)subMeshes[submesh].indexCount;
        public uint GetBaseVertex(int submesh) => (uint)subMeshes[submesh].baseVertex;
        public MeshTopology GetTopology(int submesh) => subMeshes[submesh].topology;
        public SubMeshDescriptor GetSubMesh(int index) => subMeshes[index];
        public void SetSubMesh(int index, SubMeshDescriptor desc, MeshUpdateFlags flags = MeshUpdateFlags.Default)
        {
            subMeshes[index] = desc;
            if ((flags & MeshUpdateFlags.DontRecalculateBounds) == 0) RecalculateBoundsInternal();
            Changed();
        }
        public void SetSubMeshes(SubMeshDescriptor[] desc, MeshUpdateFlags flags = MeshUpdateFlags.Default)
        {
            subMeshes.Clear();
            subMeshes.AddRange(desc);
            if ((flags & MeshUpdateFlags.DontRecalculateBounds) == 0) RecalculateBoundsInternal();
            Changed();
        }
        public void SetSubMeshes(List<SubMeshDescriptor> desc, MeshUpdateFlags flags = MeshUpdateFlags.Default) => SetSubMeshes(desc.ToArray(), flags);
        /// <summary>Advanced API: sizes the shared index list (filled with SetIndexBufferData).</summary>
        public void SetIndexBufferParams(int indexCount, IndexFormat format)
        {
            Ensure(ref indices, indexCount);
            indexCountValue = indexCount;
            indexFormatValue = format;
            Changed();
        }
        public void SetIndexBufferData(int[] data, int dataStart, int meshBufferStart, int count, MeshUpdateFlags flags = MeshUpdateFlags.Default)
        {
            Array.Copy(data, dataStart, indices, meshBufferStart, count);
            Changed();
        }
        public void SetIndexBufferData(List<int> data, int dataStart, int meshBufferStart, int count, MeshUpdateFlags flags = MeshUpdateFlags.Default)
        {
            for (int i = 0; i < count; i++) indices[meshBufferStart + i] = data[dataStart + i];
            Changed();
        }
        public void SetIndexBufferData(ushort[] data, int dataStart, int meshBufferStart, int count, MeshUpdateFlags flags = MeshUpdateFlags.Default)
        {
            for (int i = 0; i < count; i++) indices[meshBufferStart + i] = data[dataStart + i];
            Changed();
        }

        // ---- bounds, flags ----
        public Bounds bounds { get => boundsValue; set { boundsValue = value; version++; } }
        public bool isReadable => readable;
        public bool canAccessVertexData => readable;
        public int vertexBufferCount => 1;
        public int vertexAttributeCount
        {
            get
            {
                int n = 1;
                if (normalsData != null) n++; if (tangentsData != null) n++; if (colorsData != null) n++;
                for (int c = 0; c < UvChannels; c++) if (uvData[c] != null) n++;
                if (boneWeightsData != null) n += 2;
                return n;
            }
        }
        public void MarkDynamic() { dynamic = true; }
        public void MarkModified() => Changed();
        public void UploadMeshData(bool markNoLongerReadable) { if (markNoLongerReadable) readable = false; }
        public void Optimize() { }
        public void OptimizeIndexBuffers() { }
        public void OptimizeReorderVertexBuffer() { }

        public void Clear() => Clear(true);
        public void Clear(bool keepVertexLayout)
        {
            vertexCountValue = 0;
            indexCountValue = 0;
            for (int i = 0; i < subMeshes.Count; i++) subMeshes[i] = new SubMeshDescriptor(0, 0, subMeshes[i].topology);
            if (!keepVertexLayout)
            {
                normalsData = null; tangentsData = null; colorsData = null; boneWeightsData = null;
                for (int c = 0; c < UvChannels; c++) { uvData[c] = null; uvDim[c] = 0; }
            }
            boundsValue = default;
            Changed();
        }

        public void RecalculateBounds() => RecalculateBounds(MeshUpdateFlags.Default);
        public void RecalculateBounds(MeshUpdateFlags flags) { RecalculateBoundsInternal(); version++; }
        void RecalculateBoundsInternal()
        {
            if (vertexCountValue == 0) { boundsValue = default; return; }
            // Unity bounds every vertex referenced by the submeshes; with no indices, every vertex.
            Vector3 mn = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue), mx = -mn;
            bool any = false;
            for (int s = 0; s < subMeshes.Count; s++)
            {
                var d = subMeshes[s];
                if (d.indexCount == 0) continue;
                for (int i = 0; i < d.indexCount; i++)
                {
                    int v = indices[d.indexStart + i] + d.baseVertex;
                    if ((uint)v >= (uint)vertexCountValue) continue;
                    var p = positions[v];
                    mn = Vector3.Min(mn, p); mx = Vector3.Max(mx, p);
                    any = true;
                }
                d.bounds = SubBounds(new ReadOnlySpan<int>(indices, d.indexStart, d.indexCount), d.baseVertex);
                subMeshes[s] = d;
            }
            if (!any)
                for (int i = 0; i < vertexCountValue; i++) { mn = Vector3.Min(mn, positions[i]); mx = Vector3.Max(mx, positions[i]); }
            var b = new Bounds(); b.SetMinMax(mn, mx);
            boundsValue = b;
        }

        public void RecalculateNormals() => RecalculateNormals(MeshUpdateFlags.Default);
        /// <summary>Area-weighted face normals summed per vertex (vertices aren't merged — like Unity, split vertices stay hard).</summary>
        public void RecalculateNormals(MeshUpdateFlags flags)
        {
            int n = vertexCountValue;
            Ensure(ref normalsData, n, false);
            Array.Clear(normalsData, 0, n);
            foreach (var d in subMeshes)
            {
                if (d.topology != MeshTopology.Triangles) continue;
                for (int i = 0; i + 2 < d.indexCount; i += 3)
                {
                    int a = indices[d.indexStart + i] + d.baseVertex, b = indices[d.indexStart + i + 1] + d.baseVertex, c = indices[d.indexStart + i + 2] + d.baseVertex;
                    if ((uint)a >= (uint)n || (uint)b >= (uint)n || (uint)c >= (uint)n) continue;
                    var fn = Vector3.Cross(positions[b] - positions[a], positions[c] - positions[a]);
                    normalsData[a] += fn; normalsData[b] += fn; normalsData[c] += fn;
                }
            }
            for (int i = 0; i < n; i++) normalsData[i] = normalsData[i].sqrMagnitude > 0 ? normalsData[i].normalized : Vector3.up;
            Changed();
        }

        public void RecalculateTangents() => RecalculateTangents(MeshUpdateFlags.Default);
        /// <summary>Per-triangle UV-derivative tangents accumulated per vertex, Gram-Schmidt against the normal, w = handedness.</summary>
        public void RecalculateTangents(MeshUpdateFlags flags)
        {
            int n = vertexCountValue;
            if (normalsData == null || uvData[0] == null) { Debug.LogWarning("Mesh.RecalculateTangents needs normals and uv"); return; }
            var tan1 = new Vector3[n]; var tan2 = new Vector3[n];
            var uv0 = uvData[0];
            foreach (var d in subMeshes)
            {
                if (d.topology != MeshTopology.Triangles) continue;
                for (int i = 0; i + 2 < d.indexCount; i += 3)
                {
                    int a = indices[d.indexStart + i] + d.baseVertex, b = indices[d.indexStart + i + 1] + d.baseVertex, c = indices[d.indexStart + i + 2] + d.baseVertex;
                    if ((uint)a >= (uint)n || (uint)b >= (uint)n || (uint)c >= (uint)n) continue;
                    Vector3 e1 = positions[b] - positions[a], e2 = positions[c] - positions[a];
                    float s1 = uv0[b].x - uv0[a].x, s2 = uv0[c].x - uv0[a].x, t1 = uv0[b].y - uv0[a].y, t2 = uv0[c].y - uv0[a].y;
                    float det = s1 * t2 - s2 * t1;
                    float r = Math.Abs(det) > 1e-12f ? 1f / det : 0f;
                    var sdir = (e1 * t2 - e2 * t1) * r;
                    var tdir = (e2 * s1 - e1 * s2) * r;
                    tan1[a] += sdir; tan1[b] += sdir; tan1[c] += sdir;
                    tan2[a] += tdir; tan2[b] += tdir; tan2[c] += tdir;
                }
            }
            Ensure(ref tangentsData, n, false);
            for (int i = 0; i < n; i++)
            {
                var nn = normalsData[i];
                var t = tan1[i] - nn * Vector3.Dot(nn, tan1[i]);
                if (t.sqrMagnitude < 1e-12f) t = Vector3.Cross(nn, Math.Abs(nn.y) < 0.99f ? Vector3.up : Vector3.right);
                t = t.normalized;
                float w = Vector3.Dot(Vector3.Cross(nn, t), tan2[i]) < 0f ? -1f : 1f;
                tangentsData[i] = new Vector4(t.x, t.y, t.z, w);
            }
            Changed();
        }
        public void RecalculateUVDistributionMetrics(float uvAreaThreshold = 1e-9f) { }
        public float GetUVDistributionMetric(int uvSetIndex) => 1f;

        // ---- combining ----
        public void CombineMeshes(CombineInstance[] combine) => CombineMeshes(combine, true, true, false);
        public void CombineMeshes(CombineInstance[] combine, bool mergeSubMeshes) => CombineMeshes(combine, mergeSubMeshes, true, false);
        public void CombineMeshes(CombineInstance[] combine, bool mergeSubMeshes, bool useMatrices) => CombineMeshes(combine, mergeSubMeshes, useMatrices, false);
        public void CombineMeshes(CombineInstance[] combine, bool mergeSubMeshes, bool useMatrices, bool hasLightmapData)
        {
            int total = 0;
            bool anyNormals = false, anyTangents = false, anyColors = false;
            var anyUv = new bool[UvChannels]; var dims = new int[UvChannels];
            foreach (var ci in combine)
            {
                var m = ci.mesh;
                if (m == null) continue;
                total += m.vertexCountValue;
                anyNormals |= m.normalsData != null; anyTangents |= m.tangentsData != null; anyColors |= m.colorsData != null;
                for (int c = 0; c < UvChannels; c++) if (m.uvData[c] != null) { anyUv[c] = true; dims[c] = Math.Max(dims[c], m.uvDim[c]); }
            }
            var pos = new Vector3[total];
            var nrm = anyNormals ? new Vector3[total] : null;
            var tng = anyTangents ? new Vector4[total] : null;
            var col = anyColors ? new Color[total] : null;
            var uvs = new Vector4[UvChannels][];
            for (int c = 0; c < UvChannels; c++) if (anyUv[c]) uvs[c] = new Vector4[total];
            var subs = new List<int[]>(); var topos = new List<MeshTopology>();
            var merged = new List<int>();
            int vBase = 0;
            foreach (var ci in combine)
            {
                var m = ci.mesh;
                if (m == null) continue;
                var mat = ci.transform;
                bool identity = !useMatrices || mat == Matrix4x4.identity || mat == default;
                var nmat = identity ? Matrix4x4.identity : mat.inverse.transpose;
                for (int i = 0; i < m.vertexCountValue; i++)
                {
                    pos[vBase + i] = identity ? m.positions[i] : mat.MultiplyPoint3x4(m.positions[i]);
                    if (nrm != null) nrm[vBase + i] = m.normalsData != null ? (identity ? m.normalsData[i] : nmat.MultiplyVector(m.normalsData[i]).normalized) : Vector3.up;
                    if (tng != null)
                    {
                        if (m.tangentsData != null)
                        {
                            var t = m.tangentsData[i];
                            var tv = identity ? new Vector3(t.x, t.y, t.z) : mat.MultiplyVector(new Vector3(t.x, t.y, t.z)).normalized;
                            tng[vBase + i] = new Vector4(tv.x, tv.y, tv.z, t.w);
                        }
                        else tng[vBase + i] = new Vector4(1, 0, 0, 1);
                    }
                    if (col != null) col[vBase + i] = m.colorsData != null ? m.colorsData[i] : Color.white;
                    for (int c = 0; c < UvChannels; c++) if (uvs[c] != null && m.uvData[c] != null) uvs[c][vBase + i] = m.uvData[c][i];
                }
                int first = ci.subMeshIndex, last = ci.subMeshIndex;
                if (first < 0 || first >= m.subMeshes.Count) { first = 0; last = m.subMeshes.Count - 1; }
                for (int s = first; s <= last; s++)
                {
                    var d = m.subMeshes[s];
                    var idx = new int[d.indexCount];
                    for (int i = 0; i < idx.Length; i++) idx[i] = m.indices[d.indexStart + i] + d.baseVertex + vBase;
                    if (mergeSubMeshes) merged.AddRange(idx); else { subs.Add(idx); topos.Add(d.topology); }
                }
                vBase += m.vertexCountValue;
            }
            Clear(false);
            if (total >= 65536) indexFormatValue = IndexFormat.UInt32;
            SetVertices(pos);
            if (nrm != null) SetNormals(nrm);
            if (tng != null) SetTangents(tng);
            if (col != null) SetColors(col);
            for (int c = 0; c < UvChannels; c++) if (uvs[c] != null) { SetUVs(c, uvs[c]); uvDim[c] = dims[c]; }
            if (mergeSubMeshes)
            {
                subMeshCount = 1;
                ReplaceSubMeshIndices(0, merged.ToArray(), MeshTopology.Triangles, 0, true);
            }
            else
            {
                subMeshCount = subs.Count;
                for (int s = 0; s < subs.Count; s++) ReplaceSubMeshIndices(s, subs[s], topos[s], 0, s == subs.Count - 1);
            }
        }

        internal override Object CloneAsset()
        {
            var m = new Mesh();
            m.name = name;
            m.CopyFrom(this);
            return m;
        }
        /// <summary>Copies all data from another mesh (Instantiate(mesh)).</summary>
        public void CopyFrom(Mesh o)
        {
            vertexCountValue = 0;
            ResizeVertices(o.vertexCountValue);
            Array.Copy(o.positions, positions, o.vertexCountValue);
            normalsData = o.normalsData != null ? (Vector3[])o.normalsData.Clone() : null;
            tangentsData = o.tangentsData != null ? (Vector4[])o.tangentsData.Clone() : null;
            colorsData = o.colorsData != null ? (Color[])o.colorsData.Clone() : null;
            for (int c = 0; c < UvChannels; c++) { uvData[c] = o.uvData[c] != null ? (Vector4[])o.uvData[c].Clone() : null; uvDim[c] = o.uvDim[c]; }
            boneWeightsData = o.boneWeightsData != null ? (BoneWeight[])o.boneWeightsData.Clone() : null;
            bindposesData = (Matrix4x4[])o.bindposesData.Clone();
            indices = (int[])o.indices.Clone();
            indexCountValue = o.indexCountValue;
            subMeshes.Clear(); subMeshes.AddRange(o.subMeshes);
            boundsValue = o.boundsValue;
            indexFormatValue = o.indexFormatValue;
            Changed();
        }

        internal override void DestroyNow()
        {
            DestroyHook?.Invoke(this);
            base.DestroyNow();
        }
        /// <summary>Called when a mesh is destroyed so the renderer can free its GPU buffers.</summary>
        public static Action<Mesh> DestroyHook;

        // ---- advanced mesh API (Bards doesn't use it; kept minimal) ----
        public void SetVertexBufferParams(int vertexCount, params VertexAttributeDescriptor[] attributes)
        {
            ResizeVertices(vertexCount);
            foreach (var a in attributes)
            {
                switch (a.attribute)
                {
                    case VertexAttribute.Normal: Ensure(ref normalsData, vertexCount); break;
                    case VertexAttribute.Tangent: Ensure(ref tangentsData, vertexCount); break;
                    case VertexAttribute.Color: Ensure(ref colorsData, vertexCount); break;
                    case VertexAttribute.Position: break;
                    case VertexAttribute.BlendWeight: case VertexAttribute.BlendIndices: Ensure(ref boneWeightsData, vertexCount); break;
                    default: int c = a.attribute - VertexAttribute.TexCoord0; Ensure(ref uvData[c], vertexCount); uvDim[c] = a.dimension; break;
                }
            }
            Changed();
        }
    }
}
