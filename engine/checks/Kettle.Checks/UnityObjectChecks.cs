using System.Numerics;
using Kettle.Render;

namespace Kettle.Checks;

[Serializable]
public sealed class CloneSettings
{
    public int level = 1;
    public List<string> tags = new();
}

/// <summary>A behaviour with every kind of state Instantiate treats differently.</summary>
public sealed class CloneMe : Behaviour
{
    public int count;
    [SerializeField] float secret;
    float scratch;                       // not serialised: a copy starts at the default
    public List<int> numbers = new();
    public Entity child;                 // inside the copied tree: points into the copy
    public Entity outside;               // outside it: kept
    public Shape look;                   // a behaviour inside: the copy's own
    public CloneSettings settings = new();
    [NonSerialized] public int awakes;

    public float Secret { get => secret; set => secret = value; }
    public float Scratch { get => scratch; set => scratch = value; }
    protected override void Awake() => awakes++;
}

public sealed class Recipe : ScriptableObject
{
    public int servings = 2;
    public int awakes;
    protected override void Awake() => awakes++;
}

/// <summary>Milestone 13: Unity's Object as a base (objects, behaviours and assets share one type, its truth test,
/// name and instance ID) and Instantiate on live objects and on assets.</summary>
static class UnityObjectChecks
{
    // Bards' helper, as written: one generic for objects, materials and meshes
    static void DestroyBuilt<T>(ref T obj) where T : Kettle.Object
    {
        if (obj == null) return;
        Kettle.Object target = obj is Behaviour c ? c.entity : obj;
        Kettle.Object.Destroy(target);
        obj = null;
    }

