using System.Numerics;
using Kettle.Physics;
using Phys = Kettle.Physics.Physics;

namespace Kettle.Checks;

/// <summary>A game's own inspector attribute, as Bards declares its tags.</summary>
public sealed class TagNameAttribute : PropertyAttribute { }

[Serializable]
public sealed class HorseShapeSample
{
    public float width = 1.5f;
    public Vector3 offset = new(1, 2, 3);
    public Color tint = new(1, 0.5f, 0.25f, 1);
    public int[] counts = [1, 2];
    public List<string> names = ["a", "b"];
    [SerializeField] FullScreenMode mode = FullScreenMode.Windowed;
    [NonSerialized] public int secret = 7;
    public FullScreenMode Mode { get => mode; set => mode = value; }
}

/// <summary>Milestone 13: Unity's smaller core names Bards' scripts use: Space for turns and moves, Vector3's
/// four-argument RotateTowards, JsonUtility, ColorUtility, PropertyAttribute, hierarchyCount and a scene's roots, the
/// window's settings (Screen, Cursor, QualitySettings, the clipboard), and Physics' ComputePenetration and
/// IgnoreCollision.</summary>
static class UnityCoreChecks
{
    const string Scene = """
    {"kettle": "scene", "version": 2, "name": "pairs", "objects": [
      {"$id": "7063000000000001", "name": "Ground", "components": [
        {"$type": "Transform", "$id": "7063000100000001", "localPosition": [0, -0.5, 0]},
        {"$type": "Collider", "$id": "7063000100000002", "size": [40, 1, 40]}
      ]},
      {"$id": "7063000000000002", "name": "Wall", "components": [
        {"$type": "Transform", "$id": "7063000100000003", "localPosition": [5, 1, 0]},
        {"$type": "Collider", "$id": "7063000100000004", "size": [2, 2, 2]}
      ]},
      {"$id": "7063000000000003", "name": "Ghost", "components": [
        {"$type": "Transform", "$id": "7063000100000005", "localPosition": [-3, 3, 0]},
        {"$type": "Collider", "$id": "7063000100000006", "shape": "sphere"},
        {"$type": "Rigidbody", "$id": "7063000100000007"}
      ]},
      {"$id": "7063000000000004", "name": "Ball", "components": [
        {"$type": "Transform", "$id": "7063000100000008", "localPosition": [3, 3, 0]},
        {"$type": "Collider", "$id": "7063000100000009", "shape": "sphere"},
        {"$type": "Rigidbody", "$id": "706300010000000a"}
      ]}
    ]}
    """;

