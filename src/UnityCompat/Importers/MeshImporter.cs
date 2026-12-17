using System;
using System.Buffers.Binary;
using System.IO;
using Kettle.Compat.Loading;
using Kettle.Serialization;
using UnityEngine;
using UnityEngine.Rendering;
using Object = UnityEngine.Object;

namespace Kettle.Compat.Importers
{
    /// <summary>Mesh documents (class 43) in <c>.asset</c> files and embedded in scenes/prefabs: the vertex data (channels,
    /// streams, the hex <c>_typelessdata</c>), the index buffer (16/32-bit hex), submeshes and the bounds. Also wires
    /// references from a scene/prefab to assets embedded in the same file (<see cref="FileLoader.EmbeddedAssetResolver"/>).
    /// FBX models are not imported (Bards has two, unused by the Overworld).</summary>
    public static class MeshImporter
    {
        internal static void Register()
        {
            AssetLoader.NativeAssetFactories[43] = (doc, r) => Read(doc);
            AssetLoader.Importers[".fbx"] = r => { Log.NotYet($"FBX model {r.AssetPath}"); return null; };
            AssetLoader.Importers[".obj"] = r => { Log.NotYet($"OBJ model {r.AssetPath}"); return null; };
            FileLoader.EmbeddedAssetResolver = ResolveEmbedded;
        }

        /// <summary>A reference inside a scene/prefab to a non-GameObject document of the same file (an embedded Mesh,
        /// Material...): built once with the native asset factories, cached under the file's GUID.</summary>
        static Object ResolveEmbedded(FileLoader loader, long fileId, Type expected)
        {
            if (!loader.File.TryGetDocument(fileId, out var doc) || doc.Stripped || doc.Root == null) return null;
            if (doc.ClassId == 1 || doc.ClassId == 1001 || doc.Root.TryGet("m_GameObject", out _)) return null;
            if (!AssetLoader.NativeAssetFactories.TryGetValue(doc.ClassId, out var factory)) return null;
            AssetLoader.Db.TryGetGuid(loader.AssetPath, out var guid);
            if (guid != null && AssetLoader.TryGetCached(guid, fileId, out var cached)) return cached;
            var req = new AssetLoader.AssetRequest
            {
                Guid = guid, AssetPath = loader.AssetPath, FullPath = AssetLoader.FullPathOf(loader.AssetPath),
                FileId = fileId, Expected = expected ?? typeof(Object),
            };
            Object o;
            try { o = factory(doc, req); }
            catch (Exception e) { Log.Exception(e, $"embedded {doc.TypeName} {fileId} in {loader.AssetPath}"); o = null; }
            if (guid != null) AssetLoader.Register(guid, fileId, o);
            return o;
        }

