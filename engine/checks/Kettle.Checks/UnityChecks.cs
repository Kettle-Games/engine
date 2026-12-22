using System.Text.Json;
using System.Diagnostics;
using System.Globalization;
using System.Numerics;
using System.Text;
using Kettle.Platform;
using Kettle.Render;
using Kettle.Unity.Import;

namespace Kettle.Checks;

/// <summary>Milestone 13: the Unity converter. A small made-up Unity project checks each piece; Bards itself is
/// converted and drawn when a clone is at hand (KETTLE_BARDS, a "bards" folder beside the engine's repository, or
/// C:\Projects\bards). Bards is only ever read.</summary>
public sealed class DataProbe : ScriptableObject
{
    public readonly List<string> calls = new();
    protected override void Awake() => calls.Add("Awake");
    protected override void OnEnable() => calls.Add("OnEnable");
    protected override void OnDisable() => calls.Add("OnDisable");
    protected override void OnDestroy() => calls.Add("OnDestroy");
}

public sealed class PrefsProbe : Behaviour
{
    [Range(0, 10), Tooltip("how fast"), FormerlySerializedAs("pace")] public float speed = 1;
    [SerializeField] float secret = 2;
    [NonSerialized] public float scratch;
    public float Secret => secret;
}

static class UnityChecks
{
    static bool Near(Vector3 a, Vector3 b) => Vector3.Distance(a, b) < 1e-3f;