    [Check("unity-core", Order = 52)]
    static void Core()
    {
        // Space: a world turn and a local one differ once the object is tilted
        var r = new Runtime { Deterministic = true };
        var physics = PhysicsModule.Register(r);
        var scene = r.Load(SceneFormat.Read(Scene, "pairs"), "pairs");
        var tilted = new Entity("Tilted");
        tilted.transform.rotation = Quaternion.AngleAxis(90, Vector3.UnitZ);
        tilted.transform.Rotate(Vector3.UnitY, 90, Space.World);
        var fwd = tilted.transform.rotation * Vector3.UnitZ;
        Expect.That(Vector3.Distance(fwd, Vector3.UnitX) < 1e-4f, $"a world turn about Y points +Z to +X: {fwd}");
        tilted.transform.rotation = Quaternion.AngleAxis(90, Vector3.UnitZ);
        tilted.transform.Rotate(Vector3.UnitY, 90);   // about its own Y, which is world -X
        fwd = tilted.transform.rotation * Vector3.UnitZ;
        Expect.That(Vector3.Distance(fwd, Vector3.UnitY) < 1e-4f, $"a local turn about its own Y points +Z to +Y: {fwd}");
        tilted.transform.position = Vector3.Zero;
        tilted.transform.Translate(Vector3.UnitY, Space.World);
        Expect.That(Vector3.Distance(tilted.transform.position, Vector3.UnitY) < 1e-5f, "a world move goes along world Y");
        var child = new Entity("Child");
        child.transform.SetParent(tilted.transform, false);
        new Entity("Grandchild").transform.SetParent(child.transform, false);
        Expect.That(child.transform.hierarchyCount == 3, $"hierarchyCount counts the root's tree: {child.transform.hierarchyCount}");
        var roots = scene.GetRootGameObjects();
        Expect.That(roots.Length == 5 && roots[0].name == "Ground" && Array.IndexOf(roots, tilted) >= 0, $"the scene's roots: {roots.Length}");

        // Vector3.RotateTowards: a turn capped in radians, the length moved toward the target's
        var turned = Vector3.RotateTowards(Vector3.UnitX, Vector3.UnitZ * 3, MathF.PI / 4, 0);
        Expect.That(MathF.Abs(turned.Length() - 1) < 1e-4f && MathF.Abs(Vector3.Angle(turned, Vector3.UnitX) - 45) < 0.01f, $"45° of a 90° turn, length kept: {turned}");
        turned = Vector3.RotateTowards(Vector3.UnitX, Vector3.UnitZ * 3, MathF.PI, 0.5f);
        Expect.That(Vector3.Distance(turned, Vector3.UnitZ * 1.5f) < 1e-4f, $"the whole turn, the length moved by 0.5: {turned}");

        // JsonUtility: saved fields out and back, Unity's shapes for vectors and colours
        var shape = new HorseShapeSample { width = 2.5f, Mode = FullScreenMode.ExclusiveFullScreen, secret = 9 };
        string json = JsonUtility.ToJson(shape);
        Expect.That(json.Contains("\"offset\":{\"x\":1,\"y\":2,\"z\":3}") && json.Contains("\"tint\":{\"r\":1,\"g\":0.5,\"b\":0.25,\"a\":1}")
            && json.Contains("\"mode\":0") && !json.Contains("secret"), $"ToJson as Unity's: {json}");
        var back = JsonUtility.FromJson<HorseShapeSample>(json);
        Expect.That(back.width == 2.5f && back.offset == new Vector3(1, 2, 3) && back.Mode == FullScreenMode.ExclusiveFullScreen
            && back.counts.SequenceEqual([1, 2]) && back.names.SequenceEqual(["a", "b"]) && back.secret == 7, "FromJson reads it back");
        JsonUtility.FromJsonOverwrite("{\"width\":4}", back);
        Expect.That(back.width == 4 && back.offset == new Vector3(1, 2, 3), "FromJsonOverwrite sets only what's named");

        // ColorUtility
        Expect.That(ColorUtility.ToHtmlStringRGBA(new Color(1, 0.5f, 0, 1)) == "FF8000FF", ColorUtility.ToHtmlStringRGBA(new Color(1, 0.5f, 0, 1)));
        Expect.That(ColorUtility.TryParseHtmlString("#FF8000", out var orange) && MathF.Abs(orange.g - 128 / 255f) < 1e-5f && orange.a == 1, "parses #RRGGBB");
        Expect.That(ColorUtility.TryParseHtmlString("red", out var red) && red == new Color(1, 0, 0) && !ColorUtility.TryParseHtmlString("#12", out _), "names, and nonsense refused");

        // attributes: a game's own PropertyAttribute; Unity's are ones too
        Expect.That(typeof(PropertyAttribute).IsAssignableFrom(typeof(TagNameAttribute)) && typeof(PropertyAttribute).IsAssignableFrom(typeof(RangeAttribute)), "PropertyAttribute");

        // the window's settings hold what the game asks (the player applies them)
        int asks = Screen.sizeRequests;
        Screen.SetResolution(1024, 768, FullScreenMode.FullScreenWindow);
        Expect.That(Screen.requestedSize == new Vector2Int(1024, 768) && Screen.sizeRequests == asks + 1 && Screen.fullScreen, "SetResolution asks for a size and mode");
        Screen.fullScreenMode = FullScreenMode.Windowed;
        Expect.That(Screen.resolutions.Length > 0, "resolutions has at least the window's");
        Cursor.lockState = CursorLockMode.Locked; Cursor.visible = false;
        Cursor.lockState = CursorLockMode.None; Cursor.visible = true;
        QualitySettings.SetQualityLevel(99);
        Expect.That(QualitySettings.GetQualityLevel() == QualitySettings.names.Length - 1, "a quality level is kept in range");
        QualitySettings.SetQualityLevel(2);
        // a level brings its render scale and anti-aliasing; what the game sets after is kept until the level changes
        QualitySettings.renderScale = 0.75f;
        QualitySettings.LevelDefaults(1f, 2);
        Expect.That(QualitySettings.renderScale == 0.75f && QualitySettings.antiAliasing == 2, "a render scale the game chose outlives the level's defaults");
        QualitySettings.SetQualityLevel(0);
        QualitySettings.LevelDefaults(0.67f, 0);
        Expect.That(QualitySettings.renderScale == 0.67f && QualitySettings.antiAliasing == 0, "a new level brings its own render scale and anti-aliasing");
        QualitySettings.SetQualityLevel(2);
        QualitySettings.LevelDefaults(1f, 2);
        GUIUtility.systemCopyBuffer = "join-123";
        Expect.That(GUIUtility.systemCopyBuffer == "join-123", "the clipboard (in memory without a window)");

        // ComputePenetration: a 1 m sphere 0.3 m into the wall's face is pushed back out along -x by 0.3
        r.Tick(0);
        var wall = scene.Find("Wall").GetComponent<Collider>();
        var probeEntity = new Entity("Probe") { layer = 2 };
        probeEntity.transform.position = new Vector3(0, -100, 0);
        var probe = probeEntity.AddComponent<SphereCollider>();
        probe.isTrigger = true;
        probe.radius = 0.5f;
        bool hit = Phys.ComputePenetration(probe, new Vector3(3.8f, 1, 0), Quaternion.Identity, wall, wall.transform.position, wall.transform.rotation, out var dir, out float dist);
        Expect.That(hit && Vector3.Distance(dir, -Vector3.UnitX) < 0.01f && MathF.Abs(dist - 0.3f) < 0.02f, $"pushed out -x by 0.3: {hit} {dir} {dist:F3}");
        Expect.That(!Phys.ComputePenetration(probe, new Vector3(2, 1, 0), Quaternion.Identity, wall, wall.transform.position, wall.transform.rotation, out _, out _), "clear of the wall: no overlap");
        // posed elsewhere than it stands: the wall as if at the origin
        hit = Phys.ComputePenetration(probe, new Vector3(0, 0, 1.2f), Quaternion.Identity, wall, Vector3.Zero, Quaternion.Identity, out dir, out dist);
        Expect.That(hit && Vector3.Distance(dir, Vector3.UnitZ) < 0.01f && MathF.Abs(dist - 0.3f) < 0.02f, $"against the wall posed at the origin: {hit} {dir} {dist:F3}");

        // IgnoreCollision: the ghost falls through the ground, the ball beside it lands
        var ground = scene.Find("Ground").GetComponent<Collider>();
        var ghost = scene.Find("Ghost");
        Phys.IgnoreCollision(ghost.GetComponent<Collider>(), ground);
        Expect.That(Phys.GetIgnoreCollision(ground, ghost.GetComponent<Collider>()), "the pair is ignored both ways");
        for (int i = 0; i < 120; i++) r.Tick(0);
        float ghostY = ghost.transform.position.Y, ballY = scene.Find("Ball").transform.position.Y;
        Expect.That(ghostY < -2 && MathF.Abs(ballY - 0.5f) < 0.05f, $"the ghost fell through ({ghostY:F2}); the ball rests on the ground ({ballY:F2})");
        Phys.IgnoreCollision(ghost.GetComponent<Collider>(), ground, false);
        Expect.That(!Phys.GetIgnoreCollision(ground, ghost.GetComponent<Collider>()), "and collides again when asked");
        physics.Dispose();
        Note.Add($"JSON {json.Length} chars; pushed out {dist:F3} m; ghost at {ghostY:F1} m, ball at {ballY:F2} m");
    }
}