        /// <summary>Builds a Mesh from a class-43 document.</summary>
        public static Mesh Read(UnityYamlDocument doc)
        {
            var b = doc.Root;
            var mesh = new Mesh { name = b.GetString("m_Name", "") };
            var vd = b["m_VertexData"];
            int vcount = vd?.GetInt("m_VertexCount", 0) ?? 0;
            var compressed = b["m_CompressedMesh"]?["m_Vertices"];
            if (b.GetInt("m_MeshCompression", 0) != 0 || (compressed != null && compressed.GetInt("m_NumItems", 0) > 0))
            {
                Log.NotYet($"compressed mesh {mesh.name}");
                return mesh;
            }
            var stream = b["m_StreamData"];
            if (stream != null && !string.IsNullOrEmpty(stream.GetString("path", null)))
            {
                Log.NotYet($"streamed mesh data {mesh.name}");
                return mesh;
            }
            bool idx32 = b.GetInt("m_IndexFormat", 0) == 1;
            mesh.indexFormat = idx32 ? IndexFormat.UInt32 : IndexFormat.UInt16;
            if (vcount > 0) ReadVertices(mesh, vd, vcount);

            // indices
            var ib = b["m_IndexBuffer"];
            byte[] ibytes = ib != null && ib.IsScalar && !ib.IsEmpty ? ib.HexToBytes() : Array.Empty<byte>();
            int isize = idx32 ? 4 : 2;
            int icount = ibytes.Length / isize;
            var all = new int[icount];
            for (int i = 0; i < icount; i++)
                all[i] = idx32 ? (int)BinaryPrimitives.ReadUInt32LittleEndian(ibytes.AsSpan(i * 4)) : BinaryPrimitives.ReadUInt16LittleEndian(ibytes.AsSpan(i * 2));

            var subs = b["m_SubMeshes"];
            int subCount = subs != null && subs.IsSequence ? subs.Count : 0;
            mesh.subMeshCount = Math.Max(1, subCount);
            for (int s = 0; s < subCount; s++)
            {
                var sm = subs[s];
                int start = (int)(sm.GetLong("firstByte", 0) / isize), count = sm.GetInt("indexCount", 0);
                if (start < 0 || start + count > all.Length) { Log.Warn($"mesh {mesh.name}: submesh {s} indices out of range"); continue; }
                var topo = (MeshTopology)sm.GetInt("topology", 0);
                var part = new int[count];
                Array.Copy(all, start, part, 0, count);
                mesh.SetIndices(part, topo, s, false, sm.GetInt("baseVertex", 0));
            }
            var aabb = b["m_LocalAABB"];
            if (aabb != null) mesh.bounds = new Bounds(YamlValues.Vec3(aabb["m_Center"]), YamlValues.Vec3(aabb["m_Extent"]) * 2f);
            else mesh.RecalculateBounds();
            if (b.GetInt("m_IsReadable", 1) == 0) mesh.UploadMeshData(true);
            return mesh;
        }

        struct Channel { public int stream, offset, format, dim; }

        static void ReadVertices(Mesh mesh, YamlNode vd, int vcount)
        {
            var chs = vd["m_Channels"];
            int n = chs != null && chs.IsSequence ? chs.Count : 0;
            var c = new Channel[n];
            for (int i = 0; i < n; i++)
                c[i] = new Channel { stream = chs[i].GetInt("stream", 0), offset = chs[i].GetInt("offset", 0), format = chs[i].GetInt("format", 0), dim = chs[i].GetInt("dimension", 0) & 0xF };

            var data = vd["_typelessdata"];
            byte[] bytes = data != null && data.IsScalar && !data.IsEmpty ? data.HexToBytes() : Array.Empty<byte>();

            // stream layout: each stream's stride covers its channels; streams follow each other, 16-byte aligned
            int streams = 0;
            for (int i = 0; i < n; i++) if (c[i].dim > 0) streams = Math.Max(streams, c[i].stream + 1);
            var stride = new int[streams];
            var start = new int[streams];
            for (int i = 0; i < n; i++) if (c[i].dim > 0) stride[c[i].stream] = Math.Max(stride[c[i].stream], c[i].offset + c[i].dim * FormatSize(c[i].format));
            if (streams == 0) return;
            int pos = 0;
            for (int s = 0; s < streams; s++)
            {
                start[s] = pos;
                pos += stride[s] * vcount;
                pos = (pos + 15) & ~15;
            }
            if (bytes.Length < start[streams - 1] + stride[streams - 1] * vcount)
            {
                Log.Warn($"mesh {mesh.name}: vertex data is {bytes.Length} bytes, layout needs more");
                return;
            }

            Vector4[] Read(int ch)
            {
                if (ch >= n || c[ch].dim == 0) return null;
                var r = new Vector4[vcount];
                int st = stride[c[ch].stream], b0 = start[c[ch].stream] + c[ch].offset, fs = FormatSize(c[ch].format);
                for (int v = 0; v < vcount; v++)
                {
                    int at = b0 + v * st;
                    float x = 0, y = 0, z = 0, w = 0;
                    if (c[ch].dim > 0) x = Decode(bytes, at, c[ch].format);
                    if (c[ch].dim > 1) y = Decode(bytes, at + fs, c[ch].format);
                    if (c[ch].dim > 2) z = Decode(bytes, at + 2 * fs, c[ch].format);
                    if (c[ch].dim > 3) w = Decode(bytes, at + 3 * fs, c[ch].format);
                    r[v] = new Vector4(x, y, z, w);
                }
                return r;
            }

            var p = Read(0);
            if (p == null) return;
            var v3 = new Vector3[vcount];
            for (int i = 0; i < vcount; i++) v3[i] = new Vector3(p[i].x, p[i].y, p[i].z);
            mesh.SetVertices(v3);
            var nn = Read(1);
            if (nn != null) { var a = new Vector3[vcount]; for (int i = 0; i < vcount; i++) a[i] = new Vector3(nn[i].x, nn[i].y, nn[i].z); mesh.SetNormals(a); }
            var t = Read(2);
            if (t != null) mesh.SetTangents(t);
            var col = Read(3);
            if (col != null)
            {
                var a = new Color[vcount];
                bool four = c[3].dim >= 4;
                for (int i = 0; i < vcount; i++) a[i] = new Color(col[i].x, col[i].y, col[i].z, four ? col[i].w : 1f);
                mesh.SetColors(a);
            }
            for (int uv = 0; uv < 8; uv++)
            {
                var u = Read(4 + uv);
                if (u == null) continue;
                int dim = c[4 + uv].dim;
                if (dim <= 2) { var a = new Vector2[vcount]; for (int i = 0; i < vcount; i++) a[i] = new Vector2(u[i].x, u[i].y); mesh.SetUVs(uv, a); }
                else if (dim == 3) { var a = new Vector3[vcount]; for (int i = 0; i < vcount; i++) a[i] = new Vector3(u[i].x, u[i].y, u[i].z); mesh.SetUVs(uv, a); }
                else mesh.SetUVs(uv, u);
            }
            var bw = Read(12);
            var bi = Read(13);
            if (bw != null && bi != null)
            {
                var a = new BoneWeight[vcount];
                for (int i = 0; i < vcount; i++)
                    a[i] = new BoneWeight
                    {
                        weight0 = bw[i].x, weight1 = bw[i].y, weight2 = bw[i].z, weight3 = bw[i].w,
                        boneIndex0 = (int)bi[i].x, boneIndex1 = (int)bi[i].y, boneIndex2 = (int)bi[i].z, boneIndex3 = (int)bi[i].w,
                    };
                mesh.boneWeights = a;
            }
        }

