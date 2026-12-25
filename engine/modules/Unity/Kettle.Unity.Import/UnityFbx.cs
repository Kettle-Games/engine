using System.Globalization;
using System.IO.Hashing;
using System.Numerics;
using System.Text;
using Kettle.Render;
using A = Assimp;

namespace Kettle.Unity.Import;

/// <summary>
/// A model file Unity imports itself (.fbx, and .obj, .dae, .3ds), read with Assimp and shown to the converter as the
/// prefab Unity makes of it: a <see cref="UnityFile"/> of GameObjects, Transforms, MeshFilters and MeshRenderers (or
/// SkinnedMeshRenderers), an Animator for a rigged model, and its meshes, materials and clips, under the file IDs
/// Unity gives them. So scenes and prefabs that place the model, override its parts or name its meshes convert as
/// they do for text prefabs. Editor and converter side only; the player gets .kmodel files.
/// <para>What the .meta says is followed: the scale (<c>globalScale</c>, <c>useFileScale</c>, or the scale Unity worked
/// out last), material remaps (<c>externalObjects</c>), where Unity looked for materials, which clips are cut from
/// which take, and whether animation is imported at all. The file's up axis is turned to +Y on its top nodes (Unity's
/// way when it doesn't bake the axis conversion).</para>
/// <para>File IDs: the meta's tables (<c>fileIDToRecycleName</c>, or <c>internalIDToNameTable</c>) where they name
/// the object; else Unity 2019.3's hashed IDs (XXH64 of the object's type and path; the root's and meshes' forms
/// are Unity's, those of deeper objects are a best guess); else, for an old meta, the next free ID of the old
/// numbering (class × 100000 + 2n).</para>
/// </summary>
public sealed class UnityFbx
{
    public static bool Handles(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant() is ".fbx" or ".obj" or ".dae" or ".3ds";

    /// <summary>One mesh of the model (an FBX node's geometry, its materials' parts as sub-meshes), in Kettle's space.</summary>
    public sealed class Part
    {
        public UnityMesh.Result Mesh;
        /// <summary>The bones by name, with inverse bind matrices; null for a rigid mesh.</summary>
        public SkinData Skin;
    }

    /// <summary>A clip cut from a take, as the meta names it: keys per node of <see cref="ClipNodes"/>.</summary>
    public sealed class Clip
    {
        public AnimationData Data;
        public bool Loop;
        public int Events;
    }

    public readonly string Path, Guid;
    public UnityFile File { get; private set; }
    public readonly float Scale;
    readonly Dictionary<long, Part> parts = new();
    readonly List<Part> partOrder = new();
    public readonly List<Clip> Clips = new();
    /// <summary>The model's nodes (no meshes) that <see cref="Clips"/> animate: the root (named after the file) first.</summary>
    public readonly List<ModelNode> ClipNodes = new();
    public readonly List<string> Problems = new();

    UnityFbx(string path, string guid, float scale) { Path = path; Guid = guid; Scale = scale; }

    /// <summary>The mesh a reference names (by file ID; else the only mesh; else by the old numbering's order).</summary>
    public Part Mesh(long fileId)
    {
        if (parts.TryGetValue(fileId, out var p)) return p;
        if (partOrder.Count == 1) return partOrder[0];
        long k = (fileId - 4300000) / 2;
        return fileId >= 4300000 && (fileId - 4300000) % 2 == 0 && k < partOrder.Count ? partOrder[(int)k] : null;
    }

    // ---- reading ----

    sealed class NodeInfo
    {
        public A.Node Node;
        public int Parent = -1;
        public string Name, HashPath;
        public Matrix4x4 Local;      // Kettle's space
        public bool Top;
        public long Go, Transform;
        public readonly List<int> Children = new();
    }

    public static UnityFbx Read(UnityProject project, string relative, string guid, out string problem, bool withMeshes = true)
    {
        problem = null;
        string full = project.FullPath(relative);
        YNode mi = MetaBody(full + ".meta")?["ModelImporter"];
        A.Scene scene;
        try
        {
            using var ctx = new A.AssimpContext();
            ctx.SetConfig(new A.Configs.FBXPreservePivotsConfig(false));
            scene = ctx.ImportFile(full, A.PostProcessSteps.Triangulate | A.PostProcessSteps.JoinIdenticalVertices | A.PostProcessSteps.LimitBoneWeights
                | A.PostProcessSteps.GenerateNormals | A.PostProcessSteps.SortByPrimitiveType);
        }
        catch (Exception e) when (e is A.AssimpException or IOException or DllNotFoundException or BadImageFormatException or InvalidOperationException)
        {
            problem = $"{relative}: Assimp couldn't read it ({e.Message})";
            return null;
        }
        if (scene?.RootNode == null) { problem = $"{relative}: no nodes in it"; return null; }

        var meshes = mi?["meshes"];
        float fileScale = Meta(scene, "UnitScaleFactor", 1f) / 100f;
        float scale = meshes?["hasPreviousCalculatedGlobalScale"]?.Int() == 1 && meshes["previousCalculatedGlobalScale"]?.Float() is float prev and > 0
            ? prev
            : (meshes?["globalScale"]?.Float(1) ?? 1) * ((meshes?["useFileScale"]?.Int(1) ?? 1) != 0 && Ext(relative) == ".fbx" ? fileScale : 1);
        var f = new UnityFbx(relative, guid, scale);
        f.Build(project, scene, mi, full, withMeshes);
        return f;
    }

    static string Ext(string path) => System.IO.Path.GetExtension(path).ToLowerInvariant();

    static float Meta(A.Scene scene, string key, float fallback)
    {
        if (scene.Metadata == null || !scene.Metadata.TryGetValue(key, out var e)) return fallback;
        return e.Data switch { float x => x, double d => (float)d, int i => i, long l => l, uint u => u, ulong ul => ul, bool b => b ? 1 : 0, _ => fallback };
    }

    /// <summary>Whether a model file may hold animation (worth reading for its clips).</summary>
    public static bool MayAnimate(string full)
    {
        try
        {
            var b = System.IO.File.ReadAllBytes(full);
            return Ext(full) switch { ".fbx" => b.AsSpan().IndexOf("AnimationStack"u8) >= 0, ".dae" => b.AsSpan().IndexOf("<animation"u8) >= 0, _ => false };
        }
        catch (IOException) { return false; }
    }

    /// <summary>A .meta file as a mapping, or null.</summary>
    public static YNode MetaBody(string metaPath)
    {
        if (!System.IO.File.Exists(metaPath)) return null;
        var text = new StringBuilder("--- !u!1 &1\nMeta:\n");
        foreach (var line in System.IO.File.ReadLines(metaPath)) text.Append("  ").Append(line).Append('\n');
        return UnityYaml.Read(text.ToString(), metaPath).FirstOrDefault()?.Body;
    }

    Matrix4x4 rootTransform = Matrix4x4.Identity;

    /// <summary>A node's matrix from Assimp (column vectors, the file's right-handed space, its units) in Kettle's
    /// (row vectors, X mirrored, metres). A top node takes the root's transform, where Assimp puts the file's axis
    /// turn (a Z-up file's root turns it to Y up).</summary>
    Matrix4x4 ToKettle(Matrix4x4 assimp, bool top)
    {
        var m = Matrix4x4.Transpose(assimp);
        if (top) m = m * rootTransform;
        var flip = Matrix4x4.CreateScale(-1, 1, 1);
        m = flip * m * flip;
        m.M41 *= Scale; m.M42 *= Scale; m.M43 *= Scale;
        return m;
    }

    Vector3 Point(Vector3 v) => new(-v.X * Scale, v.Y * Scale, v.Z * Scale);
    static Vector3 Dir(Vector3 v) => new(-v.X, v.Y, v.Z);

    void Build(UnityProject project, A.Scene scene, YNode mi, string full, bool withMeshes)
    {
        rootTransform = Matrix4x4.Transpose(scene.RootNode.Transform);
        string fileName = System.IO.Path.GetFileNameWithoutExtension(Path);
        var ids = new Ids(mi);

        // the nodes, parents first; Unity folds a lone childless top node into the root
        var nodes = new List<NodeInfo>();
        var top = scene.RootNode.Children;
        bool fold = top.Count == 1 && top[0].ChildCount == 0;
        var root = new NodeInfo { Node = fold ? top[0] : scene.RootNode, Name = fileName, HashPath = "root", Top = fold, Local = fold ? ToKettle(top[0].Transform, true) : Matrix4x4.Identity };
        nodes.Add(root);
        void Walk(A.Node n, int parent, string path)
        {
            var info = new NodeInfo { Node = n, Parent = parent, Name = n.Name, HashPath = path + "/" + n.Name, Top = parent == 0, Local = ToKettle(n.Transform, parent == 0) };
            int me = nodes.Count;
            nodes.Add(info);
            nodes[parent].Children.Add(me);
            foreach (var c in n.Children) Walk(c, me, info.HashPath);
        }
        if (!fold) foreach (var c in top) Walk(c, 0, "root");
        for (int i = 0; i < nodes.Count; i++)
        {
            string tableName = i == 0 ? "//RootNode" : nodes[i].Name;
            nodes[i].Go = ids.Get(1, "GameObject", tableName, "//RootNode/" + nodes[i].HashPath);
            nodes[i].Transform = ids.Get(4, "Transform", tableName, "//RootNode/" + nodes[i].HashPath + "/Transform");
        }
        var byName = new Dictionary<string, int>(StringComparer.Ordinal);
        for (int i = nodes.Count - 1; i >= 1; i--) byName[nodes[i].Name] = i;   // the first of a name wins

        // materials: remapped in the meta, or Unity's search (legacy), or made from the file's own
        var remap = new Dictionary<string, UnityRef>(StringComparer.Ordinal);
        if (mi?["externalObjects"] is YSeq ext)
            foreach (var e in ext.Items)
                if (e["first"]?["type"]?.Text is string type && type.EndsWith(":Material", StringComparison.Ordinal) && e["first"]["name"]?.Text is string mn)
                    remap[mn] = UnityRef.Of(e["second"]);
        var mats = mi?["materials"];
        bool importMaterials = (mats?["importMaterials"]?.Int(1) ?? 1) != 0;
        int location = mats?["materialLocation"]?.Int(0) ?? 0, naming = mats?["materialName"]?.Int(0) ?? 0, search = mats?["materialSearch"]?.Int(1) ?? 1;
        var materialRef = new string[scene.MaterialCount];
        var sb = new StringBuilder();
        for (int m = 0; m < scene.MaterialCount; m++)
        {
            var am = scene.Materials[m];
            string name = string.IsNullOrEmpty(am.Name) ? "No Name" : am.Name;
            if (remap.TryGetValue(name, out var r) && !r.IsNone) { materialRef[m] = Ref(r.FileId, r.Guid); continue; }
            if (!importMaterials) { materialRef[m] = "{fileID: 0}"; continue; }
            string texture = am.HasTextureDiffuse ? FindTexture(project, am.TextureDiffuse.FilePath) : null;
            if (location == 0 && FindMaterial(project, MaterialName(naming, name, fileName, am), search == 0 ? Folder + "/Materials/" : null) is string matGuid)
            { materialRef[m] = Ref(2100000, matGuid); continue; }
            long id = ids.Get(21, "Material", name, name);
            materialRef[m] = Ref(id, Guid);
            var c = am.ColorDiffuse;
            sb.Append($"--- !u!21 &{id}\nMaterial:\n  m_Name: {Q(name)}\n  m_SavedProperties:\n    m_TexEnvs:\n");
            if (texture != null) sb.Append($"    - _MainTex:\n        m_Texture: {Ref(2800000, texture)}\n");
            else sb.Append("    - _MainTex:\n        m_Texture: {fileID: 0}\n");
            sb.Append($"    m_Floats:\n    - _Glossiness: 0.5\n    m_Colors:\n    - _Color: {{r: {N(c.X)}, g: {N(c.Y)}, b: {N(c.Z)}, a: {N(am.Opacity > 0 ? am.Opacity : 1)}}}\n");
        }

        // meshes: one per node with geometry, Unity's way (the file's per-material pieces are its sub-meshes)
        var meshCount = new Dictionary<string, int>(StringComparer.Ordinal);
        var partOf = new Dictionary<int, (long id, Part part, List<int> slots)>();
        for (int i = 0; i < nodes.Count; i++)
        {
            var n = nodes[i].Node;
            if (!withMeshes || n.MeshCount == 0 || (i > 0 && fold)) continue;
            var built = BuildMesh(scene, n, out var slots);
            if (built == null) continue;
            string meshName = built.Mesh.Mesh.Name;
            int k = meshCount.GetValueOrDefault(meshName);
            meshCount[meshName] = k + 1;
            long id = ids.Get(43, "Mesh", meshName, meshName + k.ToString(CultureInfo.InvariantCulture));
            parts[id] = built;
            partOrder.Add(built);
            partOf[i] = (id, built, slots);
            sb.Append($"--- !u!43 &{id}\nMesh:\n  m_Name: {Q(meshName)}\n");
        }

        // the objects
        int animationType = mi?["animationType"]?.Int(2) ?? 2;
        bool rigged = partOrder.Any(p => p.Skin != null);
        for (int i = 0; i < nodes.Count; i++)
        {
            var info = nodes[i];
            string tableName = i == 0 ? "//RootNode" : info.Name;
            string goPath = "//RootNode/" + info.HashPath;
            var comps = new List<(int cls, long id, string body)>();
            if (partOf.TryGetValue(i, out var po))
            {
                string matList = string.Concat(po.slots.Select(s => $"\n  - {(s >= 0 && s < materialRef.Length ? materialRef[s] : "{fileID: 0}")}"));
                if (po.part.Skin != null)
                {
                    var bones = po.part.Skin.JointNames.Select(b => byName.TryGetValue(b, out int bi) ? nodes[bi].Transform : 0).ToList();
                    long rootBone = RootBone(nodes, byName, po.part.Skin.JointNames);
                    long smr = ids.Get(137, "SkinnedMeshRenderer", tableName, goPath + "/SkinnedMeshRenderer");
                    comps.Add((137, smr, $"SkinnedMeshRenderer:\n  m_GameObject: {{fileID: {info.Go}}}\n  m_Enabled: 1\n  m_CastShadows: 1\n  m_Materials:{matList}\n  m_Mesh: {Ref(po.id, Guid)}\n  m_Bones:{string.Concat(bones.Select(b => $"\n  - {{fileID: {b}}}"))}\n  m_RootBone: {{fileID: {rootBone}}}\n"));
                }
                else
                {
                    long mf = ids.Get(33, "MeshFilter", tableName, goPath + "/MeshFilter");
                    long mr = ids.Get(23, "MeshRenderer", tableName, goPath + "/MeshRenderer");
                    comps.Add((33, mf, $"MeshFilter:\n  m_GameObject: {{fileID: {info.Go}}}\n  m_Mesh: {Ref(po.id, Guid)}\n"));
                    comps.Add((23, mr, $"MeshRenderer:\n  m_GameObject: {{fileID: {info.Go}}}\n  m_Enabled: 1\n  m_CastShadows: 1\n  m_Materials:{matList}\n"));
                }
            }
            if (i == 0 && rigged && animationType >= 2)
            {
                long an = ids.Get(95, "Animator", "//RootNode", goPath + "/Animator");
                comps.Add((95, an, $"Animator:\n  m_GameObject: {{fileID: {info.Go}}}\n  m_Enabled: 1\n  m_Avatar: {Ref(9000000, Guid)}\n"));
            }
            sb.Append($"--- !u!1 &{info.Go}\nGameObject:\n  m_Name: {Q(info.Name)}\n  m_IsActive: 1\n  m_Component:\n  - component: {{fileID: {info.Transform}}}\n");
            foreach (var c in comps) sb.Append($"  - component: {{fileID: {c.id}}}\n");
            Matrix4x4.Decompose(info.Local, out var s, out var q, out var t);
            sb.Append($"--- !u!4 &{info.Transform}\nTransform:\n  m_GameObject: {{fileID: {info.Go}}}\n");
            sb.Append($"  m_LocalRotation: {{x: {N(q.X)}, y: {N(q.Y)}, z: {N(q.Z)}, w: {N(q.W)}}}\n");
            sb.Append($"  m_LocalPosition: {{x: {N(t.X)}, y: {N(t.Y)}, z: {N(t.Z)}}}\n");
            sb.Append($"  m_LocalScale: {{x: {N(s.X)}, y: {N(s.Y)}, z: {N(s.Z)}}}\n");
            sb.Append(info.Children.Count == 0 ? "  m_Children: []\n" : "  m_Children:\n" + string.Concat(info.Children.Select(c => $"  - {{fileID: {nodes[c].Transform}}}\n")));
            sb.Append($"  m_Father: {{fileID: {(info.Parent >= 0 ? nodes[info.Parent].Transform : 0)}}}\n");
            foreach (var c in comps) sb.Append($"--- !u!{c.cls} &{c.id}\n").Append(c.body);
        }

        // clips: the nodes they move, then each clip the meta cuts (or one per take)
        for (int i = 0; i < nodes.Count; i++)
            ClipNodes.Add(new ModelNode { Name = nodes[i].Name, Parent = nodes[i].Parent, Local = nodes[i].Local, Mesh = -1, Skin = -1 });
        if ((mi?["importAnimation"]?.Int(1) ?? 1) != 0 && scene.AnimationCount > 0)
            foreach (var clip in ReadClips(scene, mi, full, nodes, byName))
            {
                Clips.Add(clip);
                long id = ids.Get(74, "AnimationClip", clip.Data.Name, clip.Data.Name);
                sb.Append($"--- !u!74 &{id}\nAnimationClip:\n  m_Name: {Q(clip.Data.Name)}\n");
            }

        File = new UnityFile(Path, Guid, UnityYaml.Read(sb.ToString(), Path)) { Native = this };
    }

    static long RootBone(List<NodeInfo> nodes, Dictionary<string, int> byName, string[] bones)
    {
        var set = new HashSet<int>(bones.Select(b => byName.GetValueOrDefault(b, -1)).Where(i => i >= 0));
        foreach (int i in set) if (nodes[i].Parent < 0 || !set.Contains(nodes[i].Parent)) return nodes[i].Transform;
        return 0;
    }

    static string MaterialName(int naming, string material, string model, A.Material am)
    {
        string texture = am.HasTextureDiffuse ? System.IO.Path.GetFileNameWithoutExtension(TexturePath(am.TextureDiffuse.FilePath)) : null;
        return naming switch
        {
            0 => texture ?? material,                                     // by the base texture's name
            1 => material,                                                // by the material's name
            2 => model + "-" + material,                                  // model and material
            _ => texture ?? model + "-" + material,
        };
    }

    static string TexturePath(string p) => (p ?? "").Replace('\\', '/');

    /// <summary>A texture the file names, found in the project as Unity looks: by its file name, nearest first.</summary>
    string FindTexture(UnityProject project, string filePath)
    {
        string name = System.IO.Path.GetFileName(TexturePath(filePath));
        if (string.IsNullOrEmpty(name) || name.StartsWith('*')) return null;   // "*0": embedded in the file
        var found = project.ByFileName(name);
        if (found.Count == 0)
        {
            Problems.Add($"texture {name} that {Path} names isn't in the project");
            return null;
        }
        var best = found.OrderBy(p => p.StartsWith(Folder + "/", StringComparison.OrdinalIgnoreCase) ? 0 : 1).ThenBy(p => p.Length).First();
        return project.GuidOfPath(best);
    }

    /// <summary>A material Unity's legacy search finds by name: in the model's Materials folder (<paramref name="within"/>),
    /// or anywhere, nearest first.</summary>
    static string FindMaterial(UnityProject project, string name, string within)
    {
        var found = project.ByFileName(name + ".mat").Where(p => within == null || p.StartsWith(within, StringComparison.OrdinalIgnoreCase)).ToList();
        return found.Count == 0 ? null : project.GuidOfPath(found.OrderBy(p => p.Length).First());
    }

    string Folder => System.IO.Path.GetDirectoryName(Path)?.Replace('\\', '/') ?? "";

    // ---- meshes ----

    Part BuildMesh(A.Scene scene, A.Node node, out List<int> slots)
    {
        slots = new List<int>();
        var pieces = node.MeshIndices.Select(i => scene.Meshes[i]).Where(m => m.FaceCount > 0 && m.PrimitiveType.HasFlag(A.PrimitiveType.Triangle)).ToList();
        if (pieces.Count == 0) return null;
        string name = string.IsNullOrEmpty(pieces[0].Name) ? node.Name : pieces[0].Name;
        var m = new MeshData(name);
        bool skinned = pieces.Any(p => p.HasBones);
        bool extras = pieces.Any(p => p.VertexColorChannelCount > 0 || p.TextureCoordinateChannelCount > 1);
        var boneIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        var boneNames = new List<string>();
        var offsets = new List<Matrix4x4>();
        var colorSums = new List<Vector4>();
        var min = new Vector3(float.MaxValue); var max = new Vector3(float.MinValue);
        foreach (var p in pieces)
        {
            int first = m.Vertices.Count, count = p.VertexCount;
            var uv0 = p.TextureCoordinateChannelCount > 0 ? p.TextureCoordinateChannels[0] : null;
            var colors = p.VertexColorChannelCount > 0 ? p.VertexColorChannels[0] : null;
            for (int v = 0; v < count; v++)
            {
                var pos = Point(p.Vertices[v]);
                min = Vector3.Min(min, pos); max = Vector3.Max(max, pos);
                var nrm = p.HasNormals ? Vector3.NormalizeSafe(Dir(p.Normals[v])) : Vector3.UnitY;
                var uv = uv0 != null && v < uv0.Count ? new Vector2(uv0[v].X, 1 - uv0[v].Y) : default;
                m.Vertices.Add(new Vertex(pos, nrm, uv));
                if (extras)
                    m.Extras.Add(new VertexExtra
                    {
                        Color = colors != null && v < colors.Count ? colors[v] : Vector4.One,
                        Uv1 = UvAt(p, 1, v),
                        Uv2 = UvAt(p, 2, v),
                    });
            }
            if (skinned)
            {
                var joints = new (int j, float w)[count * 4];
                foreach (var bone in p.Bones)
                {
                    if (!boneIndex.TryGetValue(bone.Name, out int j))
                    {
                        j = boneNames.Count;
                        boneIndex[bone.Name] = j;
                        boneNames.Add(bone.Name);
                        offsets.Add(ToKettle(bone.OffsetMatrix, false));
                    }
                    foreach (var w in bone.VertexWeights)
                    {
                        if (w.VertexID < 0 || w.VertexID >= count || w.Weight <= 0) continue;
                        int at = w.VertexID * 4, low = at;
                        for (int k = at + 1; k < at + 4; k++) if (joints[k].w < joints[low].w) low = k;
                        if (w.Weight > joints[low].w) joints[low] = (j, w.Weight);
                    }
                }
                for (int v = 0; v < count; v++)
                {
                    var a = joints.AsSpan(v * 4, 4);
                    float sum = a[0].w + a[1].w + a[2].w + a[3].w;
                    var wt = sum > 1e-6f ? new Vector4(a[0].w, a[1].w, a[2].w, a[3].w) / sum : Vector4.UnitX;
                    m.Skin.Add(new SkinVertex { Joint0 = (ushort)a[0].j, Joint1 = (ushort)a[1].j, Joint2 = (ushort)a[2].j, Joint3 = (ushort)a[3].j, Weights = wt });
                }
            }
            int from = m.Indices.Count;
            var sum4 = Vector4.Zero; int summed = 0;
            foreach (var face in p.Faces)
            {
                if (face.IndexCount != 3) continue;
                int a = face.Indices[0], b = face.Indices[1], c = face.Indices[2];
                if ((uint)a >= count || (uint)b >= count || (uint)c >= count) continue;
                // turned round (a, c, b): mirroring X turned the winding over
                m.Indices.Add((uint)(first + a)); m.Indices.Add((uint)(first + c)); m.Indices.Add((uint)(first + b));
                if (colors != null) { sum4 += colors[a] + colors[b] + colors[c]; summed += 3; }
            }
            m.SubMeshes.Add(new SubMesh { FirstIndex = from, IndexCount = m.Indices.Count - from, Material = slots.Count });
            slots.Add(p.MaterialIndex);
            colorSums.Add(summed > 0 ? sum4 / summed : Vector4.One);
        }
        if (m.Indices.Count == 0) return null;
        m.ComputeTangents();
        var part = new Part { Mesh = new UnityMesh.Result { Mesh = m, SubMeshColor = colorSums.ToArray(), BoundsMin = min, BoundsMax = max } };
        if (skinned)
            part.Skin = new SkinData
            {
                Name = name,
                Joints = Enumerable.Repeat(-1, boneNames.Count).ToArray(),
                JointNames = boneNames.ToArray(),
                InverseBind = offsets.ToArray(),
            };
        return part;
    }

    static Vector4 UvAt(A.Mesh p, int channel, int v)
    {
        if (p.TextureCoordinateChannelCount <= channel) return default;
        var list = p.TextureCoordinateChannels[channel];
        return v < list.Count ? new Vector4(list[v].X, list[v].Y, list[v].Z, 0) : default;
    }

    // ---- clips ----

    List<Clip> ReadClips(A.Scene scene, YNode mi, string full, List<NodeInfo> nodes, Dictionary<string, int> byName)
    {
        var result = new List<Clip>();
        var starts = TakeStarts(full);
        double Start(int take) => take >= 0 && take < starts.Count ? starts[take] : 0;
        if (mi?["animations"]?["clipAnimations"] is YSeq cuts && cuts.Count > 0)
        {
            foreach (var cut in cuts.Items)
            {
                string take = cut["takeName"]?.Text;
                int ti = scene.Animations.FindIndex(a => a.Name == take);
                if (ti < 0) ti = 0;
                var anim = scene.Animations[ti];
                double fps = anim.TicksPerSecond > 0 ? anim.TicksPerSecond : 30;
                double t0 = cut["firstFrame"].Float() / fps - Start(ti), t1 = cut["lastFrame"].Float() / fps - Start(ti);
                var clip = Cut(anim, cut["name"]?.Text ?? anim.Name, t0, Math.Max(t0, t1), nodes, byName);
                clip.Loop = cut["loopTime"]?.Int() == 1;
                clip.Events = (cut["events"] as YSeq)?.Count ?? 0;
                result.Add(clip);
            }
        }
        else
            foreach (var anim in scene.Animations)
            {
                double tps = anim.TicksPerSecond > 0 ? anim.TicksPerSecond : 30;
                result.Add(Cut(anim, string.IsNullOrEmpty(anim.Name) ? "Take 001" : anim.Name, 0, anim.DurationInTicks / tps, nodes, byName));
            }
        return result;
    }

    /// <summary>The keys of one take between two times (seconds of the take, Assimp's zero being the take's start),
    /// sampled at the file's frame rate, from zero.</summary>
    Clip Cut(A.Animation anim, string name, double t0, double t1, List<NodeInfo> nodes, Dictionary<string, int> byName)
    {
        double tps = anim.TicksPerSecond > 0 ? anim.TicksPerSecond : 30;
        int frames = Math.Max(2, (int)Math.Round((t1 - t0) * tps) + 1);
        var data = new AnimationData { Name = name };
        var times = new float[frames];
        for (int k = 0; k < frames; k++) times[k] = (float)(k / tps);
        foreach (var ch in anim.NodeAnimationChannels)
        {
            if (!byName.TryGetValue(ch.NodeName, out int node)) continue;
            var info = nodes[node];
            var rest = Matrix4x4.Transpose(info.Node.Transform);
            Matrix4x4.Decompose(rest, out var rs, out var rr, out var rt);
            var tv = new float[frames * 3]; var rv = new float[frames * 4]; var sv = new float[frames * 3];
            for (int k = 0; k < frames; k++)
            {
                double tick = (t0 + k / tps) * tps;
                var t = ch.HasPositionKeys ? SampleV(ch.PositionKeys, tick) : rt;
                var r = ch.HasRotationKeys ? SampleQ(ch.RotationKeys, tick) : rr;
                var s = ch.HasScalingKeys ? SampleV(ch.ScalingKeys, tick) : rs;
                var local = Matrix4x4.CreateScale(s) * Matrix4x4.CreateFromQuaternion(r) * Matrix4x4.CreateTranslation(t);
                var km = ToKettle(Matrix4x4.Transpose(local), info.Top);
                Matrix4x4.Decompose(km, out var ks, out var kr, out var kt);
                tv[k * 3] = kt.X; tv[k * 3 + 1] = kt.Y; tv[k * 3 + 2] = kt.Z;
                rv[k * 4] = kr.X; rv[k * 4 + 1] = kr.Y; rv[k * 4 + 2] = kr.Z; rv[k * 4 + 3] = kr.W;
                sv[k * 3] = ks.X; sv[k * 3 + 1] = ks.Y; sv[k * 3 + 2] = ks.Z;
            }
            // keep rotations on one side so playback blends the short way
            for (int k = 1; k < frames; k++)
                if (rv[k * 4] * rv[k * 4 - 4] + rv[k * 4 + 1] * rv[k * 4 - 3] + rv[k * 4 + 2] * rv[k * 4 - 2] + rv[k * 4 + 3] * rv[k * 4 - 1] < 0)
                    for (int c = 0; c < 4; c++) rv[k * 4 + c] = -rv[k * 4 + c];
            data.Channels.Add(new AnimationChannel { Node = node, Path = AnimationPath.Translation, Times = times, Values = tv });
            data.Channels.Add(new AnimationChannel { Node = node, Path = AnimationPath.Rotation, Times = times, Values = rv });
            if (ch.HasScalingKeys) data.Channels.Add(new AnimationChannel { Node = node, Path = AnimationPath.Scale, Times = times, Values = sv });
        }
        return new Clip { Data = data };
    }

    static Vector3 SampleV(List<A.VectorKey> keys, double tick)
    {
        if (tick <= keys[0].Time) return keys[0].Value;
        if (tick >= keys[^1].Time) return keys[^1].Value;
        int i = Bracket(keys.Count, j => keys[j].Time, tick);
        double span = keys[i + 1].Time - keys[i].Time;
        return Vector3.Lerp(keys[i].Value, keys[i + 1].Value, span > 0 ? (float)((tick - keys[i].Time) / span) : 0);
    }

    static Quaternion SampleQ(List<A.QuaternionKey> keys, double tick)
    {
        if (tick <= keys[0].Time) return keys[0].Value;
        if (tick >= keys[^1].Time) return keys[^1].Value;
        int i = Bracket(keys.Count, j => keys[j].Time, tick);
        double span = keys[i + 1].Time - keys[i].Time;
        return Quaternion.Slerp(keys[i].Value, keys[i + 1].Value, span > 0 ? (float)((tick - keys[i].Time) / span) : 0);
    }

    static int Bracket(int count, Func<int, double> time, double t)
    {
        int lo = 0, hi = count - 1;
        while (hi - lo > 1) { int mid = (lo + hi) / 2; if (time(mid) <= t) lo = mid; else hi = mid; }
        return lo;
    }

    /// <summary>Each take's start (seconds), from the FBX's animation stacks in order: Assimp counts a take's keys
    /// from its start, Unity's clip frames from the file's zero. Empty for other files.</summary>
    static List<double> TakeStarts(string full)
    {
        var list = new List<double>();
        if (Ext(full) != ".fbx") return list;
        byte[] b;
        try { b = System.IO.File.ReadAllBytes(full); }
        catch (IOException) { return list; }
        var key = "LocalStart"u8;
        if (b.AsSpan().StartsWith("Kaydara FBX Binary"u8))
        {
            // binary: "LocalStart", then the strings "KTime", "Time", "" and the start as a 64-bit KTime
            for (int i = b.AsSpan().IndexOf(key); i >= 0;)
            {
                int j = i + key.Length;
                bool ok = true;
                for (int s = 0; s < 3 && ok; s++)
                {
                    if (j + 5 > b.Length || b[j] != (byte)'S') { ok = false; break; }
                    j += 5 + (int)BitConverter.ToUInt32(b, j + 1);
                }
                if (ok && j + 9 <= b.Length && b[j] == (byte)'L') list.Add(BitConverter.ToInt64(b, j + 1) / 46186158000.0);
                int next = b.AsSpan(i + 1).IndexOf(key);
                i = next < 0 ? -1 : i + 1 + next;
            }
        }
        else
        {
            // text: P: "LocalStart", "KTime", "Time", "",1924423250
            var text = Encoding.UTF8.GetString(b);
            foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(text, "\"LocalStart\",\\s*\"KTime\",\\s*\"Time\",\\s*\"\",\\s*(-?\\d+)"))
                list.Add(long.Parse(m.Groups[1].Value, CultureInfo.InvariantCulture) / 46186158000.0);
        }
        if (list.Count > 0) list.RemoveAt(0);   // the first is the definitions' template
        return list;
    }