    [Check("unity-names", Order = 43)]
    static void UnityNames()
    {
        // Mathf with Unity's documented meanings
        Expect.Equal(Mathf.Lerp(0, 10, 2f), 10f, "Lerp clamps t");
        Expect.Equal(Mathf.LerpUnclamped(0, 10, 2f), 20f, "LerpUnclamped doesn't");
        Expect.Equal(Mathf.InverseLerp(10, 20, 15), 0.5f, "InverseLerp");
        Expect.Equal(Mathf.InverseLerp(3, 3, 5), 0f, "InverseLerp of an empty range");
        Expect.Equal(Mathf.Repeat(-1, 3), 2f, "Repeat never goes negative");
        Expect.Equal(Mathf.PingPong(4, 3), 2f, "PingPong");
        Expect.Equal(Mathf.DeltaAngle(350, 10), 20f, "DeltaAngle takes the short way");
        Expect.Equal(Mathf.LerpAngle(350, 10, 0.5f), 360f, "LerpAngle across 0");
        Expect.Equal(Mathf.MoveTowards(0, 10, 3), 3f, "MoveTowards steps");
        Expect.Equal(Mathf.MoveTowards(9, 10, 3), 10f, "MoveTowards stops at the target");
        Expect.Equal(Mathf.MoveTowardsAngle(350, 10, 5), 355f, "MoveTowardsAngle");
        Expect.Equal(Mathf.SmoothStep(0, 1, 0.5f), 0.5f, "SmoothStep middle");
        Expect.Equal(Mathf.Sign(0), 1f, "Sign(0) is 1, as in Unity");
        Expect.Equal(Mathf.RoundToInt(2.5f), 2, "RoundToInt rounds halves to even");
        Expect.Equal(Mathf.FloorToInt(-0.5f), -1, "FloorToInt");
        Expect.Equal(Mathf.Max(1, 5, 3), 5, "Max of many");
        Expect.Equal(Mathf.ClosestPowerOfTwo(100), 128, "ClosestPowerOfTwo");
        Expect.That(Mathf.Approximately(1f, 1f + 1e-7f) && !Mathf.Approximately(1f, 1.001f), "Approximately");
        float v = 0, x = 0;
        for (int i = 0; i < 120; i++) x = Mathf.SmoothDamp(x, 10, ref v, 0.3f, Mathf.Infinity, 1f / 60);
        Expect.That(x > 9.9f && x <= 10f, $"SmoothDamp settles without overshooting ({x})");
        float n1 = Mathf.PerlinNoise(1.3f, 2.7f), n2 = Mathf.PerlinNoise(1.31f, 2.7f);
        Expect.That(n1 is >= 0 and <= 1 && MathF.Abs(n1 - n2) < 0.05f && n1 == Mathf.PerlinNoise(1.3f, 2.7f), "PerlinNoise is smooth, in 0–1 and repeatable");

        // Unity's statics and q * v on System.Numerics (C# 14 extension members)
        var look = Quaternion.LookRotation(new Vector3(1, 0, 1), Vector3.UnitY);
        Expect.That(Near(look * Vector3.UnitZ, Vector3.Normalize(new Vector3(1, 0, 1))) && Near(look * Vector3.UnitY, Vector3.UnitY), "LookRotation turns +Z to forward and keeps up");
        Expect.That(Near(Quaternion.Euler(0, 90, 0) * Vector3.UnitZ, Vector3.UnitX), "Euler(0, 90, 0) turns forward to right");
        Expect.That(Near(Quaternion.AngleAxis(90, Vector3.UnitY) * Vector3.UnitZ, Vector3.UnitX), "AngleAxis");
        Expect.That(Near(Quaternion.FromToRotation(Vector3.UnitX, Vector3.UnitY) * Vector3.UnitX, Vector3.UnitY), "FromToRotation");
        Expect.That(MathF.Abs(Quaternion.Angle(Quaternion.Identity, Quaternion.Euler(0, 30, 0)) - 30) < 0.01f, "Quaternion.Angle");
        Expect.That(MathF.Abs(Vector3.Angle(Vector3.UnitX, new Vector3(1, 1, 0)) - 45) < 0.01f, "Vector3.Angle");
        Expect.That(Vector3.SignedAngle(Vector3.UnitZ, Vector3.UnitX, Vector3.UnitY) > 0, "SignedAngle: +Z to +X turns positive about +Y");
        Expect.That(Near(Vector3.ProjectOnPlane(new Vector3(1, 2, 3), Vector3.UnitY), new Vector3(1, 0, 3)), "ProjectOnPlane");
        Expect.That(Near(Vector3.MoveTowards(Vector3.Zero, new Vector3(10, 0, 0), 3), new Vector3(3, 0, 0)), "Vector3.MoveTowards");

        // component lookups up and down the hierarchy
        var r = new Runtime();
        var s = r.Load(new SceneData(), "names");
        var root = s.Spawn("Root");
        var mid = s.Spawn("Mid", root);
        var leaf = s.Spawn("Leaf", mid);
        var top = root.AddComponent<Journal>();
        var low = leaf.AddComponent<Journal>();
        var walker = mid.AddComponent<Walker>();
        Expect.That(leaf.GetComponentInParent<Journal>() == low, "InParent starts at the entity itself");
        Expect.That(mid.GetComponentInParent<Journal>() == top, "InParent climbs");
        Expect.That(leaf.GetComponentInParent<Walker>() == walker, "InParent finds a middle one");
        Expect.That(root.GetComponentInChildren<Walker>() == walker, "InChildren goes down");
        Expect.That(mid.GetComponentInChildren<Spinner>() == null, "InChildren finds nothing when there is none");
        Expect.Equal(root.GetComponentsInChildren<Journal>().Length, 2, "GetComponentsInChildren");
        Expect.Equal(walker.GetComponentsInParent<Journal>().Length, 1, "GetComponentsInParent from a behaviour");
        root.transform.localPosition = new Vector3(5, 0, 0);
        root.transform.localRotation = Quaternion.Euler(0, 90, 0);
        root.transform.localScale = new Vector3(2, 2, 2);
        Expect.That(Near(root.transform.TransformPoint(new Vector3(0, 0, 1)), new Vector3(7, 0, 0)), $"TransformPoint {root.transform.TransformPoint(new Vector3(0, 0, 1))}");
        Expect.That(Near(root.transform.InverseTransformPoint(new Vector3(7, 0, 0)), new Vector3(0, 0, 1)), "InverseTransformPoint");
        Expect.That(Near(root.transform.TransformDirection(Vector3.UnitZ), Vector3.UnitX), "TransformDirection keeps length");
        Expect.That(leaf.transform.IsChildOf(root.transform) && !root.transform.IsChildOf(leaf.transform), "IsChildOf");
        leaf.transform.LookAt(leaf.transform.position + new Vector3(0, 0, -4));
        Expect.That(Near(leaf.transform.forward, -Vector3.UnitZ), $"LookAt {leaf.transform.forward}");
        Expect.That(root.transform.Find("Mid/Leaf") == leaf.transform && root.transform.Find("Nope") == null && leaf.transform.root == root.transform, "Find and root");
        var leafWorld = leaf.transform.position;
        leaf.transform.SetParent(null);
        Expect.That(leaf.parent == null && Near(leaf.transform.position, leafWorld) && Near(leaf.transform.lossyScale, new Vector3(2, 2, 2)), "SetParent keeps the world place and scale");
        leaf.transform.parent = mid.transform;
        Expect.That(leaf.parent == mid && Near(leaf.transform.position, leafWorld), "setting parent does too");

        // Unity's field attributes: [SerializeField] saves a private field, [NonSerialized] keeps a public one out
        var types = new ComponentTypes();
        var prefsType = types.Register<PrefsProbe>();
        Expect.That(prefsType.Field("secret") != null && prefsType.Field("scratch") == null && prefsType.Field("speed") != null, "SerializeField and NonSerialized");
        Expect.That(prefsType.Field("pace") == prefsType.Field("speed"), "FormerlySerializedAs finds the field by its old name");
        Expect.That(prefsType.Field("speed").Min == 0 && prefsType.Field("speed").Max == 10 && prefsType.Field("speed").Tooltip == "how fast", "Range and Tooltip read");
        // Unity's small value types
        var col = Color.red;
        col.a = 0.5f;
        Expect.That(col == new Color(1, 0, 0, 0.5f) && Color.Lerp(Color.black, Color.white, 2f) == Color.white && (Color.white * 0.5f).r == 0.5f, "Color: settable, Lerp clamps, arithmetic");
        Color.RGBToHSV(Color.HSVToRGB(0.6f, 0.5f, 0.8f), out float hh, out float ss, out float vv);
        Expect.That(MathF.Abs(hh - 0.6f) < 1e-4f && MathF.Abs(ss - 0.5f) < 1e-4f && MathF.Abs(vv - 0.8f) < 1e-4f, "HSV round trip");
        Color32 c32 = new Color(1, 0.5f, 0, 1);
        Expect.That(c32 == new Color32(255, 128, 0, 255) && ((Color)c32).g > 0.5f, "Color32 to and from Color");
        var rect = new Rect(1, 2, 4, 6);
        Expect.That(rect.Contains(new Vector2(4.9f, 7.9f)) && !rect.Contains(new Vector2(5, 3)) && rect.center == new Vector2(3, 5) && rect.Overlaps(Rect.MinMaxRect(4, 7, 9, 9)), "Rect");
        var box = new Bounds(Vector3.Zero, new Vector3(2, 2, 2));
        box.Encapsulate(new Vector3(3, 0, 0));
        Expect.That(box.min == new Vector3(-1, -1, -1) && box.max == new Vector3(3, 1, 1) && box.Contains(new Vector3(2, 0, 0)) && box.SqrDistance(new Vector3(5, 0, 0)) == 4, "Bounds");
        var cell = Vector2Int.FloorToInt(new Vector2(2.7f, -0.2f)) + Vector2Int.up;
        Expect.That(cell == new Vector2Int(2, 0) && (Vector2)cell == new Vector2(2, 0) && (Vector3Int.one * 2).sqrMagnitude == 12, "Vector2Int and Vector3Int");

        // Unity.Collections' fixed strings: the size they say, UTF-8, cut at a character boundary
        Expect.Equal(64, System.Runtime.CompilerServices.Unsafe.SizeOf<FixedString64Bytes>(), "FixedString64Bytes is 64 bytes");
        Expect.Equal(4096, System.Runtime.CompilerServices.Unsafe.SizeOf<FixedString4096Bytes>(), "FixedString4096Bytes is 4096 bytes");
        FixedString32Bytes fs = "héllo";
        Expect.That(fs.ToString() == "héllo" && fs.Length == 6 && fs == new FixedString32Bytes("héllo") && fs != "hello", "round trip and equality");
        var cut = new FixedString32Bytes(new string('é', 40));
        Expect.That(cut.Length == 28 && cut.ToString() == new string('é', 14), $"cut whole: {cut.Length} bytes");
        Expect.That(cut.CopyFromTruncated("hi") == CopyError.None && cut.ToString() == "hi"
            && cut.CopyFromTruncated(new string('x', 40)) == CopyError.Truncation && cut.Length == 29, "CopyFromTruncated");

        // layers: the built-in names, masks, and the saved member
        Expect.That(LayerMask.NameToLayer("Water") == 4 && LayerMask.NameToLayer("Nope") == -1 && LayerMask.LayerToName(2) == "Ignore Raycast", "layer names");
        Expect.Equal(1 << 0 | 1 << 4, LayerMask.GetMask("Default", "Water"), "GetMask");
        int asInt = new LayerMask(48);
        Expect.Equal(48, asInt, "a LayerMask is an int mask");
        var layered = new ObjectData { Id = ObjectId.New(), Name = "Wet" };
        layered.Layer = 4;
        var layerScene = new SceneData { Name = "layers" };
        layerScene.Insert(layered, -1);
        var layerJson = SceneFormat.Write(layerScene);
        Expect.That(layerJson.Contains("\"layer\": 4") && SceneFormat.Read(layerJson, "layers").Objects.First().Layer == 4, "saved as \"layer\": 4 and read back");
        var layerRuntime = new Runtime();
        var liveLayers = layerRuntime.Load(layerScene, "layers");
        Expect.That(liveLayers.Find("Wet").layer == 4 && liveLayers.IsValid(), "the live object is on its layer; the scene is valid");
        liveLayers.Destroy((object)new Material(Shader.Find("Lit")));   // Unity's Destroy of a material: nothing to do

        // matrices: TRS and MultiplyPoint3x4 agree with a transform; a product applies its right operand first once
        // the converter has swapped it (System.Numerics' b * a is Unity's a * b)
        var trsObj = liveLayers.Spawn("TRS");
        trsObj.transform.localPosition = new Vector3(1, 2, 3);
        trsObj.transform.localRotation = Quaternion.Euler(10, 70, -20);
        trsObj.transform.localScale = new Vector3(2, 1, 0.5f);
        var trs = Matrix4x4.TRS(new Vector3(1, 2, 3), Quaternion.Euler(10, 70, -20), new Vector3(2, 1, 0.5f));
        var probe = new Vector3(0.3f, -1, 2);
        Expect.That(Near(trs.MultiplyPoint3x4(probe), trsObj.transform.TransformPoint(probe)) && Near(Matrix4x4.Inverse(trs).MultiplyPoint3x4(trs.MultiplyPoint3x4(probe)), probe),
            "TRS and MultiplyPoint3x4 match the transform; Inverse undoes it");
        Expect.That(Near((Matrix4x4.Rotate(Quaternion.Euler(0, 90, 0)) * Matrix4x4.Translate(new Vector3(1, 0, 0))).MultiplyPoint3x4(Vector3.Zero), new Vector3(1, 0, 0)),
            "rotate then translate (Unity's Translate * Rotate)");
        var proj = Matrix4x4.Perspective(90, 1, 1, 10).MultiplyPoint(new Vector3(0, 0, -1));
        Expect.That(MathF.Abs(proj.Z + 1) < 1e-4f && Near(Matrix4x4.Perspective(90, 1, 1, 10).MultiplyPoint(new Vector3(10, 0, -10)), new Vector3(1, 0, 1)),
            $"Perspective: near plane at depth -1, far corner at (1, 0, 1): {proj}");
        // Vector3.Slerp turns directions and blends lengths
        var halfway = Vector3.Slerp(new Vector3(2, 0, 0), new Vector3(0, 0, 4), 0.5f);
        Expect.That(Near(halfway, new Vector3(3 * MathF.Sqrt(0.5f), 0, 3 * MathF.Sqrt(0.5f))) && Near(Vector3.Slerp(Vector3.UnitX, -Vector3.UnitX, 0.5f).Length() * Vector3.One, Vector3.One),
            $"Slerp: halfway at 45° with length 3 ({halfway}); opposite directions turn too");
        // AnimationCurve: through its keys, smooth between, held outside; Gradient blends colour and alpha keys apart
        var curve = new AnimationCurve(new Keyframe(0, 0), new Keyframe(1, 1));
        Expect.That(curve.Evaluate(0.5f) == 0.5f && MathF.Abs(curve.Evaluate(0.25f) - 0.15625f) < 1e-5f && curve.Evaluate(-1) == 0 && curve.Evaluate(2) == 1, "flat keys: smoothstep, held outside");
        Expect.That(MathF.Abs(AnimationCurve.Linear(0, 0, 2, 4).Evaluate(0.5f) - 1) < 1e-5f && curve.AddKey(0.5f, 2) == 1 && curve.length == 3 && curve.keys[1].value == 2, "Linear; AddKey in order");
        var gradient = new Gradient();
        gradient.SetKeys(new[] { new GradientColorKey(Color.red, 0), new GradientColorKey(Color.blue, 1) }, new[] { new GradientAlphaKey(1, 0), new GradientAlphaKey(0, 0.5f) });
        var midColor = gradient.Evaluate(0.25f);
        Expect.That(MathF.Abs(midColor.r - 0.75f) < 1e-5f && MathF.Abs(midColor.b - 0.25f) < 1e-5f && MathF.Abs(midColor.a - 0.5f) < 1e-5f && gradient.Evaluate(0.9f).a == 0, $"Gradient: {midColor}");
        // ScriptableObject: CreateInstance wakes it, Destroy ends it; Destroy with a delay waits for game time
        var data = ScriptableObject.CreateInstance<DataProbe>();
        Behaviour.Destroy(data);
        Expect.Equal("Awake OnEnable OnDisable OnDestroy", string.Join(" ", data.calls), "ScriptableObject's messages");
        Expect.That(Resources.Load<DataProbe>("Tuning/None") == null, "Resources.Load without a loader finds nothing");
        var doomed = liveLayers.Spawn("Doomed");
        Behaviour.Destroy(doomed, 0.1f);
        layerRuntime.Step(2);
        bool stillThere = liveLayers.Find("Doomed") != null;
        layerRuntime.Step(10);
        Expect.That(stillThere && liveLayers.Find("Doomed") == null, "Destroy(object, 0.1) waits for 0.1 s of game time");

        // PlayerPrefs: kept in memory, written by Save, read back after a reload
        PlayerPrefs.path = Path.Combine(Paths.Scratch("prefs"), "prefs.json");
        if (File.Exists(PlayerPrefs.path)) File.Delete(PlayerPrefs.path);
        PlayerPrefs.Reload();
        PlayerPrefs.SetInt("level", 3); PlayerPrefs.SetFloat("volume", 0.5f); PlayerPrefs.SetString("name", "Bard");
        PlayerPrefs.Save();
        PlayerPrefs.Reload();
        Expect.That(PlayerPrefs.GetInt("level") == 3 && PlayerPrefs.GetFloat("volume") == 0.5f && PlayerPrefs.GetString("name") == "Bard", "PlayerPrefs round trip");
        Expect.That(PlayerPrefs.GetInt("volume", 7) == 7 && !PlayerPrefs.HasKey("missing") && PlayerPrefs.GetString("missing", "x") == "x", "wrong type or missing key gives the default");
        PlayerPrefs.DeleteKey("level");
        Expect.That(!PlayerPrefs.HasKey("level"), "DeleteKey");
        PlayerPrefs.path = null;
        PlayerPrefs.Reload();
        Note.Add("Mathf, Unity's vector and quaternion statics, Transform's point helpers and GetComponentIn* keep Unity's names and meanings");
    }

