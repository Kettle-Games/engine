using System;
using System.Collections.Generic;
using System.IO;
using Kettle.Assets.Gltf;
using UnityEngine;
using NV3 = System.Numerics.Vector3;
using NQ = System.Numerics.Quaternion;
using NM = System.Numerics.Matrix4x4;

namespace Kettle.Compat.Loading
{
    /// <summary>
    /// A glTF model (<see cref="GltfReader"/>) as scene objects: a GameObject per node with its transform, meshes with one
    /// submesh per primitive, lit materials from the PBR values (base colour, metal / roughness, normal, occlusion and
    /// emission maps, alpha modes, double-sided), skinned meshes on their joints. glTF's right-handed space becomes the
    /// scene's left-handed one by mirroring X (positions, rotations, bind matrices) and flipping the triangle winding,
    /// so a model's front (+Z in glTF) stays the scene's forward (+Z).
    /// Animations become clips on a <see cref="ModelAnimator"/> on the root.
    /// </summary>
    public static class GltfImport
    {
        public sealed class Result
        {
            public GameObject Root;
            public GltfModel Model;
            /// <summary>The GameObject of each glTF node, by node index.</summary>
            public Transform[] Nodes;
            public readonly List<Mesh> Meshes = new List<Mesh>();
            public readonly List<Material> Materials = new List<Material>();
        }

        public static Result Instantiate(string path, Transform parent = null)
        {
            var model = GltfReader.Load(path);
            foreach (var n in model.Notes) Log.Info($"glTF {Path.GetFileName(path)}: {n}");
            var r = Build(model, Path.GetFileNameWithoutExtension(path), parent);
            Log.Info($"glTF: {Path.GetFileName(path)}: {model.Nodes.Count} nodes, {model.Meshes.Count} meshes, {model.Materials.Count} materials, {model.Skins.Count} skins, {model.Animations.Count} animations");
            return r;
        }

        public static Result Build(GltfModel model, string name, Transform parent = null)
        {
            var r = new Result { Model = model };
            r.Root = new GameObject(name);
            if (parent != null) r.Root.transform.SetParent(parent, false);
            // textures as they are used: a base colour map is sRGB, the others are data
            var texCache = new Dictionary<(int, bool), Texture2D>();
            foreach (var m in model.Materials) r.Materials.Add(MakeMaterial(model, m, texCache));
            // nodes, parents first
            r.Nodes = new Transform[model.Nodes.Count];
            for (int i = 0; i < model.Nodes.Count; i++) MakeNode(model, i, r);
            foreach (int root in model.SceneRoots) if (root >= 0 && root < r.Nodes.Length) r.Nodes[root].SetParent(r.Root.transform, false);
            // meshes (a skinned mesh needs its skin's joints)
            var meshCache = new Dictionary<int, Mesh>();
            for (int i = 0; i < model.Nodes.Count; i++)
            {
                var node = model.Nodes[i];
                if (node.Mesh < 0) continue;
                var gm = model.Meshes[node.Mesh];
                var skin = node.Skin >= 0 && node.Skin < model.Skins.Count ? model.Skins[node.Skin] : null;
                if (!meshCache.TryGetValue(node.Mesh * 1000 + node.Skin, out var mesh))
                {
                    mesh = MakeMesh(gm, skin);
                    meshCache[node.Mesh * 1000 + node.Skin] = mesh;
                    r.Meshes.Add(mesh);
                }
                var mats = new Material[gm.Primitives.Count];
                for (int p = 0; p < mats.Length; p++)
                {
                    int mi = gm.Primitives[p].Material;
                    mats[p] = mi >= 0 && mi < r.Materials.Count ? r.Materials[mi] : DefaultMaterial();
                }
                var go = r.Nodes[i].gameObject;
                if (skin != null)
                {
                    var smr = go.AddComponent<SkinnedMeshRenderer>();
                    var bones = new Transform[skin.Joints.Length];
                    for (int j = 0; j < bones.Length; j++) bones[j] = r.Nodes[skin.Joints[j]];
                    smr.bones = bones;
                    smr.rootBone = skin.SkeletonRoot >= 0 ? r.Nodes[skin.SkeletonRoot] : bones.Length > 0 ? bones[0] : go.transform;
                    smr.sharedMesh = mesh;
                    smr.sharedMaterials = mats;
                }
                else
                {
                    go.AddComponent<MeshFilter>().sharedMesh = mesh;
                    go.AddComponent<MeshRenderer>().sharedMaterials = mats;
                }
            }
            if (model.Animations.Count > 0)
            {
                var anim = r.Root.AddComponent<ModelAnimator>();
                anim.Setup(model, r.Nodes);
            }
            return r;
        }