    // ---- file IDs ----

    sealed class Ids
    {
        readonly Dictionary<(int, string), Queue<long>> table = new();
        readonly HashSet<long> used = new();
        readonly Dictionary<int, int> next = new();
        readonly bool old;

        public Ids(YNode mi)
        {
            if (mi?["fileIDToRecycleName"] is YMap recycle)
                foreach (var kv in recycle.Items)
                    if (long.TryParse(kv.Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out long id)) Add((int)(id / 100000), kv.Value?.Text ?? "", id);
            if (mi?["internalIDToNameTable"] is YSeq named)
                foreach (var e in named.Items)
                    if (e["first"] is YMap first && first.Items.Count > 0 && int.TryParse(first.Items[0].Key, NumberStyles.Integer, CultureInfo.InvariantCulture, out int cls))
                        Add(cls, e["second"]?.Text ?? "", first.Items[0].Value.Long());
            old = mi?["fileIDToRecycleName"] is YMap { Count: > 0 };
        }

        void Add(int cls, string name, long id)
        {
            if (!table.TryGetValue((cls, name), out var q)) table[(cls, name)] = q = new();
            q.Enqueue(id);
            used.Add(id);
        }

        public long Get(int cls, string type, string name, string hashPath)
        {
            if (table.TryGetValue((cls, name), out var q) && q.Count > 0) return q.Dequeue();
            if (old)
            {
                int n = next.GetValueOrDefault(cls);
                long id;
                do id = cls * 100000L + 2L * n++; while (used.Contains(id));
                next[cls] = n;
                used.Add(id);
                return id;
            }
            long h = unchecked((long)XxHash64.HashToUInt64(Encoding.UTF8.GetBytes($"Type:{type}->{hashPath}")));
            while (h == 0 || !used.Add(h)) h++;
            return h;
        }
    }

    static string Ref(long id, string guid) => guid == null ? $"{{fileID: {id}}}" : $"{{fileID: {id}, guid: {guid}, type: 3}}";
    static string Q(string s) => "'" + (s ?? "").Replace("'", "''") + "'";
    static string N(float f) => float.IsFinite(f) ? f.ToString("R", CultureInfo.InvariantCulture) : "0";
}