    [Check("unity-yaml", Order = 44)]
    static void Yaml()
    {
        const string text = """
            %YAML 1.1
            %TAG !u! tag:unity3d.com,2011:
            --- !u!1 &100
            GameObject:
              m_Name: Lamp post
              m_Component:
              - component: {fileID: 101}
              - component: {fileID: 102}
              m_IsActive: 1
            --- !u!4 &101 stripped
            Transform:
              m_CorrespondingSourceObject: {fileID: 7, guid: abc, type: 3}
              m_LocalRotation: {x: 0, y: 0.70710677, z: 0, w: 0.70710677}
            --- !u!114 &102
            MonoBehaviour:
              m_Script: {fileID: 11500000, guid: 0123, type: 3}
              title: 'It''s a long title that Unity wrapped
                onto a second line'
              quoted: "tab\there"
              plain: a plain value
                that continues
              empty:
              list:
              - 1
              - 2
              nested:
              - name: first
                values: [1, 2, 3]
              - name: second
                values: []
              colour: {r: 1, g: 0.5, b: 0, a: 1}
            """;
        var objects = UnityYaml.Read(text, "test");
        Expect.Equal(3, objects.Count, "objects");
        Expect.Equal("GameObject", objects[0].Type, "type");
        Expect.Equal(100L, objects[0].FileId, "file ID");
        Expect.Equal("Lamp post", objects[0].Body["m_Name"].Text, "name");
        Expect.Equal(2, objects[0].Body["m_Component"].Count, "components listed");
        Expect.Equal(102L, objects[0].Body["m_Component"][1]["component"]["fileID"].Long(), "a flow mapping in a sequence item");
        Expect.That(objects[1].Stripped, "stripped");
        Expect.Equal("abc", objects[1].Body["m_CorrespondingSourceObject"]["guid"].Text, "flow mapping");
        var mb = objects[2].Body;
        Expect.Equal("It's a long title that Unity wrapped onto a second line", mb["title"].Text, "single-quoted over two lines");
        Expect.Equal("tab\there", mb["quoted"].Text, "double-quoted escapes");
        Expect.Equal("a plain value that continues", mb["plain"].Text, "plain scalar continued");
        Expect.Equal("", mb["empty"].Text, "empty value");
        Expect.Equal(2, mb["list"].Count, "block sequence at the key's indent");
        Expect.Equal("second", mb["nested"][1]["name"].Text, "mappings in a sequence");
        Expect.Equal(3, mb["nested"][0]["values"].Count, "flow sequence");
        Expect.Equal(0, mb["nested"][1]["values"].Count, "empty flow sequence");
        Expect.Equal(0.5f, mb["colour"]["g"].Float(), "number");

        // prefab overrides' property paths
        var body = objects[2].Body;
        Expect.That(Assembled.SetPath(body, "colour.r", new YScalar("0.25")), "set a struct member");
        Expect.Equal(0.25f, body["colour"]["r"].Float(), "struct member set");
        Expect.That(Assembled.SetPath(body, "list.Array.size", new YScalar("3")), "resize a list");
        Expect.That(Assembled.SetPath(body, "list.Array.data[2]", new YScalar("9")), "set a list item");
        Expect.Equal(9, body["list"][2].Int(), "list item set");
        Expect.That(Assembled.SetPath(body, "nested.Array.data[0].name", new YScalar("changed")), "set inside a list item");
        Expect.Equal("changed", body["nested"][0]["name"].Text, "list item member set");
    }

    // ---- a made-up Unity project ----

    internal static void Write(string root, string rel, string text, string guid)
    {
        string path = Path.Combine(root, rel);
        Directory.CreateDirectory(Path.GetDirectoryName(path));
        File.WriteAllText(path, text);
        File.WriteAllText(path + ".meta", $"fileFormatVersion: 2\nguid: {guid}\n");
    }

    internal const string Header = "%YAML 1.1\n%TAG !u! tag:unity3d.com,2011:\n";

    /// <summary>A pyramid as a Unity mesh asset: 4 sides in one sub-mesh, the base in a second; float positions,
    /// normals, colours and UVs in one stream, 16-bit indices, all as hex.</summary>
    static string PyramidMesh()
    {
        var verts = new List<(Vector3 p, Vector3 n, Vector4 c, Vector2 uv)>();
        var idx = new List<ushort>();
        var apex = new Vector3(0, 1, 0);
        Vector3[] b = { new(-0.5f, 0, -0.5f), new(0.5f, 0, -0.5f), new(0.5f, 0, 0.5f), new(-0.5f, 0, 0.5f) };
        for (int i = 0; i < 4; i++)
        {
            var a = b[i]; var c = b[(i + 1) % 4];
            // clockwise seen from outside (Unity): apex, then the base corners going round
            var n = Vector3.Normalize(Vector3.Cross(c - apex, a - apex));
            if (Vector3.Dot(n, (a + c) * 0.5f) < 0) n = -n;
            int at = verts.Count;
            var red = new Vector4(1, 0.2f, 0.2f, 1);
            verts.Add((apex, n, red, new(0.5f, 1))); verts.Add((c, n, red, new(1, 0))); verts.Add((a, n, red, new(0, 0)));
            var cross = Vector3.Cross(verts[at + 1].p - verts[at].p, verts[at + 2].p - verts[at].p);
            if (Vector3.Dot(cross, n) > 0) idx.AddRange(new[] { (ushort)at, (ushort)(at + 1), (ushort)(at + 2) });
            else idx.AddRange(new[] { (ushort)at, (ushort)(at + 2), (ushort)(at + 1) });
        }
        int baseAt = verts.Count;
        foreach (var p in b) verts.Add((p, -Vector3.UnitY, Vector4.One, default));
        int sideCount = idx.Count;
        idx.AddRange(new[] { (ushort)baseAt, (ushort)(baseAt + 1), (ushort)(baseAt + 2), (ushort)baseAt, (ushort)(baseAt + 2), (ushort)(baseAt + 3) });

        var vb = new MemoryStream(); var w = new BinaryWriter(vb);
        for (int i = 0; i < verts.Count; i++)
        {
            var v = verts[i];
            w.Write(v.p.X); w.Write(v.p.Y); w.Write(v.p.Z); w.Write(v.n.X); w.Write(v.n.Y); w.Write(v.n.Z);
            w.Write(v.c.X); w.Write(v.c.Y); w.Write(v.c.Z); w.Write(v.c.W); w.Write(v.uv.X); w.Write(v.uv.Y);
            w.Write((float)i); w.Write(0.5f); w.Write(-1f); w.Write(2f);   // UV channel 1: four numbers (as Bards' cards keep a centre)
        }
        var ib = new MemoryStream(); var iw = new BinaryWriter(ib);
        foreach (var i in idx) iw.Write(i);
        string Hex(MemoryStream s) => System.Convert.ToHexString(s.ToArray()).ToLowerInvariant();
        // channels: position, normal, tangent (none), colour, uv0, uv1 (four numbers), then 8 unused
        var ch = new StringBuilder();
        void Ch(int offset, int dim) => ch.Append($"    - stream: 0\n      offset: {offset}\n      format: 0\n      dimension: {dim}\n");
        Ch(0, 3); Ch(12, 3); Ch(0, 0); Ch(24, 4); Ch(40, 2); Ch(48, 4);
        for (int i = 0; i < 8; i++) Ch(0, 0);
        return Header + $"""
            --- !u!43 &4300000
            Mesh:
              m_Name: Pyramid
              serializedVersion: 12
              m_SubMeshes:
              - serializedVersion: 2
                firstByte: 0
                indexCount: {sideCount}
                topology: 0
                baseVertex: 0
              - serializedVersion: 2
                firstByte: {sideCount * 2}
                indexCount: 6
                topology: 0
                baseVertex: 0
              m_MeshCompression: 0
              m_IndexFormat: 0
              m_IndexBuffer: {Hex(ib)}
              m_VertexData:
                serializedVersion: 3
                m_VertexCount: {verts.Count}
                m_Channels:
            {ch.ToString().TrimEnd('\n')}
                m_DataSize: {vb.Length}
                _typelessdata: {Hex(vb)}

            """;
    }

    static string Material(string name, string color) => Header + $"""
        --- !u!21 &2100000
        Material:
          m_Name: {name}
          m_ValidKeywords: []
          m_SavedProperties:
            serializedVersion: 3
            m_TexEnvs:
            - _BaseMap:
                m_Texture: {"{fileID: 0}"}
            m_Floats:
            - _Smoothness: 0.3
            m_Colors:
            - _BaseColor: {color}

        """;

