using System.Globalization;
using System.Numerics;
using System.Text;
using Kettle.Animation;
using Kettle.Platform;
using Kettle.Render;
using Kettle.Render.Import;
using Mesh = Kettle.Render.Mesh;

namespace Kettle.Checks;

/// <summary>Skinned meshes: glTF skins and animations imported, and bent on the GPU by bones an Animator moves.
/// Fixtures (checks/fixtures/gltf): Khronos' SimpleSkin (CC0) and CesiumMan (CC-BY 4.0, © 2017 Cesium).</summary>
static class SkinChecks
{
    static string Fixture(string name) => Paths.Of("checks/fixtures/gltf/" + name);

    static bool Near(Vector3 a, Vector3 b, float e = 1e-4f) => Vector3.Distance(a, b) <= e;

    /// <summary>Each bone's matrix for a model's own pose (what the renderer uses where no bone object moves it).</summary>
    static Matrix4x4[] RestPalette(ModelData m, SkinData s)
    {
        var w = m.WorldMatrices();
        return s.InverseBind.Select((ib, j) => ib * w[s.Joints[j]]).ToArray();
    }

    [Check("skin-import", Order = 38)]
    static void Import()
    {
        var m = GltfImport.Import(File.ReadAllBytes(Fixture("SimpleSkin.gltf")), "SimpleSkin");
        Expect.Equal(1, m.Skins.Count, "skins");
        var skin = m.Skins[0];
        Expect.Equal(2, skin.Joints.Length, "bones");
        Expect.That(skin.JointNames.SequenceEqual(new[] { "node1", "node2" }), $"unnamed nodes are named by index: {string.Join(", ", skin.JointNames)}");
        var mesh = m.Meshes[0];
        Expect.That(mesh.IsSkinned && mesh.Skin.Count == mesh.Vertices.Count, "every vertex has bones and weights");
        Expect.That(mesh.Skin.All(v => MathF.Abs(v.Weights.X + v.Weights.Y + v.Weights.Z + v.Weights.W - 1) < 1e-5f), "weights sum to 1");
        Expect.That(m.Nodes[0].Skin == 0 && m.Nodes[0].Mesh == 0, "the mesh node names its skin");
        Expect.That(Near(skin.InverseBind[1].Translation, new Vector3(0, -1, 0)), $"the upper bone's inverse bind undoes its 1 m lift: {skin.InverseBind[1].Translation}");
        Expect.Equal(1, m.Animations.Count, "animations");
        var ch = m.Animations[0].Channels[0];
        Expect.That(ch.Path == AnimationPath.Rotation && m.Nodes[ch.Node].Name == "node2" && ch.Values.Length == ch.Times.Length * 4, "one rotation track on the upper bone");

        // the model's own pose leaves the mesh where it was modelled (inverse bind × bind world = identity)
        foreach (var p in RestPalette(m, skin))
            Expect.That(Near(p.Translation, Vector3.Zero) && MathF.Abs(p.M11 - 1) < 1e-5f, "rest palette is the identity");
        // turning the upper bone a quarter about Z carries the top of the strip; the bottom row stays
        var w = m.WorldMatrices();
        var turn = Matrix4x4.CreateRotationZ(MathF.PI / 2);
        var bent = new[] { skin.InverseBind[0] * w[skin.Joints[0]], skin.InverseBind[1] * (turn * w[skin.Joints[1]]) };
        int moved = 0, still = 0, bottom = 0, top = 0;
        for (int i = 0; i < mesh.Vertices.Count; i++)
        {
            var p = Vector3.Transform(mesh.Vertices[i].Position, SkinnedMeshRenderer_Blend(bent, mesh.Skin[i]));
            if (mesh.Vertices[i].Position.Y < 0.01f) { bottom++; if (Near(p, mesh.Vertices[i].Position)) still++; }
            else if (mesh.Vertices[i].Position.Y > 1.99f) { top++; if (Vector3.Distance(p, mesh.Vertices[i].Position) > 0.5f) moved++; }
        }
        Expect.That(bottom >= 2 && still == bottom && top >= 2 && moved == top, $"bottom row still ({still}/{bottom}), top row carried round ({moved}/{top})");

        // the cooked form keeps it all
        var back = ModelFormat.Read(ModelFormat.Write(m), "SimpleSkin");
        Expect.That(ModelFormat.Write(back).AsSpan().SequenceEqual(ModelFormat.Write(m)), ".kmodel (version 2) round trip");
        Expect.That(back.Meshes[0].Skin.SequenceEqual(mesh.Skin) && back.Skins[0].InverseBind.SequenceEqual(skin.InverseBind) && back.Animations[0].Channels[0].Values.SequenceEqual(ch.Values), "skins and animations survive the round trip");

        var cesium = GltfImport.Import(File.ReadAllBytes(Fixture("CesiumMan.glb")), "CesiumMan");
        int bones = cesium.Skins.Sum(s => s.Joints.Length);
        Expect.That(cesium.Skins.Count == 1 && bones >= 15 && cesium.Animations.Count == 1 && cesium.Meshes.Any(x => x.IsSkinned), $"CesiumMan: {cesium.Skins.Count} skin, {bones} bones, {cesium.Animations.Count} animation");
        foreach (var x in cesium.Meshes) Expect.Equal(0, x.BadTriangles(), $"{x.Name}: wound the right way after the mirror");

        // a mesh made in code with Unity's boneWeights and bindposes
        var um = new Mesh { vertices = [Vector3.Zero, Vector3.UnitY, Vector3.UnitX], triangles = [0, 1, 2] };
        um.bindposes = [Matrix4x4.Identity, Matrix4x4.CreateTranslation(0, -1, 0)];
        um.boneWeights = [new BoneWeight { weight0 = 1 }, new BoneWeight { boneIndex0 = 1, weight0 = 2, boneIndex1 = 7, weight1 = 1 }, new BoneWeight { boneIndex0 = 1, weight0 = 0.5f, boneIndex1 = 0, weight1 = 0.5f }];
        var d = um.Data;
        Expect.That(d.IsSkinned && d.BindPoses.Count == 2, "a script mesh's bone weights reach the renderer");
        Expect.That(d.Skin[1].Joint0 == 1 && d.Skin[1].Joint1 == 0 && MathF.Abs(d.Skin[1].Weights.X - 1) < 1e-6f, "weights normalized; a bone past the bind poses is dropped");
        Note.Add($"SimpleSkin: 2 bones, 1 animation; CesiumMan: {bones} bones, {cesium.Meshes.Sum(x => x.Vertices.Count)} vertices; both round-trip as .kmodel 2");
    }