        // ------------------------------------------------------------------ space

        public static Vector3 Pos(NV3 v) => new Vector3(-v.X, v.Y, v.Z);
        public static Quaternion Rot(NQ q) => new Quaternion(q.X, -q.Y, -q.Z, q.W);

        /// <summary>A glTF matrix (System.Numerics, row-vector) as a scene matrix (column-vector), mirrored in X.</summary>
        public static Matrix4x4 Mat(NM n)
        {
            var m = new Matrix4x4();
            for (int row = 0; row < 4; row++)
                for (int col = 0; col < 4; col++)
                {
                    float v = Get(n, col, row);   // transpose: row-vector → column-vector
                    if ((row == 0) != (col == 0)) v = -v;   // S·M·S with S = diag(-1, 1, 1, 1)
                    m[row, col] = v;
                }
            return m;
        }

        static float Get(NM n, int r, int c) => (r, c) switch
        {
            (0, 0) => n.M11, (0, 1) => n.M12, (0, 2) => n.M13, (0, 3) => n.M14,
            (1, 0) => n.M21, (1, 1) => n.M22, (1, 2) => n.M23, (1, 3) => n.M24,
            (2, 0) => n.M31, (2, 1) => n.M32, (2, 2) => n.M33, (2, 3) => n.M34,
            (3, 0) => n.M41, (3, 1) => n.M42, (3, 2) => n.M43, _ => n.M44,
        };

        // ------------------------------------------------------------------ nodes and meshes

        static void MakeNode(GltfModel model, int i, Result r)
        {
            if (r.Nodes[i] != null) return;
            var n = model.Nodes[i];
            var go = new GameObject(n.Name);
            var t = go.transform;
            if (n.Parent >= 0) { MakeNode(model, n.Parent, r); t.SetParent(r.Nodes[n.Parent], false); }
            t.localPosition = Pos(n.Translation);
            t.localRotation = Rot(n.Rotation);
            t.localScale = new Vector3(n.Scale.X, n.Scale.Y, n.Scale.Z);
            r.Nodes[i] = t;
        }

        static Mesh MakeMesh(GltfMesh gm, GltfSkin skin)
        {
            var mesh = new Mesh { name = gm.Name ?? "glTF mesh" };
            var pos = new List<Vector3>(); var nor = new List<Vector3>(); var tan = new List<Vector4>(); var uv0 = new List<Vector2>(); var uv1 = new List<Vector2>(); var col = new List<Color>();
            var bw = new List<BoneWeight>();
            bool anyNormals = false, anyTangents = false, anyUv1 = false, anyColor = false;
            foreach (var p in gm.Primitives) { anyNormals |= p.Normals != null; anyTangents |= p.Tangents != null; anyUv1 |= p.UV1 != null; anyColor |= p.Colors != null; }
            var tris = new List<int[]>();
            foreach (var p in gm.Primitives)
            {
                int b = pos.Count, n = p.Positions.Length;
                for (int v = 0; v < n; v++)
                {
                    pos.Add(Pos(p.Positions[v]));
                    nor.Add(p.Normals != null ? Pos(p.Normals[v]) : Vector3.up);
                    if (anyTangents) { var tg = p.Tangents != null ? p.Tangents[v] : new System.Numerics.Vector4(1, 0, 0, 1); tan.Add(new Vector4(-tg.X, tg.Y, tg.Z, -tg.W)); }
                    var u = p.UV0 != null ? p.UV0[v] : default; uv0.Add(new Vector2(u.X, 1 - u.Y));
                    if (anyUv1) { var u1 = p.UV1 != null ? p.UV1[v] : default; uv1.Add(new Vector2(u1.X, 1 - u1.Y)); }
                    if (anyColor) { var c = p.Colors != null ? p.Colors[v] : System.Numerics.Vector4.One; col.Add(new Color(c.X, c.Y, c.Z, c.W)); }
                    if (skin != null)
                    {
                        var w = new BoneWeight();
                        if (p.Joints != null && p.Weights != null)
                        {
                            int o = v * 4;
                            w.boneIndex0 = p.Joints[o]; w.weight0 = p.Weights[o];
                            w.boneIndex1 = p.Joints[o + 1]; w.weight1 = p.Weights[o + 1];
                            w.boneIndex2 = p.Joints[o + 2]; w.weight2 = p.Weights[o + 2];
                            w.boneIndex3 = p.Joints[o + 3]; w.weight3 = p.Weights[o + 3];
                        }
                        else w.weight0 = 1;
                        bw.Add(w);
                    }
                }
                // mirrored space: the same faces wind the other way
                var t = new int[p.Indices.Length];
                for (int k = 0; k + 2 < p.Indices.Length; k += 3) { t[k] = b + p.Indices[k]; t[k + 1] = b + p.Indices[k + 2]; t[k + 2] = b + p.Indices[k + 1]; }
                tris.Add(t);
            }
            if (pos.Count > 65535) mesh.indexFormat = UnityEngine.Rendering.IndexFormat.UInt32;
            mesh.SetVertices(pos);
            mesh.SetNormals(nor);
            mesh.SetUVs(0, uv0);
            if (anyUv1) mesh.SetUVs(1, uv1);
            if (anyColor) mesh.SetColors(col);
            if (anyTangents) mesh.SetTangents(tan);
            mesh.subMeshCount = tris.Count;
            for (int s = 0; s < tris.Count; s++) mesh.SetTriangles(tris[s], s);
            if (!anyNormals) mesh.RecalculateNormals();
            if (skin != null)
            {
                mesh.boneWeights = bw.ToArray();
                var bp = new Matrix4x4[skin.InverseBind.Length];
                for (int j = 0; j < bp.Length; j++) bp[j] = Mat(skin.InverseBind[j]);
                mesh.bindposes = bp;
            }
            mesh.RecalculateBounds();
            return mesh;
        }