    /// <summary>A scene: a sun, a camera, a grey built-in plane, a blue built-in cube with a box collider, a script with
    /// fields, the pyramid mesh asset, and two instances of a lamp prefab (one moved and recoloured by overrides).</summary>
    internal static string MakeProject(string root)
    {
        Write(root, "Assets/Meshes/Pyramid.asset", PyramidMesh(), "aaaa0000000000000000000000000001");
        Write(root, "Assets/Materials/Grey.mat", Material("Grey", "{r: 0.6, g: 0.6, b: 0.6, a: 1}"), "aaaa0000000000000000000000000002");
        Write(root, "Assets/Materials/Blue.mat", Material("Blue", "{r: 0.2, g: 0.4, b: 0.9, a: 1}"), "aaaa0000000000000000000000000003");
        Write(root, "Assets/Materials/Gold.mat", Material("Gold", "{r: 0.9, g: 0.7, b: 0.2, a: 1}"), "aaaa0000000000000000000000000004");
        Write(root, "Assets/Materials/Red.mat", Material("Red", "{r: 0.9, g: 0.15, b: 0.1, a: 1}"), "aaaa0000000000000000000000000007");
        // an Input System asset (one action, with the id whose reference file ID Unity's importer was seen to give)
        Write(root, "Assets/Controls.inputactions", """
            { "name": "Controls", "maps": [ { "name": "Player", "id": "0cb06583-14d6-4e1a-9d19-8ea9795e480d",
              "actions": [ { "name": "Move", "type": "Value", "id": "b676bf21-aa34-449f-a3eb-952dfbd0e0b9", "expectedControlType": "Vector2" } ],
              "bindings": [ { "name": "", "path": "<Gamepad>/leftStick", "action": "Move", "isComposite": false, "isPartOfComposite": false } ] } ] }
            """, "aaaa0000000000000000000000000020");
        // a plugin library the script uses, as a Unity game keeps one under Assets/Plugins
        var turns = Microsoft.CodeAnalysis.CSharp.CSharpCompilation.Create("Turns",
            [Microsoft.CodeAnalysis.CSharp.CSharpSyntaxTree.ParseText("namespace Yard { public static class Turns { public static float AtMost(float a, float b) => a < b ? a : b; } }")],
            ScriptRewriter.References(), new Microsoft.CodeAnalysis.CSharp.CSharpCompilationOptions(Microsoft.CodeAnalysis.OutputKind.DynamicallyLinkedLibrary));
        Directory.CreateDirectory(Path.Combine(root, "Assets/Plugins"));
        using (var dll = File.Create(Path.Combine(root, "Assets/Plugins/Turns.dll")))
            if (!turns.Emit(dll).Success) throw new CheckFailed("the made-up plugin doesn't compile");
        Write(root, "Assets/Scripts/Spinner.cs", """
            using System.Collections.Generic;
            using UnityEngine;
            using UnityEngine.InputSystem;
            using UnityEngine.Serialization;

            public class Spinner : MonoBehaviour
            {
                [Range(0, 360)] public float speed;
                [FormerlySerializedAs("rate")] public float wobble;
                public Vector3 axis = Vector3.up;
                public Color tint;
                public GameObject target;
                public List<string> tags;
                public InputActionReference move;
                public Mesh shape;
                [SerializeField] float turned;

                void Update()
                {
                    float step = Yard.Turns.AtMost(speed * Time.deltaTime, 360f);   // from a plugin library
                    transform.Rotate(axis.normalized * step);
                    turned += step;
                }
            }
            """, "aaaa0000000000000000000000000005");
        const string mat = "guid: aaaa00000000000000000000000000";
        Write(root, "Assets/Lamp.prefab", Header + $$"""
            --- !u!1 &10
            GameObject:
              m_Name: Lamp
              m_Component:
              - component: {fileID: 11}
              - component: {fileID: 12}
              - component: {fileID: 13}
              m_IsActive: 1
            --- !u!4 &11
            Transform:
              m_GameObject: {fileID: 10}
              m_LocalRotation: {x: 0, y: 0, z: 0, w: 1}
              m_LocalPosition: {x: 0, y: 0, z: 0}
              m_LocalScale: {x: 0.3, y: 1.5, z: 0.3}
              m_Children: []
              m_Father: {fileID: 0}
            --- !u!33 &12
            MeshFilter:
              m_GameObject: {fileID: 10}
              m_Mesh: {fileID: 10206, guid: 0000000000000000e000000000000000, type: 0}
            --- !u!23 &13
            MeshRenderer:
              m_GameObject: {fileID: 10}
              m_Enabled: 1
              m_CastShadows: 1
              m_Materials:
              - {fileID: 2100000, {{mat}}04, type: 2}

            """, "aaaa0000000000000000000000000006");

        static string Go(long id, string name, params long[] comps) => $"--- !u!1 &{id}\nGameObject:\n  m_Name: {name}\n  m_Component:\n"
            + string.Concat(comps.Select(c => $"  - component: {{fileID: {c}}}\n")) + "  m_IsActive: 1\n";
        static string Tr(long id, long go, string pos, string rot = "{x: 0, y: 0, z: 0, w: 1}", string scale = "{x: 1, y: 1, z: 1}", long father = 0)
            => $"--- !u!4 &{id}\nTransform:\n  m_GameObject: {{fileID: {go}}}\n  m_LocalRotation: {rot}\n  m_LocalPosition: {pos}\n  m_LocalScale: {scale}\n  m_Children: []\n  m_Father: {{fileID: {father}}}\n";
        static string Mesh(long filter, long renderer, long go, string mesh, string material) =>
            $"--- !u!33 &{filter}\nMeshFilter:\n  m_GameObject: {{fileID: {go}}}\n  m_Mesh: {mesh}\n"
            + $"--- !u!23 &{renderer}\nMeshRenderer:\n  m_GameObject: {{fileID: {go}}}\n  m_Enabled: 1\n  m_CastShadows: 1\n  m_Materials:\n  - {{fileID: 2100000, {mat}{material}, type: 2}}\n";
        const string builtIn = "guid: 0000000000000000e000000000000000, type: 0}";

        var sb = new StringBuilder(Header);
        sb.Append("--- !u!104 &2\nRenderSettings:\n  m_Fog: 1\n  m_FogColor: {r: 0.7, g: 0.8, b: 0.9, a: 1}\n  m_FogMode: 1\n  m_LinearFogStart: 5\n  m_LinearFogEnd: 60\n  m_FogDensity: 0.01\n");
        // a sun pitched down 50°, turned -30°
        sb.Append(Go(100, "Sun", 101, 102)).Append(Tr(101, 100, "{x: 0, y: 3, z: 0}", "{x: 0.4082179, y: -0.2345697, z: 0.1093816, w: 0.8754261}"));
        sb.Append("--- !u!108 &102\nLight:\n  m_GameObject: {fileID: 100}\n  m_Enabled: 1\n  m_Type: 1\n  m_Color: {r: 1, g: 0.95, b: 0.85, a: 1}\n  m_Intensity: 1.2\n  m_Range: 10\n  m_SpotAngle: 30\n  m_Shadows:\n    m_Type: 2\n    m_Strength: 0.8\n");
        // the camera 8 up and 10 back, pitched down 30°
        sb.Append(Go(200, "Main Camera", 201, 202)).Append(Tr(201, 200, "{x: 0, y: 6, z: -9}", "{x: 0.25881904, y: 0, z: 0, w: 0.9659258}"));
        sb.Append("--- !u!20 &202\nCamera:\n  m_GameObject: {fileID: 200}\n  m_Enabled: 1\n  m_BackGroundColor: {r: 0.55, g: 0.7, b: 0.9, a: 1}\n  near clip plane: 0.3\n  far clip plane: 500\n  field of view: 55\n  m_Depth: -1\n");
        sb.Append(Go(300, "Ground", 301, 302, 303, 304)).Append(Tr(301, 300, "{x: 0, y: 0, z: 0}", scale: "{x: 2, y: 1, z: 2}"));
        sb.Append(Mesh(302, 303, 300, "{fileID: 10209, " + builtIn, "02"));
        sb.Append("--- !u!65 &304\nBoxCollider:\n  m_GameObject: {fileID: 300}\n  m_IsTrigger: 0\n  m_Enabled: 1\n  m_Size: {x: 10, y: 0.1, z: 10}\n  m_Center: {x: 0, y: -0.05, z: 0}\n");
        sb.Append(Go(400, "Crate", 401, 402, 403, 404, 405)).Append(Tr(401, 400, "{x: -2.5, y: 0.5, z: 0}", "{x: 0, y: 0.38268343, z: 0, w: 0.9238795}"));
        sb.Append(Mesh(402, 403, 400, "{fileID: 10202, " + builtIn, "03"));
        sb.Append("--- !u!65 &404\nBoxCollider:\n  m_GameObject: {fileID: 400}\n  m_IsTrigger: 0\n  m_Enabled: 1\n  m_Size: {x: 1, y: 1, z: 1}\n  m_Center: {x: 0, y: 0, z: 0}\n");
        sb.Append($"--- !u!114 &405\nMonoBehaviour:\n  m_GameObject: {{fileID: 400}}\n  m_Enabled: 1\n  m_Script: {{fileID: 11500000, {mat}05, type: 3}}\n  m_Name: \n  speed: 45\n  axis: {{x: 0, y: 1, z: 0}}\n  tint: {{r: 1, g: 0, b: 0, a: 1}}\n  target: {{fileID: 500}}\n  tags:\n  - one\n  - two\n  move: {{fileID: 6527754025528827111, guid: aaaa0000000000000000000000000020, type: 3}}\n  shape: {{fileID: 4300000, guid: aaaa0000000000000000000000000001, type: 2}}\n  rate: 3\n  oldSpeed: 9\n");
        sb.Append(Go(500, "Pyramid", 501, 502, 503, 504)).Append(Tr(501, 500, "{x: 2.5, y: 0, z: 0}", scale: "{x: 2, y: 2, z: 2}"));
        sb.Append(Mesh(502, 503, 500, "{fileID: 4300000, guid: aaaa0000000000000000000000000001, type: 2}", "07"));
        sb.Append("--- !u!64 &504\nMeshCollider:\n  m_GameObject: {fileID: 500}\n  m_IsTrigger: 0\n  m_Enabled: 1\n  m_Convex: 1\n  m_Mesh: {fileID: 4300000, guid: aaaa0000000000000000000000000001, type: 2}\n");
        // a cart's body: Unity 6's damping names, frozen turning, interpolation, a continuous sweep
        sb.Append(Go(900, "Cart", 901, 902)).Append(Tr(901, 900, "{x: 0, y: 0.5, z: -3}"));
        sb.Append("--- !u!54 &902\nRigidbody:\n  m_GameObject: {fileID: 900}\n  serializedVersion: 4\n  m_Mass: 3\n  m_LinearDamping: 0.5\n  m_AngularDamping: 0.2\n"
            + "  m_UseGravity: 1\n  m_IsKinematic: 0\n  m_Interpolate: 1\n  m_Constraints: 112\n  m_CollisionDetection: 2\n");
        sb.Append(Go(600, "Hidden", 601, 602, 603).Replace("m_IsActive: 1", "m_IsActive: 0\n  m_Layer: 4"));
        sb.Append(Tr(601, 600, "{x: 0, y: 2, z: 3}"));
        sb.Append(Mesh(602, 603, 600, "{fileID: 10207, " + builtIn, "04"));
        // two lamps: one as the prefab has it, one moved and turned red by overrides
        foreach (var (inst, x, red) in new[] { (700L, "-1", false), (800L, "1", true) })
        {
            sb.Append($"--- !u!1001 &{inst}\nPrefabInstance:\n  m_Modification:\n    m_TransformParent: {{fileID: 0}}\n    m_Modifications:\n");
            sb.Append($"    - target: {{fileID: 11, guid: aaaa0000000000000000000000000006, type: 3}}\n      propertyPath: m_LocalPosition.x\n      value: {x}\n      objectReference: {{fileID: 0}}\n");
            sb.Append($"    - target: {{fileID: 11, guid: aaaa0000000000000000000000000006, type: 3}}\n      propertyPath: m_LocalPosition.z\n      value: 2.5\n      objectReference: {{fileID: 0}}\n");
            sb.Append($"    - target: {{fileID: 11, guid: aaaa0000000000000000000000000006, type: 3}}\n      propertyPath: m_LocalPosition.y\n      value: 0.75\n      objectReference: {{fileID: 0}}\n");
            if (red) sb.Append($"    - target: {{fileID: 13, guid: aaaa0000000000000000000000000006, type: 3}}\n      propertyPath: m_Materials.Array.data[0]\n      value: \n      objectReference: {{fileID: 2100000, {mat}07, type: 2}}\n");
            sb.Append("    m_RemovedComponents: []\n  m_SourcePrefab: {fileID: 100100000, guid: aaaa0000000000000000000000000006, type: 3}\n");
        }
        Write(root, "Assets/Scenes/Yard.unity", sb.ToString(), "aaaa0000000000000000000000000010");
        Directory.CreateDirectory(Path.Combine(root, "ProjectSettings"));
        File.WriteAllText(Path.Combine(root, "ProjectSettings/EditorBuildSettings.asset"), Header + "--- !u!1045 &1\nEditorBuildSettings:\n  m_Scenes:\n  - enabled: 1\n    path: Assets/Scenes/Yard.unity\n    guid: aaaa0000000000000000000000000010\n");
        return "Assets/Scenes/Yard.unity";
    }

    static Runtime Load(string folder, string scenePath, out LiveScene scene, System.Reflection.Assembly scripts = null)
    {
        var r = new Runtime { Deterministic = true, ReadFile = p => File.Exists(Path.Combine(folder, p)) ? File.ReadAllBytes(Path.Combine(folder, p)) : null };
        if (scripts != null) r.Types.Register(scripts);
        RenderModule.Register(r.Types);
        Kettle.Physics.PhysicsModule.Register(r, simulate: false);
        Kettle.Terrain.TerrainModule.Register(r, folder);
        scene = r.Load(SceneFormat.Load(Path.Combine(folder, scenePath)), Path.GetFileNameWithoutExtension(scenePath));
        return r;
    }

