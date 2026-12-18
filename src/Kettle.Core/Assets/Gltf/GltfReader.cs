using System;
using System.Buffers.Binary;
using System.Collections.Generic;
using System.IO;
using System.Numerics;
using System.Text;
using System.Text.Json;

namespace Kettle.Assets.Gltf
{
    /// <summary>
    /// Reads glTF 2.0 (<c>.gltf</c> with its <c>.bin</c> and images beside it or as data URIs, or a binary <c>.glb</c>)
    /// into a <see cref="GltfModel"/>. Written for Kettle from the Khronos glTF 2.0 specification. Supports every accessor
    /// type and component type with normalisation, byte strides, sparse accessors, triangle lists / strips / fans, node
    /// matrices, skins, LINEAR / STEP / CUBICSPLINE animation, and KHR_materials_unlit / emissive_strength.
    /// KHR_texture_transform is noted and ignored.
    /// Morph targets and cameras are noted and skipped.
    /// </summary>
    public static class GltfReader
    {
        public static GltfModel Load(string path)
        {
            var bytes = File.ReadAllBytes(path);
            return Read(bytes, Path.GetDirectoryName(Path.GetFullPath(path)), path);
        }

        /// <summary>Reads a .glb or .gltf held in memory; <paramref name="folder"/> resolves relative URIs (null = none).</summary>
        public static GltfModel Read(byte[] bytes, string folder, string sourceName = null)
        {
            string json; byte[] bin = null;
            if (bytes.Length >= 12 && BinaryPrimitives.ReadUInt32LittleEndian(bytes) == 0x46546C67)   // "glTF"
            {
                uint version = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(4));
                if (version != 2) throw new InvalidDataException($"glb version {version} (only 2 is read)");
                int at = 12; json = null;
                while (at + 8 <= bytes.Length)
                {
                    int len = (int)BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at));
                    uint type = BinaryPrimitives.ReadUInt32LittleEndian(bytes.AsSpan(at + 4));
                    if (at + 8 + len > bytes.Length) throw new InvalidDataException("glb chunk runs past the end");
                    if (type == 0x4E4F534A) json = Encoding.UTF8.GetString(bytes, at + 8, len);
                    else if (type == 0x004E4942 && bin == null) bin = bytes.AsSpan(at + 8, len).ToArray();
                    at += 8 + len;
                }
                if (json == null) throw new InvalidDataException("glb without a JSON chunk");
            }
            else json = Encoding.UTF8.GetString(bytes);
            using var doc = JsonDocument.Parse(json, new JsonDocumentOptions { AllowTrailingCommas = true });
            var r = new Reader(doc.RootElement, bin, folder) { Model = { Source = sourceName } };
            r.ReadAll();
            return r.Model;
        }

        sealed class Reader
        {
            public readonly GltfModel Model = new GltfModel();
            readonly JsonElement root;
            readonly byte[] glbBin;
            readonly string folder;
            readonly List<byte[]> buffers = new List<byte[]>();

            public Reader(JsonElement root, byte[] glbBin, string folder) { this.root = root; this.glbBin = glbBin; this.folder = folder; }

            JsonElement Arr(string name) => root.TryGetProperty(name, out var a) && a.ValueKind == JsonValueKind.Array ? a : default;
            static int Count(JsonElement a) => a.ValueKind == JsonValueKind.Array ? a.GetArrayLength() : 0;
            static int Int(JsonElement e, string n, int d = -1) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetInt32() : d;
            static float Flt(JsonElement e, string n, float d) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.Number ? v.GetSingle() : d;
            static string Str(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            static bool Bool(JsonElement e, string n) => e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.True;
            static float[] Floats(JsonElement e, string n)
            {
                if (!e.TryGetProperty(n, out var a) || a.ValueKind != JsonValueKind.Array) return null;
                var f = new float[a.GetArrayLength()]; int i = 0;
                foreach (var x in a.EnumerateArray()) f[i++] = x.GetSingle();
                return f;
            }

            public void ReadAll()
            {
                var asset = root.TryGetProperty("asset", out var aa) ? aa : default;
                if (asset.ValueKind == JsonValueKind.Object && Str(asset, "version") is string ver && !ver.StartsWith("2")) throw new InvalidDataException($"glTF version {ver} (only 2.x is read)");
                if (root.TryGetProperty("extensionsRequired", out var req))
                    foreach (var x in req.EnumerateArray())
                        if (x.GetString() != "KHR_materials_unlit") Model.Notes.Add($"required extension {x.GetString()} isn't supported; the model may look wrong");
                foreach (var b in EnumerateOrEmpty(Arr("buffers"))) buffers.Add(LoadBuffer(b));
                foreach (var im in EnumerateOrEmpty(Arr("images"))) Model.Images.Add(LoadImage(im));
                foreach (var t in EnumerateOrEmpty(Arr("textures"))) Model.Textures.Add(LoadTexture(t));
                foreach (var m in EnumerateOrEmpty(Arr("materials"))) Model.Materials.Add(LoadMaterial(m));
                foreach (var m in EnumerateOrEmpty(Arr("meshes"))) Model.Meshes.Add(LoadMesh(m));
                LoadNodes();
                foreach (var s in EnumerateOrEmpty(Arr("skins"))) Model.Skins.Add(LoadSkin(s));
                foreach (var a in EnumerateOrEmpty(Arr("animations"))) Model.Animations.Add(LoadAnimation(a));
                LoadScene();
                if (Count(Arr("cameras")) > 0) Model.Notes.Add("cameras skipped");
            }

            static IEnumerable<JsonElement> EnumerateOrEmpty(JsonElement a)
            {
                if (a.ValueKind != JsonValueKind.Array) yield break;
                foreach (var x in a.EnumerateArray()) yield return x;
            }

            // ------------------------------------------------------------------ buffers and images

            byte[] LoadBuffer(JsonElement b)
            {
                string uri = Str(b, "uri");
                if (uri == null) return glbBin ?? throw new InvalidDataException("a buffer without a uri needs a glb BIN chunk");
                return LoadUri(uri) ?? throw new FileNotFoundException($"glTF buffer '{uri}' not found");
            }

            byte[] LoadUri(string uri)
            {
                if (uri.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
                {
                    int comma = uri.IndexOf(',');
                    if (comma < 0 || !uri.Substring(0, comma).EndsWith(";base64", StringComparison.OrdinalIgnoreCase)) return null;
                    return Convert.FromBase64String(uri.Substring(comma + 1));
                }
                if (folder == null) return null;
                string p = Path.Combine(folder, Uri.UnescapeDataString(uri).Replace('/', Path.DirectorySeparatorChar));
                return File.Exists(p) ? File.ReadAllBytes(p) : null;
            }

            GltfImage LoadImage(JsonElement im)
            {
                var img = new GltfImage { Name = Str(im, "name"), MimeType = Str(im, "mimeType"), Uri = Str(im, "uri") };
                int bv = Int(im, "bufferView");
                if (bv >= 0) img.Data = ViewBytes(bv).ToArray();
                else if (img.Uri != null) img.Data = LoadUri(img.Uri);
                if (img.Data == null) Model.Notes.Add($"image {img.Name ?? img.Uri} not found");
                return img;
            }

            GltfTexture LoadTexture(JsonElement t)
            {
                var tex = new GltfTexture { Image = Int(t, "source") };
                int s = Int(t, "sampler");
                var samplers = Arr("samplers");
                if (s >= 0 && s < Count(samplers))
                {
                    var sm = samplers[s];
                    tex.WrapS = Wrap(Int(sm, "wrapS", 10497)); tex.WrapT = Wrap(Int(sm, "wrapT", 10497));
                    tex.Nearest = Int(sm, "magFilter", 9729) == 9728;
                }
                return tex;
            }

            static GltfWrap Wrap(int v) => v == 33071 ? GltfWrap.Clamp : v == 33648 ? GltfWrap.Mirror : GltfWrap.Repeat;

            // ------------------------------------------------------------------ materials

            GltfTextureRef TexRef(JsonElement parent, string n)
            {
                if (!parent.TryGetProperty(n, out var t) || t.ValueKind != JsonValueKind.Object) return GltfTextureRef.None;
                if (t.TryGetProperty("extensions", out var ext) && ext.TryGetProperty("KHR_texture_transform", out _)) Model.Notes.Add($"{n}: KHR_texture_transform ignored");
                return new GltfTextureRef { Texture = Int(t, "index"), TexCoord = Math.Max(0, Int(t, "texCoord", 0)) };
            }

            GltfMaterial LoadMaterial(JsonElement m)
            {
                var mat = new GltfMaterial { Name = Str(m, "name") };
                if (m.TryGetProperty("pbrMetallicRoughness", out var pbr))
                {
                    var bc = Floats(pbr, "baseColorFactor");
                    if (bc != null && bc.Length == 4) mat.BaseColor = new Vector4(bc[0], bc[1], bc[2], bc[3]);
                    mat.BaseColorTexture = TexRef(pbr, "baseColorTexture");
                    mat.Metallic = Flt(pbr, "metallicFactor", 1f);
                    mat.Roughness = Flt(pbr, "roughnessFactor", 1f);
                    mat.MetallicRoughnessTexture = TexRef(pbr, "metallicRoughnessTexture");
                }
                else { mat.BaseColorTexture = GltfTextureRef.None; mat.MetallicRoughnessTexture = GltfTextureRef.None; }
                mat.NormalTexture = TexRef(m, "normalTexture");
                if (m.TryGetProperty("normalTexture", out var nt)) mat.NormalScale = Flt(nt, "scale", 1f);
                mat.OcclusionTexture = TexRef(m, "occlusionTexture");
                if (m.TryGetProperty("occlusionTexture", out var ot)) mat.OcclusionStrength = Flt(ot, "strength", 1f);
                mat.EmissiveTexture = TexRef(m, "emissiveTexture");
                var em = Floats(m, "emissiveFactor");
                if (em != null && em.Length == 3) mat.Emissive = new Vector3(em[0], em[1], em[2]);
                mat.AlphaMode = Str(m, "alphaMode") switch { "MASK" => GltfAlphaMode.Mask, "BLEND" => GltfAlphaMode.Blend, _ => GltfAlphaMode.Opaque };
                mat.AlphaCutoff = Flt(m, "alphaCutoff", 0.5f);
                mat.DoubleSided = Bool(m, "doubleSided");
                if (m.TryGetProperty("extensions", out var ext))
                {
                    if (ext.TryGetProperty("KHR_materials_unlit", out _)) mat.Unlit = true;
                    if (ext.TryGetProperty("KHR_materials_emissive_strength", out var es)) mat.Emissive *= Flt(es, "emissiveStrength", 1f);
                }
                return mat;
            }

            // ------------------------------------------------------------------ meshes

            GltfMesh LoadMesh(JsonElement m)
            {
                var mesh = new GltfMesh { Name = Str(m, "name") };
                foreach (var p in EnumerateOrEmpty(m.TryGetProperty("primitives", out var ps) ? ps : default))
                {
                    int mode = Int(p, "mode", 4);
                    if (mode < 4) { Model.Notes.Add($"mesh {mesh.Name}: a primitive of points or lines skipped"); continue; }
                    if (!p.TryGetProperty("attributes", out var at) || Int(at, "POSITION") < 0) { Model.Notes.Add($"mesh {mesh.Name}: a primitive without positions skipped"); continue; }
                    var prim = new GltfPrimitive { Material = Int(p, "material") };
                    prim.Positions = ToVec3(ReadAccessor(Int(at, "POSITION"), out _));
                    int n = prim.Positions.Length;
                    if (Int(at, "NORMAL") is int ni && ni >= 0) prim.Normals = ToVec3(ReadAccessor(ni, out _));
                    if (Int(at, "TANGENT") is int ti && ti >= 0) prim.Tangents = ToVec4(ReadAccessor(ti, out _), 4);
                    if (Int(at, "TEXCOORD_0") is int u0 && u0 >= 0) prim.UV0 = ToVec2(ReadAccessor(u0, out _));
                    if (Int(at, "TEXCOORD_1") is int u1 && u1 >= 0) prim.UV1 = ToVec2(ReadAccessor(u1, out _));
                    if (Int(at, "COLOR_0") is int ci && ci >= 0) { var c = ReadAccessor(ci, out int cc); prim.Colors = ToVec4(c, cc); }
                    if (Int(at, "JOINTS_0") is int ji && ji >= 0)
                    {
                        var j = ReadAccessor(ji, out int jc);
                        prim.Joints = new int[n * 4];
                        for (int v = 0; v < n; v++) for (int k = 0; k < Math.Min(4, jc); k++) prim.Joints[v * 4 + k] = (int)j[v * jc + k];
                    }
                    if (Int(at, "WEIGHTS_0") is int wi && wi >= 0)
                    {
                        var w = ReadAccessor(wi, out int wc);
                        prim.Weights = new float[n * 4];
                        for (int v = 0; v < n; v++)
                        {
                            float sum = 0;
                            for (int k = 0; k < Math.Min(4, wc); k++) { prim.Weights[v * 4 + k] = w[v * wc + k]; sum += w[v * wc + k]; }
                            if (sum > 0 && Math.Abs(sum - 1) > 1e-4f) for (int k = 0; k < 4; k++) prim.Weights[v * 4 + k] /= sum;
                        }
                    }
                    if (at.TryGetProperty("JOINTS_1", out _)) Model.Notes.Add($"mesh {mesh.Name}: only the first four joint influences are used");
                    if (p.TryGetProperty("targets", out _)) Model.Notes.Add($"mesh {mesh.Name}: morph targets skipped");
                    int[] idx;
                    int ii = Int(p, "indices");
                    if (ii >= 0) { var f = ReadAccessor(ii, out _); idx = new int[f.Length]; for (int i = 0; i < f.Length; i++) idx[i] = (int)f[i]; }
                    else { idx = new int[n]; for (int i = 0; i < n; i++) idx[i] = i; }
                    prim.Indices = mode switch { 5 => Strip(idx), 6 => Fan(idx), _ => idx };
                    mesh.Primitives.Add(prim);
                }
                return mesh;
            }

            static int[] Strip(int[] s)
            {
                if (s.Length < 3) return Array.Empty<int>();
                var o = new int[(s.Length - 2) * 3];
                for (int i = 0; i < s.Length - 2; i++)
                {
                    bool even = (i & 1) == 0;
                    o[i * 3] = s[i]; o[i * 3 + 1] = even ? s[i + 1] : s[i + 2]; o[i * 3 + 2] = even ? s[i + 2] : s[i + 1];
                }
                return o;
            }

            static int[] Fan(int[] s)
            {
                if (s.Length < 3) return Array.Empty<int>();
                var o = new int[(s.Length - 2) * 3];
                for (int i = 0; i < s.Length - 2; i++) { o[i * 3] = s[0]; o[i * 3 + 1] = s[i + 1]; o[i * 3 + 2] = s[i + 2]; }
                return o;
            }

            static Vector2[] ToVec2(float[] f) { var o = new Vector2[f.Length / 2]; for (int i = 0; i < o.Length; i++) o[i] = new Vector2(f[i * 2], f[i * 2 + 1]); return o; }
            static Vector3[] ToVec3(float[] f) { var o = new Vector3[f.Length / 3]; for (int i = 0; i < o.Length; i++) o[i] = new Vector3(f[i * 3], f[i * 3 + 1], f[i * 3 + 2]); return o; }
            static Vector4[] ToVec4(float[] f, int comps)
            {
                var o = new Vector4[f.Length / comps];
                for (int i = 0; i < o.Length; i++) o[i] = new Vector4(f[i * comps], f[i * comps + 1], f[i * comps + 2], comps > 3 ? f[i * comps + 3] : 1f);
                return o;
            }

            // ------------------------------------------------------------------ accessors

            ReadOnlySpan<byte> ViewBytes(int view)
            {
                var bv = Arr("bufferViews")[view];
                int buf = Int(bv, "buffer"), off = Math.Max(0, Int(bv, "byteOffset", 0)), len = Int(bv, "byteLength");
                var b = buffers[buf];
                if (off + len > b.Length) throw new InvalidDataException($"bufferView {view} runs past its buffer");
                return b.AsSpan(off, len);
            }

            static int Components(string type) => type switch { "SCALAR" => 1, "VEC2" => 2, "VEC3" => 3, "VEC4" => 4, "MAT2" => 4, "MAT3" => 9, "MAT4" => 16, _ => throw new InvalidDataException($"accessor type {type}") };
            static int ComponentSize(int ct) => ct switch { 5120 or 5121 => 1, 5122 or 5123 => 2, 5125 or 5126 => 4, _ => throw new InvalidDataException($"component type {ct}") };

            static float ReadComponent(ReadOnlySpan<byte> s, int ct, bool normalized) => ct switch
            {
                5126 => BinaryPrimitives.ReadSingleLittleEndian(s),
                5121 => normalized ? s[0] / 255f : s[0],
                5120 => normalized ? Math.Max((sbyte)s[0] / 127f, -1f) : (sbyte)s[0],
                5123 => normalized ? BinaryPrimitives.ReadUInt16LittleEndian(s) / 65535f : BinaryPrimitives.ReadUInt16LittleEndian(s),
                5122 => normalized ? Math.Max(BinaryPrimitives.ReadInt16LittleEndian(s) / 32767f, -1f) : BinaryPrimitives.ReadInt16LittleEndian(s),
                5125 => BinaryPrimitives.ReadUInt32LittleEndian(s),
                _ => 0,
            };

            /// <summary>An accessor's values as floats, `comps` per element (matrices column by column, as stored).</summary>
            float[] ReadAccessor(int index, out int comps)
            {
                var a = Arr("accessors")[index];
                int count = Int(a, "count", 0), ct = Int(a, "componentType");
                comps = Components(Str(a, "type"));
                bool norm = Bool(a, "normalized");
                var o = new float[count * comps];
                int bv = Int(a, "bufferView");
                if (bv >= 0)
                {
                    var view = ViewBytes(bv);
                    int off = Math.Max(0, Int(a, "byteOffset", 0)), cs = ComponentSize(ct);
                    int stride = Int(Arr("bufferViews")[bv], "byteStride", 0);
                    if (stride <= 0) stride = cs * comps;
                    // matrices of 1- or 2-byte components pad each column to 4 bytes (spec 3.6.2.4); only MAT2/MAT3 are affected
                    for (int e = 0; e < count; e++)
                        for (int c = 0; c < comps; c++)
                        {
                            int at = off + e * stride + c * cs;
                            if (at + cs > view.Length) throw new InvalidDataException($"accessor {index} runs past its bufferView");
                            o[e * comps + c] = ReadComponent(view.Slice(at, cs), ct, norm);
                        }
                }
                if (a.TryGetProperty("sparse", out var sp))
                {
                    int sc = Int(sp, "count", 0);
                    var ix = sp.GetProperty("indices"); var vx = sp.GetProperty("values");
                    var iv = ViewBytes(Int(ix, "bufferView")).Slice(Math.Max(0, Int(ix, "byteOffset", 0)));
                    var vv = ViewBytes(Int(vx, "bufferView")).Slice(Math.Max(0, Int(vx, "byteOffset", 0)));
                    int ict = Int(ix, "componentType"), ics = ComponentSize(ict), vcs = ComponentSize(ct);
                    for (int s = 0; s < sc; s++)
                    {
                        int target = (int)ReadComponent(iv.Slice(s * ics, ics), ict, false);
                        for (int c = 0; c < comps; c++) o[target * comps + c] = ReadComponent(vv.Slice((s * comps + c) * vcs, vcs), ct, norm);
                    }
                }
                return o;
            }

            // ------------------------------------------------------------------ nodes, skins, scenes

            void LoadNodes()
            {
                var nodes = Arr("nodes");
                int n = Count(nodes);
                for (int i = 0; i < n; i++)
                {
                    var e = nodes[i];
                    var node = new GltfNode { Name = Str(e, "name") ?? $"node {i}", Mesh = Int(e, "mesh"), Skin = Int(e, "skin") };
                    var mtx = Floats(e, "matrix");
                    if (mtx != null && mtx.Length == 16)
                    {
                        // glTF stores column-major column-vector matrices: read straight into System.Numerics' row-vector layout
                        var m = new Matrix4x4(mtx[0], mtx[1], mtx[2], mtx[3], mtx[4], mtx[5], mtx[6], mtx[7], mtx[8], mtx[9], mtx[10], mtx[11], mtx[12], mtx[13], mtx[14], mtx[15]);
                        if (Matrix4x4.Decompose(m, out var s, out var q, out var t)) { node.Scale = s; node.Rotation = q; node.Translation = t; }
                        else Model.Notes.Add($"node {node.Name}: a matrix that isn't translation/rotation/scale");
                    }
                    else
                    {
                        var t = Floats(e, "translation"); if (t?.Length == 3) node.Translation = new Vector3(t[0], t[1], t[2]);
                        var r = Floats(e, "rotation"); if (r?.Length == 4) node.Rotation = Quaternion.Normalize(new Quaternion(r[0], r[1], r[2], r[3]));
                        var s = Floats(e, "scale"); if (s?.Length == 3) node.Scale = new Vector3(s[0], s[1], s[2]);
                    }
                    if (e.TryGetProperty("children", out var ch))
                    {
                        node.Children = new int[ch.GetArrayLength()]; int k = 0;
                        foreach (var c in ch.EnumerateArray()) node.Children[k++] = c.GetInt32();
                    }
                    Model.Nodes.Add(node);
                }
                for (int i = 0; i < n; i++)
                    foreach (int c in Model.Nodes[i].Children)
                        if (c >= 0 && c < n) Model.Nodes[c].Parent = i;
            }

            GltfSkin LoadSkin(JsonElement s)
            {
                var skin = new GltfSkin { Name = Str(s, "name"), SkeletonRoot = Int(s, "skeleton") };
                var j = s.GetProperty("joints");
                skin.Joints = new int[j.GetArrayLength()]; int k = 0;
                foreach (var x in j.EnumerateArray()) skin.Joints[k++] = x.GetInt32();
                skin.InverseBind = new Matrix4x4[skin.Joints.Length];
                int ib = Int(s, "inverseBindMatrices");
                if (ib >= 0)
                {
                    var f = ReadAccessor(ib, out _);
                    for (int i = 0; i < skin.Joints.Length; i++)
                    {
                        int o = i * 16;
                        skin.InverseBind[i] = new Matrix4x4(f[o], f[o + 1], f[o + 2], f[o + 3], f[o + 4], f[o + 5], f[o + 6], f[o + 7], f[o + 8], f[o + 9], f[o + 10], f[o + 11], f[o + 12], f[o + 13], f[o + 14], f[o + 15]);
                    }
                }
                else for (int i = 0; i < skin.InverseBind.Length; i++) skin.InverseBind[i] = Matrix4x4.Identity;
                return skin;
            }

            GltfAnimation LoadAnimation(JsonElement a)
            {
                var anim = new GltfAnimation { Name = Str(a, "name") ?? $"animation {Model.Animations.Count}" };
                var samplers = a.GetProperty("samplers");
                foreach (var c in EnumerateOrEmpty(a.TryGetProperty("channels", out var cs) ? cs : default))
                {
                    var target = c.GetProperty("target");
                    int node = Int(target, "node");
                    if (node < 0) continue;
                    string path = Str(target, "path");
                    if (path == "weights") { Model.Notes.Add($"animation {anim.Name}: morph weights skipped"); continue; }
                    var sm = samplers[Int(c, "sampler")];
                    var ch = new GltfChannel
                    {
                        Node = node,
                        Path = path switch { "translation" => GltfPath.Translation, "rotation" => GltfPath.Rotation, _ => GltfPath.Scale },
                        Interpolation = Str(sm, "interpolation") switch { "STEP" => GltfInterpolation.Step, "CUBICSPLINE" => GltfInterpolation.CubicSpline, _ => GltfInterpolation.Linear },
                        Times = ReadAccessor(Int(sm, "input"), out _),
                        Values = ReadAccessor(Int(sm, "output"), out _),
                    };
                    if (ch.Times.Length > 0) anim.Length = Math.Max(anim.Length, ch.Times[^1]);
                    anim.Channels.Add(ch);
                }
                return anim;
            }

            void LoadScene()
            {
                var scenes = Arr("scenes");
                int si = Int(root, "scene", 0);
                if (si >= 0 && si < Count(scenes) && scenes[si].TryGetProperty("nodes", out var ns))
                {
                    Model.SceneRoots = new int[ns.GetArrayLength()]; int k = 0;
                    foreach (var x in ns.EnumerateArray()) Model.SceneRoots[k++] = x.GetInt32();
                }
                else
                {
                    var roots = new List<int>();
                    for (int i = 0; i < Model.Nodes.Count; i++) if (Model.Nodes[i].Parent < 0) roots.Add(i);
                    Model.SceneRoots = roots.ToArray();
                }
            }
        }
    }
}