        // ------------------------------------------------------------------ materials

        static Material defaultMat;
        static Material DefaultMaterial() => defaultMat ??= new Material(Shader.Find("Universal Render Pipeline/Lit")) { name = "glTF default" };

        static Color Gamma(System.Numerics.Vector4 c) => new Color(Mathf.LinearToGammaSpace(c.X), Mathf.LinearToGammaSpace(c.Y), Mathf.LinearToGammaSpace(c.Z), c.W);

        static Material MakeMaterial(GltfModel model, GltfMaterial g, Dictionary<(int, bool), Texture2D> cache)
        {
            var shader = Shader.Find(g.Unlit ? "Universal Render Pipeline/Unlit" : "Universal Render Pipeline/Lit") ?? Shader.Find("Universal Render Pipeline/Lit");
            var m = new Material(shader) { name = g.Name ?? "glTF material" };
            m.SetColor("_BaseColor", Gamma(g.BaseColor));
            m.SetColor("_Color", Gamma(g.BaseColor));
            if (Tex(model, g.BaseColorTexture, false, cache) is Texture2D bt) { m.SetTexture("_BaseMap", bt); m.SetTexture("_MainTex", bt); }
            m.SetFloat("_Metallic", g.Metallic);
            m.SetFloat("_Smoothness", 1f - g.Roughness);
            if (g.MetallicRoughnessTexture.Valid && MetalSmooth(model, g, cache) is Texture2D ms)
            {
                // URP reads metal from R and smoothness from A; glTF keeps roughness in G and metal in B
                m.SetTexture("_MetallicGlossMap", ms); m.EnableKeyword("_METALLICSPECGLOSSMAP");
                m.SetFloat("_Metallic", 1f); m.SetFloat("_Smoothness", 1f);
            }
            if (Tex(model, g.NormalTexture, true, cache) is Texture2D nt) { m.SetTexture("_BumpMap", nt); m.SetFloat("_BumpScale", g.NormalScale); m.EnableKeyword("_NORMALMAP"); }
            if (g.OcclusionTexture.Valid && Occlusion(model, g, cache) is Texture2D ot) { m.SetTexture("_OcclusionMap", ot); m.SetFloat("_OcclusionStrength", g.OcclusionStrength); m.EnableKeyword("_OCCLUSIONMAP"); }
            if (g.Emissive != System.Numerics.Vector3.Zero || g.EmissiveTexture.Valid)
            {
                var e = g.Emissive == System.Numerics.Vector3.Zero ? System.Numerics.Vector3.One : g.Emissive;
                m.SetColor("_EmissionColor", new Color(Mathf.LinearToGammaSpace(e.X), Mathf.LinearToGammaSpace(e.Y), Mathf.LinearToGammaSpace(e.Z), 1));
                if (Tex(model, g.EmissiveTexture, false, cache) is Texture2D et) m.SetTexture("_EmissionMap", et);
                m.EnableKeyword("_EMISSION");
            }
            switch (g.AlphaMode)
            {
                case GltfAlphaMode.Mask:
                    m.SetFloat("_AlphaClip", 1); m.SetFloat("_Cutoff", g.AlphaCutoff); m.EnableKeyword("_ALPHATEST_ON");
                    break;
                case GltfAlphaMode.Blend:
                    m.SetFloat("_Surface", 1); m.SetFloat("_Blend", 0);
                    m.SetFloat("_SrcBlend", (float)UnityEngine.Rendering.BlendMode.SrcAlpha); m.SetFloat("_DstBlend", (float)UnityEngine.Rendering.BlendMode.OneMinusSrcAlpha);
                    m.SetFloat("_ZWrite", 0); m.EnableKeyword("_SURFACE_TYPE_TRANSPARENT");
                    m.renderQueue = 3000;
                    break;
            }
            if (g.DoubleSided) m.SetFloat("_Cull", 0);
            return m;
        }