    // A MonoBehaviour around a rule's "before" statements; the fields give the snippets something to work on.
    const string Probe = "using UnityEngine;\npublic class Probe : MonoBehaviour\n{\n    public Vector3 v; public Vector2 v2; public Quaternion q; public float f; public Transform other; public Matrix4x4 m; public Vector4 v4;\n    void Check()\n    {\n%BODY%\n    }\n}\n";

    [Check("unity-rewrite", Order = 45)]
    static void UnityRewrite()
    {
        // every rule is data with its own before → after, rewritten as Bards' scripts are and compiled against Kettle
        var rules = RewriteRule.Load();
        var failures = new List<string>();
        foreach (var rule in rules)
        {
            bool whole = rule.Before.Contains("class ") || rule.Before.StartsWith("using ");
            string source = whole ? rule.Before : Probe.Replace("%BODY%", rule.Before);
            var rewriter = new ScriptRewriter(rules);
            var output = rewriter.Rewrite(new Dictionary<string, string> { ["probe.cs"] = source }, out var errors)["probe.cs"];
            string got = whole ? output : Body(output);
            if (Squash(got) != Squash(rule.After)) failures.Add($"{rule.Id}: got `{Squash(got)}`, want `{Squash(rule.After)}`");
            else if (errors.Count > 0) failures.Add($"{rule.Id}: `{Squash(got)}` doesn't compile: {errors[0]}");
            else if (!rewriter.Applied.ContainsKey(rule.Id)) failures.Add($"{rule.Id}: matched without the rule being used");
        }
        Expect.That(failures.Count == 0, $"{failures.Count} of {rules.Count} rules: " + string.Join("; ", failures.Take(6)));

        // a game's own names win: a Bards-style struct with lowercase x keeps it
        var own = new ScriptRewriter(rules).Rewrite(new Dictionary<string, string>
        {
            ["own.cs"] = "using UnityEngine;\npublic struct Cell { public int x, y; }\npublic class Grid : MonoBehaviour\n{\n    public Cell c;\n    int Sum() => c.x + c.y;\n    public void zero() { }\n    void Use() { zero(); }\n}\n",
        }, out var ownErrors)["own.cs"];
        Expect.That(own.Contains("c.x + c.y") && own.Contains("zero();") && ownErrors.Count == 0, "the game's own names are left alone: " + Squash(own));
        // Unity's a * b applies b first: products swap once, nested ones too; ScriptableObject's messages become overrides
        var mats = new ScriptRewriter(rules).Rewrite(new Dictionary<string, string>
        {
            ["m.cs"] = "using UnityEngine;\npublic class Mats : MonoBehaviour\n{\n    public Matrix4x4 a, b, c;\n    Matrix4x4 All() => a * b.inverse * c;\n}\n"
                     + "public class Data : ScriptableObject\n{\n    void OnEnable() { }\n    void Use() { Destroy(this); }\n}\n",
        }, out var matErrors)["m.cs"];
        Expect.That(mats.Contains("c * (Matrix4x4.Inverse(b) * a)") && mats.Contains("protected override void OnEnable()") && matErrors.Count == 0,
            "matrix products swap once; ScriptableObject messages override: " + Squash(mats) + (matErrors.Count > 0 ? " " + matErrors[0] : ""));
        // private nested saved types become internal (a built game's keep file must name them); others stay as they are
        var nested = new ScriptRewriter(rules).Rewrite(new Dictionary<string, string>
        {
            ["n.cs"] = "using System;\nusing System.Collections.Generic;\nusing UnityEngine;\npublic class Book : MonoBehaviour\n{\n    [Serializable]\n    class Page { public string text; }\n"
                     + "    [System.Serializable] private struct Mark { public int at; }\n    enum Kind { Plain, Gilded }\n    class Scratch { }\n    [Serializable] public class Shown { }\n"
                     + "    [SerializeField] List<Page> pages;\n    [SerializeField] Mark[] marks;\n    [SerializeField] Kind kind;\n}\n",
        }, out var nestedErrors)["n.cs"];
        Expect.That(nested.Contains("[Serializable]\n    internal class Page") && nested.Contains("[System.Serializable] internal struct Mark")
            && nested.Contains("    internal enum Kind") && nested.Contains("    class Scratch") && nested.Contains("public class Shown") && nestedErrors.Count == 0,
            "private nested saved types become internal: " + Squash(nested));
        Note.Add($"{rules.Count} rewrite rules, each rewriting its own before into its after and compiling against Kettle");
    }

    static string Body(string probe)
    {
        int start = probe.IndexOf("void Check()", StringComparison.Ordinal);
        int open = probe.IndexOf('{', start), close = probe.LastIndexOf('}', probe.LastIndexOf('}') - 1);
        return probe[(open + 1)..close];
    }

    static string Squash(string s) => System.Text.RegularExpressions.Regex.Replace(s, @"\s+", " ").Trim();

