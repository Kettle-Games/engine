using System.Numerics;
using Kettle.Platform;
using Kettle.Unity.Import;

namespace Kettle.Checks;

/// <summary>A design asset as Bards writes them: numbers, a flag, a kind, nested settings, a list, a picture and
/// another asset.</summary>
public sealed class TuningSample : ScriptableObject
{
    public enum Gait { Walk, Trot, Gallop }

    [Serializable]
    public class Stride
    {
        public string name;
        public float length = 1;
        public Gait gait;
    }

    public float speed = 1;
    public bool canJump;
    public Gait start;
    [SerializeField] Stride main = new();
    public List<Stride> strides = new();
    public Sprite icon;
    public Texture2D picture;
    public TuningSample fallback;
    public Entity model;
    public int awakened;

    public Stride Main => main;
    protected override void Awake() => awakened++;
}

/// <summary>A behaviour naming assets in its fields.</summary>
public sealed class AssetHolder : Behaviour
{
    public Sprite icon;
    public TuningSample tuning;
}

static class UnityAssetChecks
{
    const string ScriptGuid = "5a1c0000000000000000000000000001", PictureGuid = "5a1c0000000000000000000000000002",
        TuningGuid = "5a1c0000000000000000000000000003", ChildGuid = "5a1c0000000000000000000000000004",
        ModelGuid = "5a1c0000000000000000000000000005";