        static Texture2D Tex(GltfModel model, GltfTextureRef r, bool linear, Dictionary<(int, bool), Texture2D> cache)
        {
            if (!r.Valid || r.Texture >= model.Textures.Count) return null;
            if (cache.TryGetValue((r.Texture, linear), out var t)) return t;
            var gt = model.Textures[r.Texture];
            var img = gt.Image >= 0 && gt.Image < model.Images.Count ? model.Images[gt.Image] : null;
            if (img?.Data == null) return null;
            t = new Texture2D(2, 2, TextureFormat.RGBA32, true, linear) { name = img.Name ?? img.Uri ?? $"glTF image {gt.Image}" };
            if (!t.LoadImage(img.Data)) return null;
            t.wrapModeU = Wrap(gt.WrapS); t.wrapModeV = Wrap(gt.WrapT);
            t.filterMode = gt.Nearest ? FilterMode.Point : FilterMode.Trilinear;
            t.Apply(true);
            cache[(r.Texture, linear)] = t;
            return t;
        }

        static TextureWrapMode Wrap(GltfWrap w) => w switch { GltfWrap.Clamp => TextureWrapMode.Clamp, GltfWrap.Mirror => TextureWrapMode.Mirror, _ => TextureWrapMode.Repeat };

        /// <summary>glTF's metal (B) / roughness (G) map as URP's metal (R) / smoothness (A), with the factors baked in.</summary>
        static Texture2D MetalSmooth(GltfModel model, GltfMaterial g, Dictionary<(int, bool), Texture2D> cache)
        {
            var src = Tex(model, g.MetallicRoughnessTexture, true, cache);
            if (src == null) return null;
            var px = src.GetPixels32();
            for (int i = 0; i < px.Length; i++)
            {
                byte metal = (byte)Mathf.Clamp(px[i].b * g.Metallic, 0, 255), smooth = (byte)Mathf.Clamp(255 - px[i].g * g.Roughness, 0, 255);
                px[i] = new Color32(metal, metal, metal, smooth);
            }
            var t = new Texture2D(src.width, src.height, TextureFormat.RGBA32, true, true) { name = src.name + " (metal, smoothness)", wrapModeU = src.wrapModeU, wrapModeV = src.wrapModeV };
            t.SetPixels32(px); t.Apply(true);
            return t;
        }

        /// <summary>glTF's occlusion (R) where URP reads it (G).</summary>
        static Texture2D Occlusion(GltfModel model, GltfMaterial g, Dictionary<(int, bool), Texture2D> cache)
        {
            var src = Tex(model, g.OcclusionTexture, true, cache);
            if (src == null) return null;
            var px = src.GetPixels32();
            for (int i = 0; i < px.Length; i++) px[i] = new Color32(px[i].r, px[i].r, px[i].r, 255);
            var t = new Texture2D(src.width, src.height, TextureFormat.RGBA32, true, true) { name = src.name + " (occlusion)", wrapModeU = src.wrapModeU, wrapModeV = src.wrapModeV };
            t.SetPixels32(px); t.Apply(true);
            return t;
        }
    }
}