    static Matrix4x4 SkinnedMeshRenderer_Blend(Matrix4x4[] palette, SkinVertex s)
        => palette[s.Joint0] * s.Weights.X + palette[s.Joint1] * s.Weights.Y + palette[s.Joint2] * s.Weights.Z + palette[s.Joint3] * s.Weights.W;

    // ---- on the GPU ----

    static string Id(int n) => (0x536b696e00000000L + n).ToString("x16");

    static LiveScene Stage(Runtime r, Vector3 camera, Vector3 cameraEuler, float fov)
    {
        static string V(Vector3 v) => string.Create(CultureInfo.InvariantCulture, $"[{v.X}, {v.Y}, {v.Z}]");
        int n = 1;
        var sb = new StringBuilder("{\"kettle\": \"scene\", \"version\": 2, \"name\": \"Skins\", \"objects\": [\n");
        sb.Append($"{{\"$id\": \"{Id(n++)}\", \"name\": \"Sun\", \"components\": [{{\"$type\": \"Transform\", \"$id\": \"{Id(n++)}\", \"localRotation\": [40, -30, 0]}}, ");
        sb.Append($"{{\"$type\": \"Light\", \"$id\": \"{Id(n++)}\", \"kind\": \"directional\", \"color\": \"#FFF2DC\", \"intensity\": 1.3}}]}},\n");
        sb.Append($"{{\"$id\": \"{Id(n++)}\", \"name\": \"Camera\", \"components\": [{{\"$type\": \"Transform\", \"$id\": \"{Id(n++)}\", \"localPosition\": {V(camera)}, \"localRotation\": {V(cameraEuler)}}}, ");
        sb.Append($"{{\"$type\": \"Camera\", \"$id\": \"{Id(n++)}\", \"fov\": {fov.ToString(CultureInfo.InvariantCulture)}, \"background\": \"#A9C8E8\"}}]}},\n");
        sb.Append($"{{\"$id\": \"{Id(n++)}\", \"name\": \"Ground\", \"components\": [{{\"$type\": \"Transform\", \"$id\": \"{Id(n++)}\", \"localScale\": [20, 1, 20]}}, ");
        sb.Append($"{{\"$type\": \"Shape\", \"$id\": \"{Id(n++)}\", \"mesh\": \"plane\", \"color\": \"#8DBB6A\"}}]}}");
        sb.Append("\n]}");
        RenderModule.Register(r.Types);
        AnimationModule.Register(r);
        return r.Load(SceneFormat.Read(sb.ToString(), "skins"), "skins");
    }