    [Check("unity-assets", Order = 49)]
    static void UnityAssets()
    {
        string root = Paths.Scratch("unity-assets-project"), outDir = Paths.Scratch("unity-assets-converted");
        if (Directory.Exists(root)) Directory.Delete(root, true);
        if (Directory.Exists(outDir)) Directory.Delete(outDir, true);
        Make(root);

        var conv = new UnityConverter(new UnityProject(root), outDir);
        conv.WriteProject("Assets", []);
        Expect.That(File.Exists(Path.Combine(outDir, "resources.json")), "resources.json names what Resources folders hold");
        Expect.That(File.Exists(Path.Combine(outDir, "Assets/Resources/Tuning.asset")) && File.Exists(Path.Combine(outDir, "Assets/Data/Child.asset")),
            "the Resources asset and the asset it names are written");
        Expect.That(File.Exists(Path.Combine(outDir, "Assets/UI/leaf.png")) && File.Exists(Path.Combine(outDir, "Assets/UI/leaf.png.sprite.json")),
            "the picture, with its sprite settings beside it");

        var r = new Runtime();
        r.Types.Register(typeof(TuningSample).Assembly);
        r.ReadFile = path => File.Exists(Path.Combine(outDir, path)) ? File.ReadAllBytes(Path.Combine(outDir, path)) : null;
        r.FindPrefab = path => File.Exists(Path.Combine(outDir, path)) ? SceneFormat.Load(Path.Combine(outDir, path)) : null;
        Resources.Loader = r.Resource;
        try
        {
            var t = Resources.Load<TuningSample>("Tuning");
            Expect.That(t != null, "Resources.Load finds the asset by name");
            Expect.That(t.speed == 6.5f && t.canJump && t.start == TuningSample.Gait.Trot, "numbers, a flag saved as 1, a kind saved as its number");
            Expect.That(t.Main is { name: "long", length: 2.5f, gait: TuningSample.Gait.Gallop }, "a [SerializeField] nested class");
            Expect.That(t.strides.Count == 2 && t.strides[1].name == "short" && t.strides[1].length == 0.5f && t.strides[0].length == 1,
                "a list of them (a field the file leaves out keeps the code's default)");
            Expect.Equal(1, t.awakened, "Awake runs once, after the fields are set");
            Expect.That(Resources.Load<TuningSample>("Tuning") == t, "loaded once per runtime");
            Expect.That(t.fallback is { name: "Child", speed: 2 }, "an asset named in an asset");
            Expect.That(t.model is { name: "Lute" } && t.model.transform.localPosition.Y == 2 && t.fallback.model == null,
                $"a prefab named in an asset: written, and loaded as its template ({t.model?.name ?? "none"})");

            var pic = t.picture;
            Expect.That(pic is { width: 4, height: 2 }, "a picture field: the PNG decoded");
            Expect.That(pic.GetPixel(0, 1) == Color.red && pic.GetPixel(0, 0) == Color.blue, "row 0 is the bottom, as in Unity");
            var icon = t.icon;
            Expect.That(icon != null && icon.texture == pic, "the sprite is of the same picture (loaded once)");
            Expect.That(icon.pixelsPerUnit == 50 && icon.border == new Vector4(1, 0, 1, 0) && icon.pivot == new Vector2(0, 2),
                "the sprite's pixels per unit, border and pivot from its import settings");

            // a behaviour's fields name assets the same way, and write them back as their paths
            var scene = r.Load(new SceneData { Name = "assets" }, "assets");
            var e = scene.Spawn("holder");
            var holder = e.AddComponent<AssetHolder>();
            var type = r.Types.Of(typeof(AssetHolder));
            type.Field("icon").Set(holder, Value.Of("Assets/UI/leaf.png"), null);
            type.Field("tuning").Set(holder, Value.Of("Assets/Resources/Tuning.asset"), null);
            Expect.That(holder.icon == icon && holder.tuning == t, "a behaviour's sprite and asset fields");
            Expect.Equal("Assets/Resources/Tuning.asset", type.Field("tuning").Get(holder).AsString, "an asset field saves its path");
            Expect.That(Resources.Load<TuningSample>("Missing") == null, "a name Resources doesn't hold: null");
        }
        finally { Resources.Loader = null; }

        // a scene's pictures read ahead on workers while it's built (as Unity's scene load brings its textures in): the
        // picture is read once, there, and handed to the field that names it
        var ahead = new Runtime();
        ahead.Types.Register(typeof(TuningSample).Assembly);
        int pngReads = 0;
        ahead.ReadFile = path =>
        {
            if (path.EndsWith(".png")) Interlocked.Increment(ref pngReads);
            return File.Exists(Path.Combine(outDir, path)) ? File.ReadAllBytes(Path.Combine(outDir, path)) : null;
        };
        var saved = new SceneData { Name = "ahead" };
        var holderData = new ObjectData { Id = ObjectId.New(), Name = "holder" };
        var iconField = new ComponentData { Id = ObjectId.New(), Type = nameof(AssetHolder) };
        iconField.Fields.Add(new("icon", Value.Of("Assets/UI/leaf.png")));
        holderData.Components.Add(iconField);
        saved.Insert(holderData, 0);
        Expect.Equal(1, ahead.ReadAhead(saved), "one picture to read ahead");
        var built = ahead.Load(saved, "ahead");
        var read = built.Find(holderData.Id)?.GetComponent<AssetHolder>()?.icon?.texture;
        Expect.That(read is { width: 4, height: 2 } && read.GetPixel(0, 1) == Color.red, "the field gets the picture read ahead");
        Expect.Equal(1, pngReads, "the picture is read once");
        Expect.Equal(0, ahead.ReadAhead(saved), "a picture already loaded isn't read again");

        // a data asset read ahead too: parsed on a worker, and what it names (a picture, another asset) with it
        var deep = new Runtime();
        deep.Types.Register(typeof(TuningSample).Assembly);
        int pictureReads = 0, assetReads = 0;
        deep.ReadFile = path =>
        {
            if (path.EndsWith(".png")) Interlocked.Increment(ref pictureReads);
            if (path.EndsWith(".asset")) Interlocked.Increment(ref assetReads);
            return File.Exists(Path.Combine(outDir, path)) ? File.ReadAllBytes(Path.Combine(outDir, path)) : null;
        };
        var deepScene = new SceneData { Name = "deep" };
        var deepHolder = new ObjectData { Id = ObjectId.New(), Name = "holder" };
        var tuningField = new ComponentData { Id = ObjectId.New(), Type = nameof(AssetHolder) };
        tuningField.Fields.Add(new("tuning", Value.Of("Assets/Resources/Tuning.asset")));
        deepHolder.Components.Add(tuningField);
        deepScene.Insert(deepHolder, 0);
        Expect.Equal(1, deep.ReadAhead(deepScene), "one data asset to read ahead");
        var deepBuilt = deep.Load(deepScene, "deep");
        var tuned = deepBuilt.Find(deepHolder.Id)?.GetComponent<AssetHolder>()?.tuning;
        Expect.That(tuned is { speed: 6.5f } && tuned.fallback != null && tuned.picture is { width: 4, height: 2 },
            "the field gets the data asset parsed ahead, with its picture and the asset it names");
        Expect.Equal(1, pictureReads, "its picture is read once (ahead)");
        Expect.Equal(2, assetReads, "and each asset once (ahead)");
        Expect.That(!deep.ReadAheadPath("Assets/UI/leaf.png"), "a path already loaded isn't read ahead again");
        Expect.That(!deep.ReadAheadPath("Assets/UI/notes.txt"), "nor a kind no one reads ahead");
        Note.Add("a design asset with nested settings, a list, a picture, its sprite and another asset; Resources.Load by name; behaviours' asset fields; a scene's pictures read ahead, and its data assets with what they name");
    }

