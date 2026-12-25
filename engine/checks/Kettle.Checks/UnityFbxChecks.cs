using System.Numerics;
using System.Text;
using Kettle.Platform;
using Kettle.Render;
using Kettle.Unity.Import;

namespace Kettle.Checks;

/// <summary>
/// FBX models in a converted Unity project (UnityFbx): a scene places three model files as Unity does (prefab
/// instances of the model), one with an override on a part named through the meta's old ID table and a material
/// remapped by the meta; the same props saved Z up land where the Y-up file's do; a skinned figure keeps its bones,
/// weights and bind poses, bends when its spine turns, and its clips are cut as the meta says.
/// Fixtures (checks/fixtures/fbx): made by make.py in Blender, CC0.
/// </summary>
static class UnityFbxChecks
{
    const string Props = "fb000000000000000000000000000001", PropsZup = "fb000000000000000000000000000002", Walker = "fb000000000000000000000000000003",
        Wood = "fb000000000000000000000000000004", Green = "fb000000000000000000000000000005", Shed = "fb000000000000000000000000000006";

    static void Copy(string root, string rel, string fixture, string meta)
    {
        string path = Path.Combine(root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.Copy(Paths.Of("checks/fixtures/fbx/" + fixture), path, true);
        File.WriteAllText(path + ".meta", meta);
    }

    static void MakeProject(string root)
    {
        if (Directory.Exists(root)) Directory.Delete(root, true);
        // props.fbx: an old meta (Unity 2018) with its ID table; Red remapped to a project material
        Copy(root, "Assets/Models/props.fbx", "props.fbx", $$"""
            fileFormatVersion: 2
            guid: {{Props}}
            ModelImporter:
              serializedVersion: 23
              fileIDToRecycleName:
                100000: //RootNode
                100002: Crate
                100004: Post
                400000: //RootNode
                400002: Crate
                400004: Post
                2300000: Crate
                2300002: Post
                3300000: Crate
                3300002: Post
                4300000: Crate
                4300002: Post
              externalObjects:
              - first:
                  type: UnityEngine:Material
                  assembly: UnityEngine.CoreModule
                  name: Red
                second: {fileID: 2100000, guid: {{Green}}, type: 2}
              materials:
                importMaterials: 1
                materialName: 0
                materialSearch: 1
                materialLocation: 1
              animations:
                clipAnimations: []
              meshes:
                globalScale: 1
                useFileScale: 1
              importAnimation: 1
              animationType: 0
            """);
        // the same props saved Z up, with a newer meta (no table: hashed IDs)
        Copy(root, "Assets/Models/props-zup.fbx", "props-zup.fbx", $"fileFormatVersion: 2\nguid: {PropsZup}\nModelImporter:\n  serializedVersion: 22200\n  internalIDToNameTable: []\n  externalObjects: {{}}\n  materials:\n    materialLocation: 1\n");
        // the walker: two clips cut from its take, frames 1-30 and 1-15
        Copy(root, "Assets/Characters/walker.fbx", "walker.fbx", $"""
            fileFormatVersion: 2
            guid: {Walker}
            ModelImporter:
              serializedVersion: 22200
              internalIDToNameTable: []
              materials:
                materialLocation: 1
              animations:
                clipAnimations:
                - serializedVersion: 16
                  name: Bend
                  takeName: Scene
                  firstFrame: 1
                  lastFrame: 30
                  loopTime: 1
                  events: []
                - serializedVersion: 16
                  name: BendHalf
                  takeName: Scene
                  firstFrame: 1
                  lastFrame: 15
                  loopTime: 0
                  events:
                  - time: 0.5
                    functionName: Step
              meshes:
                globalScale: 1
                useFileScale: 1
              animationType: 2
            """);
        Copy(root, "Assets/Models/Textures/wood.png", "wood.png", $"fileFormatVersion: 2\nguid: {Wood}\nTextureImporter:\n  sRGBTexture: 1\n");
        UnityChecks.Write(root, "Assets/Materials/Green.mat", UnityChecks.Header + "--- !u!21 &2100000\nMaterial:\n  m_Name: Green\n  m_SavedProperties:\n    m_Colors:\n    - _Color: {r: 0.1, g: 0.8, b: 0.2, a: 1}\n", Green);

        var sb = new StringBuilder(UnityChecks.Header);
        sb.Append("--- !u!1 &100\nGameObject:\n  m_Name: Main Camera\n  m_Component:\n  - component: {fileID: 101}\n  - component: {fileID: 102}\n  m_IsActive: 1\n");
        sb.Append("--- !u!4 &101\nTransform:\n  m_GameObject: {fileID: 100}\n  m_LocalRotation: {x: 0.13052619, y: 0, z: 0, w: 0.9914449}\n  m_LocalPosition: {x: 0, y: 2.5, z: -7}\n  m_LocalScale: {x: 1, y: 1, z: 1}\n  m_Children: []\n  m_Father: {fileID: 0}\n");
        sb.Append("--- !u!20 &102\nCamera:\n  m_GameObject: {fileID: 100}\n  m_Enabled: 1\n  m_BackGroundColor: {r: 0.55, g: 0.7, b: 0.9, a: 1}\n  near clip plane: 0.1\n  far clip plane: 100\n  field of view: 50\n");
        sb.Append("--- !u!1 &200\nGameObject:\n  m_Name: Sun\n  m_Component:\n  - component: {fileID: 201}\n  - component: {fileID: 202}\n  m_IsActive: 1\n");
        sb.Append("--- !u!4 &201\nTransform:\n  m_GameObject: {fileID: 200}\n  m_LocalRotation: {x: 0.4082179, y: -0.2345697, z: 0.1093816, w: 0.8754261}\n  m_LocalPosition: {x: 0, y: 3, z: 0}\n  m_LocalScale: {x: 1, y: 1, z: 1}\n  m_Children: []\n  m_Father: {fileID: 0}\n");
        sb.Append("--- !u!108 &202\nLight:\n  m_GameObject: {fileID: 200}\n  m_Enabled: 1\n  m_Type: 1\n  m_Color: {r: 1, g: 1, b: 1, a: 1}\n  m_Intensity: 1.2\n");
        void Instance(long id, string guid, float x, float z, string more = "")
        {
            sb.Append($"--- !u!1001 &{id}\nPrefabInstance:\n  m_Modification:\n    m_TransformParent: {{fileID: 0}}\n    m_Modifications:\n");
            string root = guid == Props ? "400000" : RootTransform(guid);
            sb.Append($"    - target: {{fileID: {root}, guid: {guid}, type: 3}}\n      propertyPath: m_LocalPosition.x\n      value: {x}\n      objectReference: {{fileID: 0}}\n");
            sb.Append($"    - target: {{fileID: {root}, guid: {guid}, type: 3}}\n      propertyPath: m_LocalPosition.z\n      value: {z}\n      objectReference: {{fileID: 0}}\n");
            sb.Append(more);
            sb.Append($"    m_RemovedComponents: []\n  m_SourcePrefab: {{fileID: 100100000, guid: {guid}, type: 3}}\n");
        }
        // the props, their crate pushed up 1 by an override on its transform (400002 in the meta's table)
        Instance(1000, Props, 0, 0, $"    - target: {{fileID: 400002, guid: {Props}, type: 3}}\n      propertyPath: m_LocalPosition.y\n      value: 1.5\n      objectReference: {{fileID: 0}}\n");
        Instance(2000, PropsZup, 0, 3);
        Instance(3000, Walker, -3, 1);
        UnityChecks.Write(root, "Assets/Scenes/Shed.unity", sb.ToString(), Shed);
    }

    /// <summary>The root Transform's hashed ID (Unity 2019.3 and later: XXH64 of its type and path).</summary>
    static string RootTransform(string guid) =>
        unchecked((long)System.IO.Hashing.XxHash64.HashToUInt64(Encoding.UTF8.GetBytes("Type:Transform->//RootNode/root/Transform"))).ToString(System.Globalization.CultureInfo.InvariantCulture);

    [Check("unity-fbx", Order = 46)]
    static void ConvertFbx()
    {
        string root = Paths.Scratch("unity-fbx-project"), outDir = Paths.Scratch("unity-fbx-converted");
        MakeProject(root);
        var project = new UnityProject(root);
        var conv = new UnityConverter(project, outDir);
        conv.ConvertScene("Assets/Scenes/Shed.unity", out var written);
        conv.WriteProject("Shed", new[] { written });
        string first = File.ReadAllText(Path.Combine(outDir, written));
        new UnityConverter(new UnityProject(root), outDir).ConvertScene("Assets/Scenes/Shed.unity", out _);
        Expect.Equal(first, File.ReadAllText(Path.Combine(outDir, written)), "converting twice gives the same scene");
        Expect.That(!project.Problems.Any(), "nothing left behind: " + string.Join("; ", project.Problems.Select(p => $"{p.Key}: {p.Value}")));

        // the virtual prefab: the meta's table names its objects
        var props = project.File(Props) ?? throw new CheckFailed("props.fbx isn't read as a prefab");
        Expect.That(props.Get(100002)?.Body["m_Name"]?.Text == "Crate" && props.Get(400004)?.ClassId == 4 && props.Get(4300000)?.ClassId == 43,
            "props.fbx's objects carry the IDs its meta's table gives");

        var r = UnityChecks.LoadConverted(outDir, written, out var scene);
        static IEnumerable<Entity> Walk(Entity e) { yield return e; foreach (var c in e.children) foreach (var d in Walk(c)) yield return d; }
        var all = scene.roots.SelectMany(Walk).ToList();
        Entity Find(string name, Entity under = null) => (under == null ? all : Walk(under).ToList()).FirstOrDefault(e => e.name == name) ?? throw new CheckFailed($"no object \"{name}\"");

        var propsRoot = Find("props");
        var zupRoot = Find("props-zup");
        var crate = Find("Crate", propsRoot); var post = Find("Post", propsRoot);
        Expect.That(crate.transform.parent == propsRoot.transform && post.transform.parent == propsRoot.transform, "the file's objects under the model's root, named as in the file");
        Expect.Equal(1.5f, crate.transform.localPosition.Y, "the crate's override (by its ID in the meta's table) applied");
        // Blender's objects are 100 times scaled in a centimetre file: Unity's file scale (0.01) undoes it
        var postWorld = post.transform.position;
        Expect.That(MathF.Abs(postWorld.Y - 1) < 1e-3f && MathF.Abs(MathF.Abs(postWorld.X) - 1) < 1e-3f, $"the post stands at its place in metres ({postWorld})");
        var zPost = Find("Post", zupRoot).transform.position - zupRoot.transform.position;
        Expect.That(Vector3.Distance(zPost, postWorld - propsRoot.transform.position) < 1e-3f, $"the Z-up file's post lands where the Y-up file's does ({zPost})");

        var crateModel = crate.GetComponent<Model>() ?? throw new CheckFailed("the crate isn't a Model");
        var cm = ModelFormat.Read(File.ReadAllBytes(Path.Combine(outDir, crateModel.model)));
        var mesh = cm.Meshes[0];
        Expect.That(mesh.SubMeshes.Count == 2 && cm.Materials.Count == 2, $"the crate's two materials as sub-meshes of one mesh ({mesh.SubMeshes.Count}, {cm.Materials.Count})");
        Expect.That(cm.Materials[0].BaseColor.Y > cm.Materials[0].BaseColor.X * 3, $"Red remapped by the meta to the project's Green ({cm.Materials[0].BaseColor})");
        Expect.That(cm.Materials[1].BaseColor.Z > cm.Materials[1].BaseColor.X * 3, $"Blue made from the file's own material ({cm.Materials[1].BaseColor})");
        var worldCorner = Vector3.Transform(mesh.Vertices.Aggregate(new Vector3(-1e9f), (a, v) => Vector3.Max(a, v.Position)), crate.transform.localToWorldMatrix) - crate.transform.position;
        Expect.That(Vector3.Distance(new Vector3(0.5f), new Vector3(MathF.Abs(worldCorner.X), MathF.Abs(worldCorner.Y), MathF.Abs(worldCorner.Z))) < 1e-3f, $"the crate is a metre across ({worldCorner})");
        // the triangles wind clockwise seen from outside: each one's normal agrees with its corners'
        int wrong = 0;
        for (int i = 0; i + 2 < mesh.Indices.Count; i += 3)
        {
            var a = mesh.Vertices[(int)mesh.Indices[i]]; var b = mesh.Vertices[(int)mesh.Indices[i + 1]]; var c = mesh.Vertices[(int)mesh.Indices[i + 2]];
            if (Vector3.Dot(Vector3.Cross(b.Position - a.Position, c.Position - a.Position), a.Normal) <= 0) wrong++;
        }
        Expect.Equal(0, wrong, "triangles face the way their normals do");
        var postModel = ModelFormat.Read(File.ReadAllBytes(Path.Combine(outDir, post.GetComponent<Model>().model)));
        Expect.That(postModel.Materials[0].BaseColorTexture >= 0 && postModel.Textures[0].Name == "wood", "the post's texture found in the project by the name the file gives");

        // the walker: a skinned mesh whose bones are the model's objects
        var walker = Find("walker");
        var body = Find("Body", walker);
        var smr = body.GetComponent<SkinnedMeshRenderer>() ?? throw new CheckFailed("Body isn't a SkinnedMeshRenderer");
        var hips = Find("Hips", walker); var spine = Find("Spine", walker);
        Expect.That(smr.rootBone == hips.transform, $"its root bone is Hips ({smr.rootBone?.entity.name})");
        var wm = ModelFormat.Read(File.ReadAllBytes(Path.Combine(outDir, smr.model)));
        var skin = wm.Skins.Single();
        Expect.That(skin.JointNames.SequenceEqual(new[] { "Hips", "Spine" }) && wm.Meshes[0].IsSkinned, $"the skin's bones by name ({string.Join(", ", skin.JointNames)})");
        // at rest, each bone's inverse bind pose times the bone's place is the mesh's own place
        foreach (var (bone, j) in new[] { (hips, 0), (spine, 1) })
        {
            var rest = skin.InverseBind[j] * bone.transform.localToWorldMatrix;
            var meshWorld = body.transform.localToWorldMatrix;
            float err = 0;
            for (int k = 0; k < 16; k++) err = MathF.Max(err, MathF.Abs(rest[k / 4, k % 4] - meshWorld[k / 4, k % 4]));
            Expect.That(err < 1e-3f, $"{bone.name}'s bind pose fits the scene's bones at rest (off by {err})");
        }
        float tall = wm.Meshes[0].Vertices.Max(v => Vector3.Transform(v.Position, body.transform.localToWorldMatrix).Y) - walker.transform.position.Y;
        Expect.That(MathF.Abs(tall - 2) < 1e-3f, $"the figure stands two metres tall ({tall})");

        // the clips, cut from the take as the meta says, in animations/
        var clips = ModelFormat.Read(File.ReadAllBytes(Path.Combine(outDir, UnityConverter.ClipsPath("Assets/Characters/walker.fbx"))));
        Expect.That(clips.Animations.Select(a => a.Name).SequenceEqual(new[] { "Bend", "BendHalf" }), $"its two clips ({string.Join(", ", clips.Animations.Select(a => a.Name))})");
        Expect.That(MathF.Abs(clips.Animations[0].Length - 29 / 30f) < 1e-3f && MathF.Abs(clips.Animations[1].Length - 14 / 30f) < 1e-3f,
            $"frames 1-30 and 1-15 at 30 a second ({clips.Animations[0].Length}, {clips.Animations[1].Length})");
        int spineNode = clips.Nodes.FindIndex(n => n.Name == "Spine");
        var turn = clips.Animations[1].Channels.Single(c => c.Node == spineNode && c.Path == AnimationPath.Rotation);
        var last = new Quaternion(turn.Values[^4], turn.Values[^3], turn.Values[^2], turn.Values[^1]);
        var firstQ = new Quaternion(turn.Values[0], turn.Values[1], turn.Values[2], turn.Values[3]);
        float bent = 2 * MathF.Acos(Math.Clamp(MathF.Abs(Quaternion.Dot(firstQ, last)), 0, 1)) * 180 / MathF.PI;
        Expect.That(MathF.Abs(bent - 60) < 1, $"BendHalf ends with the spine turned 60° from where it starts ({bent:F1}°)");
        Expect.That(conv.Report.ToMarkdown("Shed").Contains("Step") || conv.Report.SkippedCount > 0, "the clip's event is reported as left behind");

        // drawn: the props, the Z-up props, the walker bent by turning its spine as BendHalf's last key does
        spine.transform.localRotation = new Quaternion(turn.Values[^4], turn.Values[^3], turn.Values[^2], turn.Values[^1]);
        using var rr = RenderChecks.NewRenderer(640, 360);
        rr.ContentRoot = outDir;
        var px = rr.RenderAndRead(scene);
        GpuDevice.WritePng(Paths.Of("docs/status/unity-fbx.png"), px, 640, 360);
        Expect.That(rr.Draws >= 7, $"drawn: two crates of two materials, two posts, the walker ({rr.Draws} draws)");
        Note.Add($"{all.Count} objects from three model files; {conv.Report.Converted.Values.Sum()} things brought over, {conv.Report.SkippedCount} left behind");
        r.Dispose();
    }
}