    [Check("unity-convert", Order = 46)]
    static void ConvertYard()
    {
        string root = Paths.Scratch("unity-project"), outDir = Paths.Scratch("unity-converted");
        MakeProject(root);
        var before = Directory.GetFiles(root, "*", SearchOption.AllDirectories).ToDictionary(f => f, File.ReadAllText);

        var project = new UnityProject(root);
        var scenes = project.BuildScenes();
        Expect.Equal(1, scenes.Count, "build scenes");
        var conv = new UnityConverter(project, outDir);
        var data = conv.ConvertScene(scenes[0], out var written);
        conv.WriteProject("Yard", new[] { written });
        Expect.That(File.Exists(Path.Combine(outDir, "kettle.project.json")) && File.Exists(Path.Combine(outDir, "convert-report.md")), "project and report written");

        // the Unity project is untouched
        foreach (var (f, text) in before) Expect.Equal(text, File.ReadAllText(f), $"{f} unchanged");
        Expect.Equal(before.Count, Directory.GetFiles(root, "*", SearchOption.AllDirectories).Length, "no files added to the Unity project");

        // converting again gives the same file (IDs come from Unity's)
        string first = File.ReadAllText(Path.Combine(outDir, written));
        new UnityConverter(new UnityProject(root), outDir).ConvertScene(scenes[0], out _);
        Expect.Equal(first, File.ReadAllText(Path.Combine(outDir, written)), "converting twice gives the same scene");

        var r = Load(outDir, written, out var scene);
        Entity Find(string name) => scene.roots.SelectMany(Walk).FirstOrDefault(e => e.name == name) ?? throw new CheckFailed($"no object \"{name}\"");
        static IEnumerable<Entity> Walk(Entity e) { yield return e; foreach (var c in e.children) foreach (var d in Walk(c)) yield return d; }

        var hidden = Find("Hidden");
        Expect.That(!hidden.activeSelf && !hidden.activeInHierarchy && hidden.GetComponent<Shape>() is { isActiveAndEnabled: false }, "switched-off objects kept switched off");
        Expect.Equal(4, hidden.layer, "its Unity layer (Water) is kept");
        var sun = Find("Sun").GetComponent<Light>();
        Expect.Equal(LightKind.Directional, sun.kind, "the sun");
        Expect.That(MathF.Abs(sun.intensity - 1.2f) < 1e-4f && MathF.Abs(sun.shadowStrength - 0.8f) < 1e-4f, "sun intensity and shadow strength");
        var sunAngles = Find("Sun").transform.localEulerAngles;
        Expect.That(MathF.Abs(sunAngles.X - 50) < 0.1f && MathF.Abs(sunAngles.Y + 30) < 0.1f, $"sun rotation from the quaternion: {sunAngles}");
        var cam = Find("Main Camera").GetComponent<Camera>();
        Expect.That(cam.fov == 55 && cam.far == 500, "camera");
        var crate = Find("Crate");
        Expect.Equal("cube", crate.GetComponent<Shape>().mesh, "built-in cube");
        Expect.Equal("#3366E6", crate.GetComponent<Shape>().color.ToString(), "cube colour from its material");
        Expect.That(crate.GetComponent<Kettle.Physics.BoxCollider>() != null, "a BoxCollider stays one");
        var spinner = crate.components.OfType<DataComponent>().FirstOrDefault(d => d.typeName == "Spinner") ?? throw new CheckFailed("the script kept as data");
        var fields = spinner.fields.ToDictionary(f => f.Key, f => f.Value);
        Expect.Equal(45.0, fields["speed"].AsNumber, "script number field");
        Expect.Equal(3.0, fields.GetValueOrDefault("wobble")?.AsNumber ?? -1, "a value saved under a [FormerlySerializedAs] name comes over under the field's name");
        Expect.That(!fields.ContainsKey("oldSpeed") && !fields.ContainsKey("rate"), "a saved value that's no field of the script any more is left out, as Unity ignores it");
        Expect.Equal(3, fields["axis"].Count, "script vector field");
        Expect.Equal("#FF0000", fields["tint"].AsString, "script colour field");
        Expect.Equal(Find("Pyramid").id, fields["target"].RefId, "script reference to another object");
        Expect.Equal(2, fields["tags"].Count, "script list field");
        Expect.Equal("Controls:Player/Move", fields["move"].AsString, "an InputActionReference by its action's file ID");
        Expect.That(File.Exists(Path.Combine(outDir, "input", "Controls.inputactions")), "the .inputactions asset copied into input/");
        Expect.Equal("Assets/Meshes/Pyramid.asset", fields["shape"].AsString, "a Mesh field names its mesh asset");
        Expect.That(ModelFormat.Is(File.ReadAllBytes(Path.Combine(outDir, "Assets/Meshes/Pyramid.asset"))), "the mesh asset a field names written as a .kmodel at its own path");
        var cart = Find("Cart").GetComponent<Kettle.Physics.Rigidbody>();
        Expect.That(cart is { mass: 3, drag: 0.5f, angularDrag: 0.2f, constraints: Kettle.Physics.RigidbodyConstraints.FreezeRotation, interpolation: Kettle.Physics.RigidbodyInterpolation.Interpolate, continuous: true, isKinematic: false },
            $"a Rigidbody's damping, frozen axes, interpolation and sweep kept ({cart?.drag}, {cart?.angularDrag}, {cart?.constraints}, {cart?.interpolation}, {cart?.continuous})");
        var ground = Find("Ground");
        Expect.Equal("plane", ground.children[0].GetComponent<Shape>().mesh, "plane under the object");
        Expect.Equal(new Vector3(10, 1, 10), ground.children[0].transform.localScale, "Unity's plane is 10 by 10");
        var pyramid = Find("Pyramid").GetComponent<Model>();
        Expect.That(pyramid != null && pyramid.model.EndsWith(".kmodel"), "mesh asset as a model");
        var model = ModelFormat.Read(File.ReadAllBytes(Path.Combine(outDir, pyramid.model)));
        Expect.Equal(16, model.Meshes[0].Vertices.Count, "pyramid vertices");
        Expect.Equal(18, model.Meshes[0].Indices.Count, "pyramid indices");
        Expect.Equal(2, model.Materials.Count, "a material per sub-mesh");
        var hull = Find("Pyramid").GetComponent<Kettle.Physics.MeshCollider>();
        Expect.That(hull != null && hull.convex && hull.mesh.EndsWith(".kcol"), "a MeshCollider kept, convex, with its mesh as a collision file");
        var kcol = Kettle.Physics.CollisionMesh.Read(File.ReadAllBytes(Path.Combine(outDir, hull.mesh)), hull.mesh);
        Expect.That(kcol.Positions.Length == 16 && kcol.Indices.Length == 18, $"the collision mesh is the pyramid's ({kcol.Positions.Length} vertices, {kcol.Indices.Length} indices)");
        // the colours and UV channel 1 kept per vertex too, as Unity has them (for shaders that read them: Bards' foliage)
        var extras = model.Meshes[0].Extras;
        Expect.That(model.Meshes[0].HasExtras && extras[0].Color == new Vector4(1, 0.2f, 0.2f, 1) && extras[15].Color == Vector4.One,
            "vertex colours kept per vertex");
        Expect.That(extras[5].Uv1 == new Vector4(5, 0.5f, -1, 2) && extras[5].Uv2 == Vector4.Zero, $"UV channel 1's four numbers kept, unflipped ({extras[5].Uv1})");
        // the sides' vertex colour (1, 0.2, 0.2) tints the red material
        Expect.That(model.Materials[0].BaseColor.Y < model.Materials[1].BaseColor.Y * 0.3f, "vertex colours tint their sub-mesh");
        var lamps = scene.roots.SelectMany(Walk).Where(e => e.name == "Lamp").ToList();
        Expect.Equal(2, lamps.Count, "two prefab instances");
        var saved = SceneFormat.Load(Path.Combine(outDir, written));
        var lampRoots = saved.Objects.Where(o => o.Name == "Lamp").ToList();
        Expect.That(lampRoots.Count == 2 && lampRoots.All(o => o.Extra.Any(kv => kv.Key == "prefab" && kv.Value.AsString == "prefabs/Lamp.prefab.json")),
            "each instance's root names its prefab (\"prefab\": prefabs/Lamp.prefab.json), so the editor picks it whole");
        Expect.That(saved.Objects.Count(o => o.Extra.Any(kv => kv.Key == "prefab")) == 2, "and nothing else carries it");
        Expect.Equal(new Vector3(-1, 0.75f, 2.5f), lamps[0].transform.localPosition, "first lamp moved by its overrides");
        Expect.Equal(new Vector3(0.3f, 1.5f, 0.3f), lamps[0].transform.localScale, "the prefab's own scale");
        Expect.Equal("#E6B233", lamps[0].GetComponent<Shape>().color.ToString(), "first lamp keeps the prefab's gold");
        Expect.Equal("#E6261A", lamps[1].GetComponent<Shape>().color.ToString(), "second lamp's material overridden to red");
        Expect.That(scene.roots.Any(e => e.GetComponent<Fog>() != null), "scene fog as a global volume");

        // the script inventory: Spinner derives from MonoBehaviour, which Kettle calls Behaviour
        var inv = ScriptInventory.Read(root);
        Expect.Equal(1, inv.Files, "scripts read");
        Expect.Equal(1, inv.BaseTypes.GetValueOrDefault("MonoBehaviour"), "MonoBehaviour seen as a base class");
        Expect.That(inv.ToMarkdown("Yard", ScriptInventory.GameAssemblies()).Contains("| `MonoBehaviour` | 1 | ✓ `Behaviour` |"), "its Kettle counterpart named");

        // the script rewritten for Kettle and compiled; the converted scene's data then runs as the real behaviour
        var rewriter = new ScriptRewriter();
        rewriter.RewriteProject(root, outDir, out var scriptErrors, out _);
        Expect.That(scriptErrors.Count == 0, "the rewritten Spinner compiles: " + string.Join("; ", scriptErrors.Take(3)));
        string rewritten = File.ReadAllText(Path.Combine(outDir, "scripts/Scripts/Spinner.cs"));
        Expect.That(rewritten.Contains("protected override void Update()") && rewritten.Contains("Vector3.NormalizeSafe(axis)") && rewritten.Contains("Vector3.UnitY"), "Spinner rewritten:\n" + rewritten);
        var game = ScriptRewriter.Build(ScriptRewriter.GameScripts(root), rewriter, "Yard.Scripts", out var buildErrors)
            ?? throw new CheckFailed("the yard's scripts don't build: " + string.Join("; ", buildErrors.Take(3)));
        Expect.That(File.Exists(Path.Combine(outDir, "plugins/Turns.dll")) && Kettle.Project.Load(Path.Combine(outDir, "kettle.project.json")).PluginFiles().Count == 1,
            "the plugin library copied into plugins/ and named by the project");
        var alc = new System.Runtime.Loader.AssemblyLoadContext("yard-scripts", isCollectible: true);
        alc.Resolving += (c, n) => File.Exists(Path.Combine(outDir, "plugins", n.Name + ".dll")) ? c.LoadFromStream(new MemoryStream(File.ReadAllBytes(Path.Combine(outDir, "plugins", n.Name + ".dll")))) : null;
        try
        {
            var asm = alc.LoadFromStream(new MemoryStream(game));
            var live = Load(outDir, written, out var running, asm);
            var spun = running.roots.SelectMany(Walk).First(e => e.name == "Crate");
            var startAngles = spun.transform.localEulerAngles;
            var behaviour = spun.components.FirstOrDefault(c => c.GetType().Name == "Spinner") ?? throw new CheckFailed("Spinner isn't a live behaviour");
            Expect.Equal(45.0, (double)(float)behaviour.GetType().GetField("speed")!.GetValue(behaviour)!, "its saved speed loads into the field");
            var shape = behaviour.GetType().GetField("shape")!.GetValue(behaviour) as Kettle.Render.Mesh ?? throw new CheckFailed("the Mesh field isn't loaded");
            Expect.That(shape.vertexCount == 16 && shape.subMeshCount == 2 && shape.GetTriangles(1).Length == 6, $"the Mesh field loads the pyramid ({shape.vertexCount} vertices, {shape.subMeshCount} sub-meshes)");
            Expect.That(shape.uv[0] == new Vector2(0.5f, 1) && shape.colors[0].g < 0.3f && shape.uv2[5] == new Vector2(5, 0.5f),
                $"with Unity's UVs (not flipped), colours and UV channel 1 ({shape.uv[0]}, {shape.uv2[5]})");
            for (int i = 0; i < 60; i++) live.Tick(1.0 / 60);
            float turned = MathF.Abs(Mathf.DeltaAngle(startAngles.Y, spun.transform.localEulerAngles.Y));
            Expect.That(MathF.Abs(turned - 45) < 2, $"the crate turned {turned:F1}° in a second at 45°/s");
        }
        finally { alc.Unload(); }

        using var rr = RenderChecks.NewRenderer(640, 360);
        rr.ContentRoot = outDir;
        var px = rr.RenderAndRead(scene);
        GpuDevice.WritePng(Paths.Of("docs/status/m13-yard.png"), px, 640, 360);
        Expect.Equal(6, rr.Draws, "drawn: ground, crate, 4 pyramid sides + base in 2 draws, 2 lamps (not the switched-off ball)");
        Find("Hidden").SetActive(true);
        rr.RenderAndRead(scene);
        Expect.Equal(7, rr.Draws, "the ball is drawn once switched on");
        Note.Add($"{data.Count} objects; report: {conv.Report.Converted.Values.Sum()} things brought over, {conv.Report.SkippedCount} left behind; its script rewritten, compiled and turning the crate");
    }

    /// <summary>Git for Windows checks text out with CRLF line ends (core.autocrlf), and Bards has no .gitattributes, so
    /// on the PC try-bards reads scenes, prefabs, metas and scripts with \r\n. The same project converted from LF and
    /// from CRLF must come out the same, but for the \r of files passed through.</summary>
    [Check("unity-convert-crlf", Order = 46)]
    static void ConvertCrlf()
    {
        string lf = Paths.Scratch("unity-crlf-lf"), crlf = Paths.Scratch("unity-crlf-crlf");
        MakeProject(lf);
        int turned = 0;
        foreach (var f in Directory.GetFiles(lf, "*", SearchOption.AllDirectories))
        {
            string to = Path.Combine(crlf, Path.GetRelativePath(lf, f));
            Directory.CreateDirectory(Path.GetDirectoryName(to)!);
            var bytes = File.ReadAllBytes(f);
            if (Array.IndexOf(bytes, (byte)0) >= 0 || Array.IndexOf(bytes, (byte)'\n') < 0) { File.WriteAllBytes(to, bytes); continue; }
            File.WriteAllText(to, File.ReadAllText(f).Replace("\r\n", "\n").Replace("\n", "\r\n"));
            turned++;
        }
        var outs = new[] { lf, crlf }.Select(root =>
        {
            string outDir = root + "-out";
            var project = new UnityProject(root);
            var conv = new UnityConverter(project, outDir);
            var written = project.BuildScenes().Select(s => { conv.ConvertScene(s, out var w); return w; }).ToList();
            conv.WriteProject("Yard", written, scripts: true);
            new ScriptRewriter().RewriteProject(root, outDir, out var left, out _, null);
            Expect.Equal(0, left.Count, $"{Path.GetFileName(root)}: the rewritten scripts compile");
            return (root, outDir, written.Count, skipped: conv.Report.SkippedCount);
        }).ToArray();
        Expect.That(outs[0].Count > 0 && outs[0].Count == outs[1].Count && outs[0].skipped == outs[1].skipped,
            $"the same scenes and things left behind ({outs[0].Count}/{outs[1].Count} scenes, {outs[0].skipped}/{outs[1].skipped} left)");
        var files = Directory.GetFiles(outs[0].outDir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(outs[0].outDir, f)).Order().ToList();
        Expect.Equal(string.Join(",", files),
            string.Join(",", Directory.GetFiles(outs[1].outDir, "*", SearchOption.AllDirectories).Select(f => Path.GetRelativePath(outs[1].outDir, f)).Order()), "the same files");
        foreach (var rel in files)
        {
            byte[] a = File.ReadAllBytes(Path.Combine(outs[0].outDir, rel)), b = File.ReadAllBytes(Path.Combine(outs[1].outDir, rel));
            if (a.AsSpan().SequenceEqual(b)) continue;
            string ta = Encoding.UTF8.GetString(a).Replace(outs[0].root, "ROOT"), tb = Encoding.UTF8.GetString(b).Replace("\r", "").Replace(outs[1].root, "ROOT");
            Expect.Equal(ta, tb, $"{rel} the same but for \\r");
        }
        Note.Add($"{turned} text files given CRLF; {files.Count} files out, the same but for the \\r of files passed through");
    }