    [Check("unity-object", Order = 53)]
    static void Objects()
    {
        using var rr = RenderChecks.NewRenderer(160, 90);
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        r.Types.Register<CloneMe>();
        var scene = r.Load(SceneFormat.Load(Paths.Of("games/Meadow/scenes/meadow.scene.json")), "meadow");
        rr.RenderAndRead(scene);
        int draws = rr.Draws;

        // ---- one base ----
        var e = scene.Spawn("Lantern");
        var mat = new Material(Shader.Find("Lit")) { name = "Glass" };
        var mesh = new Mesh { name = "Wick" };
        var tex = new Texture2D(2, 2) { name = "Glow" };
        Kettle.Object[] all = [e, e.transform, mat, mesh, tex, ScriptableObject.CreateInstance<Recipe>()];
        Expect.That(all.All(o => o), "objects, behaviours and assets are all Objects, and true while they're there");
        Expect.Equal(all.Length, all.Select(o => o.GetInstanceID()).Distinct().Count(), "instance IDs differ");
        Expect.Equal(e.GetInstanceID(), e.GetInstanceID(), "and stay");
        Expect.Equal("Glass", ((Kettle.Object)mat).name, "a material's name through Object");
        e.transform.name = "Lamp";
        Expect.Equal("Lamp", e.name, "a behaviour's name renames its object");
        var seen = new Dictionary<Kettle.Object, Vector3> { [e] = Vector3.One, [mat] = Vector3.Zero };
        Expect.Equal(2, seen.Count, "Objects as dictionary keys");

        var gone = scene.Spawn("Gone");
        var goneBehaviour = gone.AddComponent<CloneMe>();
        var recipe = ScriptableObject.CreateInstance<Recipe>();
        DestroyBuilt(ref recipe);
        Expect.That(recipe == null, "DestroyBuilt cleared the field");
        var keep = goneBehaviour;
        DestroyBuilt(ref goneBehaviour);
        r.Tick(1 / 60.0);
        Expect.That(!keep && !gone, "if (thing) is false once destroyed (the behaviour's object went too)");

        // ---- Instantiate a live object ----
        var outside = scene.Spawn("Outside");
        var original = scene.Spawn("Crate");
        original.transform.localPosition = new Vector3(2, 0, 5);
        original.transform.localScale = new Vector3(2, 2, 2);
        var look = original.AddComponent<Shape>();
        look.mesh = "cube"; look.color = Color.red;
        var lid = scene.Spawn("Lid", original);
        lid.transform.localPosition = new Vector3(0, 1, 0);
        var off = scene.Spawn("Hidden", original);
        var offBehaviour = off.AddComponent<CloneMe>();
        off.SetActive(false);
        var me = original.AddComponent<CloneMe>();
        me.count = 7; me.Secret = 1.5f; me.Scratch = 9;
        me.numbers.AddRange([1, 2, 3]);
        me.child = lid; me.outside = outside; me.look = look;
        me.settings.level = 4; me.settings.tags.Add("wood");
        int awakesBefore = me.awakes;

        var copy = Kettle.Object.Instantiate(original);
        var cm = copy.GetComponent<CloneMe>();
        Expect.Equal("Crate(Clone)", copy.name, "the copy's name");
        Expect.That(copy != original && copy.scene == scene && copy.parent == null, "a new object at the scene's root");
        Expect.Equal(2, copy.children.Count, "with its children");
        Expect.Equal("Lid", copy.children[0].name, "named as they were (only the top gets (Clone))");
        Expect.That(Vector3.Distance(copy.transform.position, new Vector3(2, 0, 5)) < 1e-4f && copy.transform.localScale == new Vector3(2, 2, 2), "where the original is, its size");
        Expect.That(Vector3.Distance(copy.children[0].transform.position, new Vector3(2, 2, 5)) < 1e-4f, "the child where it was, relative to its parent");
        Expect.That(cm != null && cm.count == 7 && cm.Secret == 1.5f, "public and [SerializeField] fields copied");
        Expect.Equal(0f, cm.Scratch, "a private field that isn't serialised starts afresh");
        Expect.That(cm.numbers.SequenceEqual([1, 2, 3]) && !ReferenceEquals(cm.numbers, me.numbers), "a list copied, not shared");
        Expect.That(cm.settings.level == 4 && cm.settings.tags.SequenceEqual(["wood"]) && !ReferenceEquals(cm.settings, me.settings), "a [Serializable] class copied");
        Expect.That(cm.child == copy.children[0], "a reference into the tree points into the copy");
        Expect.That(cm.outside == outside, "a reference outside it is kept");
        Expect.That(cm.look == copy.GetComponent<Shape>() && cm.look != look, "a behaviour reference: the copy's own");
        Expect.That(copy.GetComponent<Shape>().color == Color.red && copy.GetComponent<Shape>().mesh == "cube", "a Kettle component's settings");
        Expect.Equal(1, cm.awakes, "the copy got Awake once");
        Expect.Equal(awakesBefore, me.awakes, "the original didn't");
        var hiddenCopy = copy.children[1];
        Expect.That(!hiddenCopy.activeSelf && hiddenCopy.GetComponent<CloneMe>().awakes == 0, "a switched-off child stays off, no Awake");
        rr.RenderAndRead(scene);
        Expect.Equal(draws + 2, rr.Draws, "the copy draws too");

        // a behaviour as the original: the copy's matching behaviour back
        var cm2 = Kettle.Object.Instantiate(me);
        Expect.That(cm2 != me && cm2.entity.name == "Crate(Clone)" && cm2.count == 7, "Instantiate(behaviour) gives the copy's behaviour");

        // under a parent, keeping the local placement; at a position and rotation
        var shelf = scene.Spawn("Shelf");
        shelf.transform.localPosition = new Vector3(0, 10, 0);
        var onShelf = Kettle.Object.Instantiate(original, shelf.transform);
        Expect.That(onShelf.parent == shelf && Vector3.Distance(onShelf.transform.position, new Vector3(2, 10, 5)) < 1e-4f, "under a parent: local placement kept");
        var turned = Quaternion.CreateFromAxisAngle(Vector3.UnitY, MathF.PI / 2);
        var placed = Kettle.Object.Instantiate(original, new Vector3(-4, 1, 0), turned);
        Expect.That(Vector3.Distance(placed.transform.position, new Vector3(-4, 1, 0)) < 1e-4f && MathF.Abs(Quaternion.Dot(placed.transform.rotation, turned)) > 0.9999f, "at a position and rotation");
        var placedUnder = Kettle.Object.Instantiate(original, new Vector3(1, 12, 1), Quaternion.Identity, shelf.transform);
        Expect.That(placedUnder.parent == shelf && Vector3.Distance(placedUnder.transform.position, new Vector3(1, 12, 1)) < 1e-4f, "position in the world, under a parent");

        // ---- Instantiate an asset ----
        mat.color = Color.blue;
        var mat2 = Kettle.Object.Instantiate(mat);
        mat2.color = Color.green;
        Expect.That(mat2.name == "Glass(Clone)" && mat.color == Color.blue, "a material copy is its own");
        mesh.vertices = [Vector3.Zero, Vector3.UnitX, Vector3.UnitY];
        mesh.triangles = [0, 1, 2];
        var mesh2 = Kettle.Object.Instantiate(mesh);
        mesh2.vertices = [Vector3.One, Vector3.UnitX, Vector3.UnitY];
        Expect.That(mesh.vertices[0] == Vector3.Zero && mesh2.triangles.Length == 3, "a mesh copy is its own");
        tex.SetPixel(0, 0, Color.red);
        var tex2 = Kettle.Object.Instantiate(tex);
        tex2.SetPixel(0, 0, Color.blue);
        Expect.That(tex.GetPixel(0, 0).r > 0.9f && tex2.GetPixel(0, 0).b > 0.9f, "a texture copy is its own");
        var dish = ScriptableObject.CreateInstance<Recipe>();
        dish.servings = 6;
        var dish2 = Kettle.Object.Instantiate(dish);
        Expect.That(dish2 != dish && dish2.servings == 6 && dish2.awakes == 2, "a ScriptableObject copy: its fields (awakes copied as 1), and Awake again");

        // ---- a particle system and a line ----
        var smoke = scene.Spawn("Smoke");
        var ps = smoke.AddComponent<ParticleSystem>();
        var main = ps.main; main.startLifetime = 3; main.maxParticles = 77;
        var emission = ps.emission; emission.rateOverTime = 50;
        var line = smoke.AddComponent<LineRenderer>();
        line.positionCount = 3;
        line.SetPositions([Vector3.Zero, Vector3.UnitY, Vector3.UnitZ]);
        line.widthCurve = new AnimationCurve(new Keyframe(0, 2));
        for (int i = 0; i < 30; i++) r.Tick(1 / 60.0);
        var smoke2 = Kettle.Object.Instantiate(smoke);
        var ps2 = smoke2.GetComponent<ParticleSystem>();
        Expect.That(ps2.main.maxParticles == 77 && ps2.main.startLifetime.constant == 3 && ps2.emission.rateOverTime.constant == 50, "particle settings copied");
        Expect.That(ps.particleCount > 0 && ps2.particleCount == 0 && ps2.isPlaying, $"but not its particles; it plays: {ps.particleCount}, {ps2.particleCount}, {ps2.isPlaying}");
        Expect.Equal(1, smoke2.GetComponents<ParticleSystemRenderer>().Length, "one renderer, the copied one");
        var line2 = smoke2.GetComponent<LineRenderer>();
        Expect.That(line2.positionCount == 3 && line2.GetPosition(2) == Vector3.UnitZ, "a line's points copied");
        line2.widthCurve.AddKey(1, 0);
        Expect.Equal(1, line.widthCurve.length, "its width curve copied, not shared");

        // a destroyed copy goes, the original stays
        Kettle.Object.Destroy(copy);
        r.Tick(1 / 60.0);
        Expect.That(!copy && original, "destroying the copy leaves the original");
        Note.Add("one Object base, if (thing), names, IDs; Instantiate: children, fields, refs into the copy, Awake, parent and placement; material, mesh, texture, ScriptableObject, particles, lines");
    }
}