    /// <summary>A model's nodes as objects under a new one (what the converter makes of a prefab): a
    /// SkinnedMeshRenderer on each skinned mesh's node, bones found by name under the new object, and an Animator
    /// on it playing the model's first animation.</summary>
    static (Entity root, Animator animator, Entity[] nodes) Spawn(LiveScene scene, ModelData m, string path, Vector3 at, float yaw, float scale)
    {
        var root = scene.Spawn(m.Name);
        root.transform.localPosition = at;
        root.transform.localRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, yaw * MathF.PI / 180);
        root.transform.localScale = new Vector3(scale);
        var nodes = new Entity[m.Nodes.Count];
        for (int i = 0; i < m.Nodes.Count; i++)
        {
            var n = m.Nodes[i];
            var e = nodes[i] = scene.Spawn(n.Name, n.Parent >= 0 ? nodes[n.Parent] : root);
            Matrix4x4.Decompose(n.Local, out var s, out var q, out var t);
            e.transform.localPosition = t; e.transform.localRotation = q; e.transform.localScale = s;
            if (n.Mesh >= 0 && n.Skin >= 0)
            {
                var smr = e.AddComponent<SkinnedMeshRenderer>();
                smr.model = path; smr.mesh = n.Name; smr.rootBone = root.transform;
            }
        }
        var animator = root.AddComponent<Animator>();
        if (m.Animations.Count > 0)
        {
            var a = m.Animations[0];
            var clip = new Clip(a.Name) { Loop = true };
            foreach (var ch in a.Channels)
            {
                int bone = animator.Bone(m.Nodes[ch.Node].Name);
                if (bone >= 0) clip.Tracks.Add(new Track(bone, (TrackPath)(int)ch.Path, (Interpolation)(int)ch.Interpolation, ch.Times, ch.Values));
            }
            animator.Controller.AddState("play", clip);
        }
        return (root, animator, nodes);
    }

    /// <summary>Pixels that differ from the empty stage: what the meshes and their shadows cover.</summary>
    static bool[] Mask(byte[] px, byte[] empty)
    {
        var m = new bool[px.Length / 4];
        for (int i = 0; i < m.Length; i++)
            m[i] = Math.Abs(px[i * 4] - empty[i * 4]) + Math.Abs(px[i * 4 + 1] - empty[i * 4 + 1]) + Math.Abs(px[i * 4 + 2] - empty[i * 4 + 2]) > 24;
        return m;
    }

    static (double iou, int area) Overlap(bool[] a, bool[] b)
    {
        int both = 0, either = 0, area = 0;
        for (int i = 0; i < a.Length; i++) { if (a[i] && b[i]) both++; if (a[i] || b[i]) either++; if (a[i]) area++; }
        return (either == 0 ? 1 : (double)both / either, area);
    }

    [Check("render-skinned", Order = 39)]
    static void Render()
    {
        const int W = 640, H = 480;
        string dir = Paths.Scratch("skinned");
        File.Copy(Fixture("SimpleSkin.gltf"), Path.Combine(dir, "SimpleSkin.gltf"));
        File.Copy(Fixture("CesiumMan.glb"), Path.Combine(dir, "CesiumMan.glb"));
        var simple = GltfImport.Import(File.ReadAllBytes(Fixture("SimpleSkin.gltf")), "SimpleSkin");
        int warnings = Log.Warnings;
        string shots = Paths.Of("docs/status/render");
        Directory.CreateDirectory(shots);

        using (var rr = RenderChecks.NewRenderer(W, H))
        {
            rr.ModelLoader = RenderCookers.EditorLoader(dir);
            rr.TemporalAntialiasing = false;   // the same pixels every frame, to compare pictures
            var r = new Runtime { Deterministic = true };
            var scene = Stage(r, new Vector3(-0.5f, 1.2f, 4.2f), new Vector3(5, 180, 0), 45);   // the strip faces +Z
            var (root, animator, nodes) = Spawn(scene, simple, "SimpleSkin.gltf", Vector3.Zero, 0, 1);
            var gpu = nodes[0].GetComponent<SkinnedMeshRenderer>();

            // the same strip made in code: Unity's Mesh with boneWeights and bindposes, bones set by hand
            var md = simple.Meshes[0];
            var codeMesh = new Mesh
            {
                vertices = md.Vertices.Select(v => v.Position).ToArray(), normals = md.Vertices.Select(v => v.Normal).ToArray(),
                triangles = md.Indices.Select(i => (int)i).ToArray(),
                bindposes = simple.Skins[0].InverseBind,
                boneWeights = md.Skin.Select(s => new BoneWeight { boneIndex0 = s.Joint0, boneIndex1 = s.Joint1, boneIndex2 = s.Joint2, boneIndex3 = s.Joint3, weight0 = s.Weights.X, weight1 = s.Weights.Y, weight2 = s.Weights.Z, weight3 = s.Weights.W }).ToArray(),
            };
            var codeObject = scene.Spawn("Code skin");
            var code = codeObject.AddComponent<SkinnedMeshRenderer>();
            code.sharedMesh = codeMesh;
            code.bones = simple.Skins[0].Joints.Select(j => nodes[j].transform).ToArray();
            // and on the CPU: BakeMesh into an ordinary mesh
            var bakedObject = scene.Spawn("Baked");
            var baked = new Mesh();
            bakedObject.AddComponent<MeshFilter>().sharedMesh = baked;
            var bakedRenderer = bakedObject.AddComponent<MeshRenderer>();

            void Show(Renderer only) { gpu.enabled = only == gpu; code.enabled = only == code; bakedRenderer.enabled = only == bakedRenderer; }

            Show(null);
            var empty = rr.RenderAndRead(scene);
            Show(gpu);
            var rest = rr.RenderAndRead(scene);
            Expect.Equal(1, rr.SkinnedDraws, "skinned draws");
            Expect.Equal(2, rr.SkinnedBones, "bones gathered");

            r.Step(75);   // 1.25 s into the clip: the upper bone has turned well over
            float turned = MathF.Acos(Math.Clamp(MathF.Abs(nodes[2].transform.localRotation.W), 0, 1)) * 2 * 180 / MathF.PI;
            Expect.That(turned > 30, $"the Animator turned the upper bone ({turned:F0}°)");
            var bentGpu = rr.RenderAndRead(scene);
            Show(code);
            var bentCode = rr.RenderAndRead(scene);
            code.BakeMesh(baked);
            Show(bakedRenderer);
            var bentCpu = rr.RenderAndRead(scene);
            Show(gpu);
            GpuDevice.WritePng(Path.Combine(shots, "skinned-simple.png"), Side(rest, bentGpu, W, H), W * 2, H);

            var mRest = Mask(rest, empty); var mGpu = Mask(bentGpu, empty); var mCode = Mask(bentCode, empty); var mCpu = Mask(bentCpu, empty);
            var (restVsBent, area) = Overlap(mRest, mGpu);
            Expect.That(area > W * H / 100 && restVsBent < 0.8, $"the strip bends: {area} pixels, overlap with its rest pose {restVsBent:F2}");
            var (gpuVsCpu, _) = Overlap(mGpu, mCpu);
            var (codeVsCpu, _) = Overlap(mCode, mCpu);
            Expect.That(gpuVsCpu > 0.97 && codeVsCpu > 0.97, $"GPU skinning matches the CPU's BakeMesh: model {gpuVsCpu:F3}, code mesh {codeVsCpu:F3} of pixels shared");

            // a quarter of the clip later it has moved again, and drawing allocates nothing
            for (int i = 0; i < 30; i++) { r.Step(); rr.RenderAndRead(scene); }
            var buffer = new byte[W * H * 4];
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int i = 0; i < 60; i++) { r.Step(); rr.RenderAndRead(scene, buffer); }
            long bytes = GC.GetAllocatedBytesForCurrentThread() - before;
            Expect.That(bytes <= 60 * 16, $"60 frames of animating and drawing a skinned mesh allocated {bytes} B");
            Note.Add($"SimpleSkin bent by its Animator (overlap with rest {restVsBent:F2}); GPU against BakeMesh {gpuVsCpu:F3} and {codeVsCpu:F3}; {bytes} B over 60 frames");
        }

        // CesiumMan walking (textured, 19 bones), three steps of the walk side by side, and as a plain Model
        using (var rr = RenderChecks.NewRenderer(W, H))
        {
            rr.ModelLoader = RenderCookers.EditorLoader(dir);
            rr.TemporalAntialiasing = false;
            var cesium = GltfImport.Import(File.ReadAllBytes(Fixture("CesiumMan.glb")), "CesiumMan");
            var r = new Runtime { Deterministic = true };
            var scene = Stage(r, new Vector3(0, 1.1f, -3.4f), new Vector3(8, 0, 0), 50);
            var men = new List<Animator>();
            for (int k = 0; k < 3; k++)
            {
                var (_, animator, _) = Spawn(scene, cesium, "CesiumMan.glb", new Vector3(-1.1f + 1.1f * k, 0, 0), -90, 1);
                men.Add(animator);
            }
            var model = scene.Spawn("Rest pose");
            model.transform.localPosition = new Vector3(2.4f, 0, 2.5f);
            model.transform.localRotation = Quaternion.CreateFromAxisAngle(Vector3.UnitY, -MathF.PI * 0.75f);
            model.AddComponent<Kettle.Render.Model>().model = "CesiumMan.glb";
            r.Step(1);
            for (int k = 0; k < 3; k++) men[k].Play("play", k / 3f);   // three moments of the walk
            r.Step(1);
            var px = rr.RenderAndRead(scene);
            string shot = Path.Combine(shots, "skinned-cesium.png");
            GpuDevice.WritePng(shot, px, W, H);
            Expect.Equal(4, rr.SkinnedDraws, "three walking men and the model in its own pose are skinned draws");
            Expect.That(rr.ShadowDraws >= 4, $"skinned meshes cast shadows ({rr.ShadowDraws} shadow draws)");
            Golden(rr, px, W, H, shot, "skinned-cesium.png");
        }
        Expect.Equal(warnings, Log.Warnings, "no warnings");
    }

    static byte[] Side(byte[] a, byte[] b, int w, int h)
    {
        var o = new byte[w * 2 * h * 4];
        for (int y = 0; y < h; y++)
        {
            Buffer.BlockCopy(a, y * w * 4, o, y * w * 8, w * 4);
            Buffer.BlockCopy(b, y * w * 4, o, y * w * 8 + w * 4, w * 4);
        }
        return o;
    }

    /// <summary>Against the stored picture on lavapipe (deterministic): stored the first time.</summary>
    static void Golden(SceneRenderer rr, byte[] px, int w, int h, string shot, string name)
    {
        string golden = Paths.Of("checks/golden/" + name);
        if (!File.Exists(golden)) { File.Copy(shot, golden); Note.Add($"stored a new golden picture {name}"); return; }
        if (!rr.Device.Adapter.Contains("llvmpipe")) { Note.Add($"on {rr.Device.Adapter}: golden comparison is for lavapipe only"); return; }
        var img = StbImageSharp.ImageResult.FromMemory(File.ReadAllBytes(golden), StbImageSharp.ColorComponents.RedGreenBlueAlpha);
        Expect.That(img.Width == w && img.Height == h, "golden size");
        int differ = 0; double sum = 0;
        for (int i = 0; i < px.Length; i += 4)
        {
            int d = Math.Max(Math.Abs(px[i] - img.Data[i]), Math.Max(Math.Abs(px[i + 1] - img.Data[i + 1]), Math.Abs(px[i + 2] - img.Data[i + 2])));
            if (d > 8) differ++;
            sum += d;
        }
        double mean = sum / (w * h);
        Expect.That(differ <= w * h / 500 && mean < 1.0, $"picture differs from {golden}: {differ} pixels off by more than 8, mean {mean:F2} (see {shot})");
        Note.Add($"matches {name} ({differ} pixels off, mean {mean:F2})");
    }
}