    static void Make(string root)
    {
        void Write(string rel, string text)
        {
            string p = Path.Combine(root, rel);
            Directory.CreateDirectory(Path.GetDirectoryName(p)!);
            File.WriteAllText(p, text);
        }
        void Meta(string rel, string guid, string extra = "") => Write(rel + ".meta", $"fileFormatVersion: 2\nguid: {guid}\n{extra}");

        Write("Assets/Scripts/TuningSample.cs", """
            using System.Collections.Generic;
            using UnityEngine;

            public class TuningSample : ScriptableObject
            {
                public enum Gait { Walk, Trot, Gallop }
                [System.Serializable] public class Stride { public string name; public float length = 1; public Gait gait; }
                public float speed = 1;
                public bool canJump;
                public Gait start;
                [SerializeField] Stride main = new();
                public List<Stride> strides = new();
                public Sprite icon;
                public Texture2D picture;
                public TuningSample fallback;
                public GameObject model;
            }
            """ + "\n");
        Meta("Assets/Scripts/TuningSample.cs", ScriptGuid);

        // 4×2: the top row red, the bottom blue (a PNG's first row is its top)
        var rgba = new byte[4 * 2 * 4];
        for (int i = 0; i < 8; i++) { rgba[i * 4 + (i < 4 ? 0 : 2)] = 255; rgba[i * 4 + 3] = 255; }
        GpuDevice.WritePng(Path.Combine(root, "Assets/UI/leaf.png"), rgba, 4, 2);
        Meta("Assets/UI/leaf.png", PictureGuid, """
            TextureImporter:
              spriteMode: 1
              spritePivot: {x: 0, y: 1}
              spriteBorder: {x: 1, y: 0, z: 1, w: 0}
              spritePixelsToUnits: 50
            """ + "\n");

        string Asset(string name, string body) => $"""
            %YAML 1.1
            %TAG !u! tag:unity3d.com,2011:
            --- !u!114 &11400000
            MonoBehaviour:
              m_ObjectHideFlags: 0
              m_GameObject: {"{"}fileID: 0{"}"}
              m_Enabled: 1
              m_Script: {"{"}fileID: 11500000, guid: {ScriptGuid}, type: 3{"}"}
              m_Name: {name}
              m_EditorClassIdentifier:
            {body}
            """ + "\n";
        Write("Assets/Resources/Tuning.asset", Asset("Tuning", $"""
              speed: 6.5
              canJump: 1
              start: 1
              main:
                name: long
                length: 2.5
                gait: 2
              strides:
              - name: walk
                gait: 0
              - name: short
                length: 0.5
                gait: 1
              icon: {"{"}fileID: 21300000, guid: {PictureGuid}, type: 3{"}"}
              picture: {"{"}fileID: 2800000, guid: {PictureGuid}, type: 3{"}"}
              fallback: {"{"}fileID: 11400000, guid: {ChildGuid}, type: 2{"}"}
              model: {"{"}fileID: 100100, guid: {ModelGuid}, type: 3{"}"}
            """));
        // a prefab the asset names (Bards' instruments name their world models so)
        Write("Assets/Models/Lute.prefab", """
            %YAML 1.1
            %TAG !u! tag:unity3d.com,2011:
            --- !u!1 &100100
            GameObject:
              m_Name: Lute
              m_Component:
              - component: {fileID: 100101}
              m_IsActive: 1
            --- !u!4 &100101
            Transform:
              m_GameObject: {fileID: 100100}
              m_LocalRotation: {x: 0, y: 0, z: 0, w: 1}
              m_LocalPosition: {x: 0, y: 2, z: 0}
              m_LocalScale: {x: 1, y: 1, z: 1}
              m_Children: []
              m_Father: {fileID: 0}
            """ + "\n");
        Meta("Assets/Models/Lute.prefab", ModelGuid);
        Meta("Assets/Resources/Tuning.asset", TuningGuid);
        Write("Assets/Data/Child.asset", Asset("Child", "  speed: 2\n  fallback: {fileID: 0}"));
        Meta("Assets/Data/Child.asset", ChildGuid);
    }
}