    internal static string BardsRoot()
    {
        foreach (var c in new[] { Environment.GetEnvironmentVariable("KETTLE_BARDS"), Path.Combine(Paths.Engine, "..", "..", "bards"), @"C:\Projects\bards" })
            if (!string.IsNullOrEmpty(c) && Directory.Exists(Path.Combine(c, "Assets"))) return Path.GetFullPath(c);
        return null;
    }

    [Check("bards-convert", Order = 47, Slow = true)]
    static void Bards()
    {
        string bards = BardsRoot() ?? throw new SkipCheck("no Bards clone (KETTLE_BARDS, ../bards or C:\\Projects\\bards)");
        // converted beside the last good copy and swapped in whole once written, so a conversion that throws leaves the
        // last one (scripts and all) for the bards-* checks and the built player, not half a project
        string outDir = Path.Combine(Path.GetTempPath(), "kettle-checks", "bards-converted"), building = Paths.Scratch("bards-converted.next");
        string head = Git(bards, "status --porcelain");
        var sw = Stopwatch.StartNew();
        // Kettle-Games/core's packages, which Bards takes from git, from a clone beside Bards when Unity's package cache
        // isn't there (a machine that never opened Bards in Unity): the button prompts' glyph table and pictures
        string core = Path.GetFullPath(Path.Combine(bards, "..", "core"));
        bool coreBeside = Directory.Exists(Path.Combine(core, "com.kettle.inputicons"));
        var project = new UnityProject(bards, coreBeside ? [core] : null);
        var plan = PortPlan.Load(Paths.Game("KETTLE_BARDS_PORT", "bards-kettle")
            ?? throw new SkipCheck("no Bards port (KETTLE_BARDS_PORT, or Kettle-Games/bards-kettle beside the engine)"));
        Kettle.Render.ShaderMap.Load(plan.Dir);   // Bards' shader names, as its project's map gives them once installed
        var conv = new UnityConverter(project, building) { Port = plan };
        var written = new List<string>();
        foreach (var s in project.BuildScenes()) { conv.ConvertScene(s, out var w); written.Add(w); }
        conv.WriteProject("Bards", written, scripts: true);
        double convertMs = sw.Elapsed.TotalMilliseconds;
        if (Directory.Exists(outDir)) Directory.Delete(outDir, true);
        Directory.Move(building, outDir);
        Expect.Equal(head, Git(bards, "status --porcelain"), "Bards' working tree unchanged");
        Expect.That(written.Contains("scenes/Overworld.scene.json"), "Overworld converted");
        if (coreBeside || Directory.Exists(Path.Combine(bards, "Library", "PackageCache")))
            Expect.That(File.Exists(Path.Combine(outDir, "Assets/Resources/InputGlyphs.asset")), "the button prompts' glyph table (a core package's data asset) came over");
        // TextMesh Pro's default font: its .ttf (and licence) and the settings naming it, found by Resources
        var tmpSettings = Path.Combine(outDir, "Assets/TextMesh Pro/Resources/TMP Settings.asset");
        if (File.Exists(Path.Combine(bards, "Assets/TextMesh Pro/Resources/TMP Settings.asset")))
        {
            Expect.That(File.Exists(tmpSettings) && File.ReadAllText(tmpSettings).Contains("\"tmp-settings\"")
                && File.ReadAllText(Path.Combine(outDir, "resources.json")).Contains("\"TMP Settings\""), "TMP Settings came over as a resource");
            var tmpFont = JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, JsonDocument.Parse(File.ReadAllText(tmpSettings)).RootElement.GetProperty("defaultFontAsset").GetString()))).RootElement;
            Expect.That(tmpFont.GetProperty("kettle").GetString() == "tmp-font" && File.Exists(Path.Combine(outDir, tmpFont.GetProperty("source").GetString()))
                && tmpFont.GetProperty("boldSpacing").GetDouble() > 0, "TMP's default font: its face file and bold/italic settings");
        }
        Expect.Equal("scripts", Kettle.Project.Load(Path.Combine(outDir, "kettle.project.json")).Scripts, "the project compiles the rewritten scripts in");
        // fields as their declarations say: Unity's hex-packed int[] and a LayerMask with its serializedVersion
        var drums = JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, "Assets/Instruments/Drums.asset"))).RootElement.GetProperty("fields").GetProperty("wheelNotes");
        Expect.Equal("36,38,45,47,50,42,46,49", string.Join(",", drums.EnumerateArray().Select(e => e.GetInt32())), "Drums' wheel notes unpacked from Unity's hex");
        var mask = JsonDocument.Parse(File.ReadAllText(Path.Combine(outDir, "Assets/Tuning/Player/Player Camera.asset"))).RootElement.GetProperty("fields").GetProperty("collisionMask");
        Expect.Equal(-5, mask.GetInt32(), "the camera's collision mask as a number (every layer but 2)");
        // a .mat a script's field names, as a Kettle material document at its own path (Bards' foliage shader, drawn as
        // Kettle/Foliage through the port's shader map; its leaf colours)
        var willow = Path.Combine(outDir, "Assets/World/Generated/Materials/Willow Leaves.mat");
        Expect.That(File.Exists(willow) && Kettle.Render.MaterialFile.Is(File.ReadAllBytes(willow)), "Willow Leaves.mat written as a Kettle material");
        var leaves = Kettle.Render.MaterialFile.Read(File.ReadAllBytes(willow), "Willow Leaves");
        Expect.That(leaves.shader?.name == "Kettle/Foliage" && leaves.IsKeywordEnabled("_LEAVES") && leaves.GetColor("_LeafColor0").g > 0.6f && leaves.enableInstancing,
            $"its shader, keyword, leaf colour and GPU instancing kept ({leaves.shader?.name}; ScatterField skips a material without it)");
        var deadTree = Path.Combine(outDir, "Assets/World/Generated/Props/deadTree LOD0.asset");
        Expect.That(File.Exists(deadTree) && ModelFormat.Read(File.ReadAllBytes(deadTree)).Meshes[0].HasExtras,
            "ScatterField's LOD meshes written as .kmodels at their asset paths, with their vertex colours and UV channels (the foliage shader's cards)");
        Expect.That(conv.Report.Converted.GetValueOrDefault("model written") > 50, "meshes brought over as models");
        Expect.That(conv.Report.Converted.GetValueOrDefault("data asset") > 15 && File.Exists(Path.Combine(outDir, "resources.json")),
            "Bards' design assets (its Resources folder and those fields name) brought over");
        var resourceNames = System.Text.Json.JsonDocument.Parse(File.ReadAllBytes(Path.Combine(outDir, "resources.json"))).RootElement.GetProperty("names");
        foreach (var (res, shaderName) in new[] { ("InspirationGlow", "Bards/Inspiration Glow"), ("InspirationRing", "Bards/Inspiration Ring") })
            Expect.That(resourceNames.TryGetProperty(res, out var declared) && declared.GetString() == "shader:" + shaderName,
                $"Resources' {res}.shader named by the shader it declares, for Resources.Load<Shader>");
        // the player's cameras keep their layers: the Instrument Overlay draws only "Instrument UI" over the main view
        var player = SceneFormat.Load(Path.Combine(outDir, "prefabs/Prefabs/NetworkPlayer.prefab.json"));
        var overlayCam = player.Objects.First(x => x.Name == "Instrument Overlay").Components.First(c => c.Type == "Camera").Fields.ToDictionary(f => f.Key, f => f.Value);
        Expect.That(overlayCam["cullingMask"].AsNumber == 256 && overlayCam["clearFlags"].AsString == "Nothing",
            $"the Instrument Overlay camera draws layer 8 only and clears nothing ({overlayCam.GetValueOrDefault("cullingMask")}, {overlayCam.GetValueOrDefault("clearFlags")})");
        var flower = Path.Combine(outDir, "prefabs/Prefabs/Flower.prefab.json");
        Expect.That(File.Exists(flower) && SceneFormat.Load(flower).Count > 3, "the flower prefab a script field names, written as a Kettle prefab");
        // models drawn with Kettle's own shaders (Bards' through its map) name their materials (the ruins' masonry), others
        // keep baked colours
        var overworld = SceneFormat.Load(Path.Combine(outDir, "scenes/Overworld.scene.json"));
        var named = overworld.Objects.SelectMany(x => x.Components).Where(c => c.Type == "Model")
            .Select(c => c.Get("m_Materials")).Where(v => v != null).ToList();
        var ruinWall = named.SelectMany(v => v.Items).FirstOrDefault(v => v.Kind == ValueKind.String && v.AsString.EndsWith("/Landmark Ruin Wall.mat"));
        Expect.That(ruinWall != null && Kettle.Render.MaterialFile.Read(File.ReadAllBytes(Path.Combine(outDir, ruinWall.AsString)), "Ruin Wall").shader?.name == "Kettle/Flat Lit",
            $"the ruins' models name their Flat Lit masonry material ({named.Count} models name materials)");
        // only materials on shaders the renderer draws itself are named (URP materials stay baked into the model)
        var namedShaders = named.SelectMany(v => v.Items).Where(v => v.Kind == ValueKind.String).Select(v => v.AsString).Distinct()
            .Select(p => Kettle.Render.MaterialFile.Read(File.ReadAllBytes(Path.Combine(outDir, p)), p).shader?.name).Distinct().ToList();
        Expect.That(namedShaders.All(s => s is "Kettle/Flat Lit" or "Kettle/Foliage" or "Kettle/Water"), "only Kettle's own shaders are named: " + string.Join(", ", namedShaders));
        // Bards' water names its material: the rivers (models) and the lakes and ponds (built-in meshes)
        var lake = overworld.Objects.FirstOrDefault(x => x.Name == "Rest")?.Components.FirstOrDefault(c => c.Type == "Shape")?.Get("m_Materials");
        Expect.That(namedShaders.Contains("Kettle/Water") && lake?.Items.FirstOrDefault()?.AsString?.EndsWith("/Water Rest.mat") == true,
            "the rivers' and lakes' water name their water material (Kettle/Water)");

        var r = Load(outDir, "scenes/Overworld.scene.json", out var scene);
        // Bards puts its player and camera in at run time: look over the world from above its middle
        var terrain = scene.Entities.Select(e => e.GetComponent<Kettle.Terrain.Terrain>()).FirstOrDefault(t => t != null) ?? throw new CheckFailed("no terrain");
        // the town in the middle of the world, from 150 m to its south and 60 m above the ground
        var size = terrain.terrainData.Size;
        var paint = terrain.terrainData.Paint.FirstOrDefault();
        Expect.That(paint != null && paint.Diffuse?.EndsWith("/Ground.png") == true && File.Exists(Path.Combine(outDir, paint.Diffuse)) && paint.TileSize == new Vector2(2400, 2400),
            $"the terrain's layer brought over: its picture and tiling ({paint?.Diffuse}, {paint?.TileSize})");
        var mid = terrain.transform.position + new Vector3(size.X / 2, 0, size.Z / 2);
        mid.Y = terrain.transform.position.Y + terrain.SampleHeight(mid);
        var look = scene.Spawn("Look");
        var lookCam = look.AddComponent<Camera>();
        lookCam.fov = 55; lookCam.far = 2000; lookCam.depth = 100;
        look.transform.localPosition = mid + new Vector3(0, 60, -150);
        look.transform.localEulerAngles = new Vector3(18, 0, 0);
        // props stand on the ground: the heightmap's rows run along z, as Unity's do (a turned map puts them in the air)
        var gaps = scene.Entities.Where(e => e.GetComponent<Model>() != null)
            .Select(e => MathF.Abs(e.transform.position.Y - terrain.transform.position.Y - terrain.SampleHeight(e.transform.position))).ToList();
        float gap = Median(gaps);
        Expect.That(gaps.Count > 20 && gap < 1.5f, $"props stand on the terrain: median gap {gap:F2} m over {gaps.Count}");
        Note.Add($"props within {gap:F2} m of the ground (median)");

        // the solid world: Unity's mesh colliders (the landmarks) read from their collision files; rays from above land on them
        int meshColliders, landed;
        {
            var pr = new Runtime { Deterministic = true, ReadFile = p => File.Exists(Path.Combine(outDir, p)) ? File.ReadAllBytes(Path.Combine(outDir, p)) : null };
            RenderModule.Register(pr.Types);
            var phys = Kettle.Physics.PhysicsModule.Register(pr, projectRoot: outDir);
            Kettle.Terrain.TerrainModule.Register(pr, outDir);
            try
            {
                var ps = pr.Load(SceneFormat.Load(Path.Combine(outDir, "scenes/Overworld.scene.json")), "Overworld");
                pr.Tick(0);
                var cols = ps.Entities.SelectMany(e => e.components.OfType<Kettle.Physics.MeshCollider>()).Where(m => m.isActiveAndEnabled && !m.isTrigger).ToList();
                meshColliders = cols.Count;
                landed = 0;
                foreach (var m in cols)
                {
                    var b = m.bounds;
                    if (Kettle.Physics.Physics.Raycast(new Vector3(b.center.X, b.max.Y + 1, b.center.Z), -Vector3.UnitY, out var h, b.size.Y + 2) && h.collider is Kettle.Physics.MeshCollider) landed++;
                }
                Expect.That(meshColliders > 100 && landed > meshColliders * 0.6, $"mesh colliders are solid: {landed} of {meshColliders} hit from above their middle");
            }
            finally { phys.Dispose(); }
        }
        Note.Add($"{meshColliders} mesh colliders, {landed} hit from above");

        using var rr = RenderChecks.NewRenderer(1280, 720);
        rr.ContentRoot = outDir;
        var px = rr.RenderAndRead(scene);
        GpuDevice.WritePng(Paths.Of("docs/status/m13-overworld.png"), px, 1280, 720);

        // the whole world from straight above, without fog, to set beside Bards' own map (Assets/World/Overworld Map.png)
        foreach (var e in scene.Entities.ToList()) if (e.GetComponent<Fog>() != null) scene.Destroy(e);
        var centre = terrain.transform.position + new Vector3(size.X / 2, 0, size.Z / 2);
        lookCam.fov = 20; lookCam.near = 5; lookCam.far = 12000;
        look.transform.localPosition = centre + new Vector3(0, size.X / 2 / MathF.Tan(10 * MathF.PI / 180), 0);
        look.transform.localEulerAngles = new Vector3(90, 0, 0);
        using var top = RenderChecks.NewRenderer(720, 720);
        top.ContentRoot = outDir;
        GpuDevice.WritePng(Paths.Of("docs/status/m13-overworld-map.png"), top.RenderAndRead(scene), 720, 720);

        // the main menu: its canvas, panels, texts and buttons as Unity saved them (its scripts aren't running yet)
        int menuTexts, menuButtons;
        {
            var mr = new Runtime { Deterministic = true, ReadFile = p => File.Exists(Path.Combine(outDir, p)) ? File.ReadAllBytes(Path.Combine(outDir, p)) : null };
            RenderModule.Register(mr.Types);
            Kettle.Audio.AudioModule.Register(mr.Types);
            var ui = Kettle.GameUI.GameUiModule.Register(mr, GameUiChecks.Text);
            ui.Width = 1280; ui.Height = 720;
            var ms = mr.Load(SceneFormat.Load(Path.Combine(outDir, "scenes/Menu.scene.json")), "Menu");
            menuTexts = ms.Entities.Count(e => e.GetComponent<Kettle.GameUI.TextMeshProUGUI>() != null);
            menuButtons = ms.Entities.Count(e => e.GetComponent<Kettle.GameUI.Button>() != null);
            Expect.That(menuTexts >= 8 && menuButtons >= 4, $"the menu's texts and buttons: {menuTexts}, {menuButtons}");
            Expect.That(ms.Entities.Any(e => e.GetComponent<Kettle.GameUI.TextMeshProUGUI>()?.text == "Bards"), "its title reads Bards");
            mr.Step();   // the UI's canvas is made on its first frame; the overlay draws it (as the player does)
            using var mrr = RenderChecks.NewRenderer(1280, 720);
            using var overlay = new Kettle.GameUI.GameUiOverlay(mrr.Device, mrr.Shaders, ui.Text, ui.Canvas);
            mrr.Overlay = overlay;
            ui.Drawer.Textures = overlay.Resolve;
            mr.Step();
            var menuPx = mrr.RenderAndRead(ms);
            GpuDevice.WritePng(Paths.Of("docs/status/m13-bards-menu.png"), menuPx, 1280, 720);
            int lit = 0;   // the three buttons, light grey in the middle of the screen
            for (int y = 280; y < 440; y += 4) for (int x = 520; x < 760; x += 4) { int i = (y * 1280 + x) * 4; if (menuPx[i] > 200 && menuPx[i + 1] > 200 && menuPx[i + 2] > 200) lit++; }
            Expect.That(lit > 600, $"the menu's buttons are drawn ({lit} light samples)");
        }
        Note.Add($"the menu: {menuTexts} texts, {menuButtons} buttons");
        // the scripts: which Unity APIs they use, and which Kettle has
        var scripts = ScriptInventory.Read(bards);
        var kettleApi = ScriptInventory.GameAssemblies();
        Expect.That(kettleApi.Count >= 10, $"Kettle's game assemblies found: {kettleApi.Count}");
        var (names, have, uses, haveUses) = scripts.Coverage(kettleApi);
        Expect.That(scripts.Files > 300 && names > 100, $"scripts read: {scripts.Files}, Unity names: {names}");
        Expect.That(scripts.Messages.ContainsKey("Update") && scripts.Types.ContainsKey("Vector3") && scripts.BaseTypes.ContainsKey("MonoBehaviour"), "the usual Unity names are seen");
        string apiReport = scripts.ToMarkdown("Bards: the Unity APIs its scripts use", kettleApi, minUses: 3);
        // the scripts rewritten for Kettle (into the scratch folder, never into Bards), then compiled against Kettle
        var rewriter = new ScriptRewriter();
        var rsw = Stopwatch.StartNew();
        string rewriteReport = rewriter.RewriteProject(bards, outDir, out var left, out int scriptFiles, plan);
        Expect.That(plan.Dropped > 0, $"the port plan applies: {plan}");
        Expect.Equal(head, Git(bards, "status --porcelain"), "Bards' working tree unchanged after the rewrite");
        int clean = scriptFiles - left.Select(e => e.Location.SourceTree?.FilePath).Distinct().Count();
        Expect.That(rewriter.Applied.Values.Sum() > 5000, $"rewrites: {rewriter.Applied.Values.Sum()}");
        File.WriteAllText(Paths.Of("docs/bards-unity-api.md"), apiReport + "\n" + rewriteReport);
        File.WriteAllLines(Path.Combine(outDir, "errors.txt"), left.Select(e => e.ToString()));
        Note.Add($"scripts rewritten: {rewriter.Applied.Values.Sum():N0} rewrites in {rsw.Elapsed.TotalSeconds:F1} s; {clean} of {scriptFiles} compile clean; {left.Count:N0} errors left by hand; {plan}");
        Note.Add($"scripts: {scripts.Files} read, Kettle has {have} of {names} Unity names ({100.0 * haveUses / Math.Max(1, uses):F0}% of uses)");
        Note.Add($"{written.Count} scenes, {conv.Report.Converted.GetValueOrDefault("object")} objects, {conv.Report.Converted.GetValueOrDefault("model written")} models, {conv.Report.Converted.GetValueOrDefault("prefab referenced by a script")} prefabs, {conv.Report.Converted.GetValueOrDefault("data asset")} data assets and {conv.Report.Converted.GetValueOrDefault("picture")} pictures for script fields in {convertMs:F0} ms; {rr.Draws} draws; {conv.Report.SkippedCount} left behind");
    }

    static float Median(IEnumerable<float> xs) { var l = xs.OrderBy(x => x).ToList(); return l.Count == 0 ? 0 : l[l.Count / 2]; }

    static string Git(string dir, string args)
    {
        var psi = new ProcessStartInfo("git", $"-C \"{dir}\" {args}") { RedirectStandardOutput = true, RedirectStandardError = true };
        using var p = Process.Start(psi);
        string o = p.StandardOutput.ReadToEnd();
        p.WaitForExit();
        return o;
    }
}