        static int FormatSize(int f) => (VertexAttributeFormat)f switch
        {
            VertexAttributeFormat.Float32 or VertexAttributeFormat.UInt32 or VertexAttributeFormat.SInt32 => 4,
            VertexAttributeFormat.Float16 or VertexAttributeFormat.UNorm16 or VertexAttributeFormat.SNorm16
                or VertexAttributeFormat.UInt16 or VertexAttributeFormat.SInt16 => 2,
            _ => 1,
        };

        static float Decode(byte[] b, int at, int f)
        {
            switch ((VertexAttributeFormat)f)
            {
                case VertexAttributeFormat.Float32: return BinaryPrimitives.ReadSingleLittleEndian(b.AsSpan(at));
                case VertexAttributeFormat.Float16: return (float)BinaryPrimitives.ReadHalfLittleEndian(b.AsSpan(at));
                case VertexAttributeFormat.UNorm8: return b[at] / 255f;
                case VertexAttributeFormat.SNorm8: return Math.Max((sbyte)b[at] / 127f, -1f);
                case VertexAttributeFormat.UNorm16: return BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at)) / 65535f;
                case VertexAttributeFormat.SNorm16: return Math.Max(BinaryPrimitives.ReadInt16LittleEndian(b.AsSpan(at)) / 32767f, -1f);
                case VertexAttributeFormat.UInt8: return b[at];
                case VertexAttributeFormat.SInt8: return (sbyte)b[at];
                case VertexAttributeFormat.UInt16: return BinaryPrimitives.ReadUInt16LittleEndian(b.AsSpan(at));
                case VertexAttributeFormat.SInt16: return BinaryPrimitives.ReadInt16LittleEndian(b.AsSpan(at));
                case VertexAttributeFormat.UInt32: return BinaryPrimitives.ReadUInt32LittleEndian(b.AsSpan(at));
                case VertexAttributeFormat.SInt32: return BinaryPrimitives.ReadInt32LittleEndian(b.AsSpan(at));
                default: return 0;
            }
        }
    }
}
