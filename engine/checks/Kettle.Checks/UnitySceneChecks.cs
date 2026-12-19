using System.Numerics;
using Kettle.Render;
using Kettle.Unity.Import;

namespace Kettle.Checks;

static class OnLoadProbe
{
    public static readonly List<string> Calls = new();
    public static bool Armed;
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.AfterSceneLoad)]
    static void After() { if (Armed) Calls.Add("after:" + SceneManager.GetActiveScene()?.name); }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
    static void Before() { if (Armed) Calls.Add("before"); }
    [RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
    static void Subsystems() { if (Armed) Calls.Add("subsystems"); }

    // what the converter makes of `new GameObject("Made")` in a static method
    public static Entity Make() => SceneManager.GetActiveScene().Spawn("Made");
}

// counts its frames, in Update and in a coroutine, to show they go on in the persistent scene
sealed class KeptCounter : Behaviour
{
    public int starts, updates, ticks;
    protected override void Start() { starts++; StartCoroutine(Tick()); }
    protected override void Update() => updates++;
    System.Collections.IEnumerator Tick() { while (true) { ticks++; yield return null; } }
}

static class UnitySceneChecks
{
    static void Destroy(Entity e) => e.scene.Destroy(e);
    [Check("unity-scenes", Order = 48)]
    static void UnityScenes()
    {
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        r.FindScene = name => name is "Town" or "Cave" ? ($"scenes/{name}.scene.json", new SceneData { Name = name }) : null;

        // RuntimeInitializeOnLoadMethod: in Unity's order, AfterSceneLoad once the first scene is in
        OnLoadProbe.Calls.Clear();
        OnLoadProbe.Armed = true;
        int found = r.InitializeOnLoad(typeof(OnLoadProbe).Assembly);
        Expect.Equal(3, found, "RuntimeInitializeOnLoadMethod methods found");
        Expect.Equal("subsystems,before", string.Join(",", OnLoadProbe.Calls), "the early kinds ran before any scene, in Unity's order");

        var loaded = new List<string>();
        var unloaded = new List<string>();
        var changed = new List<string>();
        Action<LiveScene, LoadSceneMode> onLoaded = (s, m) => loaded.Add($"{s.name}:{m}");
        Action<LiveScene> onUnloaded = s => unloaded.Add(s.name);
        Action<LiveScene, LiveScene> onChanged = (a, b) => changed.Add($"{a?.name}>{b?.name}");
        SceneManager.sceneLoaded += onLoaded;
        SceneManager.sceneUnloaded += onUnloaded;
        SceneManager.activeSceneChanged += onChanged;
        try
        {
            var town = r.Load(new SceneData { Name = "Town" }, "scenes/Town.scene.json");
            Expect.Equal("subsystems,before,after:Town", string.Join(",", OnLoadProbe.Calls), "AfterSceneLoad ran once the scene was in");
            Expect.Equal("Town:Single", string.Join(",", loaded), "sceneLoaded for the first scene");
            Expect.That(SceneManager.GetActiveScene() == town && SceneManager.sceneCount == 1, "the first scene is the active one");

            // code with no scene of its own makes objects in the active scene, and draws its random numbers there
            var made = OnLoadProbe.Make();
            Expect.That(made.scene == town && town.Find("Made") == made, "a static `new GameObject` lands in the active scene");
            var flagged = new Entity("Flagged", typeof(Camera)) { hideFlags = HideFlags.DontSave };
            Expect.That(flagged.scene == town && town.Find("Flagged") == flagged && flagged.GetComponent<Camera>() != null && flagged.transform != null
                        && flagged.hideFlags == HideFlags.DontSave, "`new Entity(name, types) { hideFlags = … }` as Unity's new GameObject, in the active scene");
            Destroy(flagged);
            var sum = Vector2.Zero;
            bool inside = true;
            for (int i = 0; i < 2000; i++)
            {
                var p = SceneManager.GetActiveScene().random.insideUnitCircle;
                inside &= p.Length() <= 1.0001f;
                sum += p;
            }
            Expect.That(inside && (sum / 2000).Length() < 0.05f, $"Random.insideUnitCircle stays in the circle and centred ({sum / 2000})");
            var q = town.random.rotationUniform;
            Expect.That(MathF.Abs(q.Length() - 1) < 1e-4f, "Random.rotationUniform is a unit quaternion");

            // LoadScene waits for the next frame, as Unity's does
            SceneManager.LoadScene("Cave", LoadSceneMode.Additive);
            Expect.Equal(1, r.Scenes.Count, "LoadScene doesn't load at once");
            r.Step();
            var cave = SceneManager.GetSceneByName("Cave");
            Expect.That(cave != null && r.Scenes.Count == 2 && SceneManager.GetActiveScene() == town, "Additive adds the scene and keeps the active one");
            Expect.Equal("Town:Single,Cave:Additive", string.Join(",", loaded), "sceneLoaded for the added scene");
            Expect.That(SceneManager.SetActiveScene(cave) && SceneManager.GetActiveScene() == cave, "SetActiveScene");
            Expect.Equal("Town>Cave", string.Join(",", changed), "activeSceneChanged");

            SceneManager.LoadScene("Town");
            r.Step();
            Expect.That(r.Scenes.Count == 1 && SceneManager.GetActiveScene().name == "Town" && SceneManager.GetActiveScene() != town,
                "Single unloads the others and loads the scene afresh");
            Expect.Equal("Town,Cave", string.Join(",", unloaded), "sceneUnloaded for each");
            Expect.That(!town.IsValid() && made.scene == town, "the old scene is gone");
            Expect.Equal("subsystems,before,after:Town", string.Join(",", OnLoadProbe.Calls), "AfterSceneLoad ran only once");
            SceneManager.LoadScene("Nowhere");
            r.Step();
            Expect.That(r.Problems.Any(p => p.Contains("no scene called Nowhere")) && r.Scenes.Count == 1, "a missing scene is reported, nothing unloaded");

            // DontDestroyOnLoad: the whole top-level object moves to the persistent scene between phases, and a Single
            // load leaves it, its Update and its coroutines going
            var here = SceneManager.GetActiveScene();
            var keeper = here.Spawn("Keeper");
            var kid = here.Spawn("Kid", keeper);
            var counter = keeper.AddComponent<KeptCounter>();
            Object.DontDestroyOnLoad(kid);
            Expect.That(keeper.scene == here, "kept at the next point between phases, not at once");
            r.Step();
            Expect.That(keeper.scene == r.PersistentScene && kid.scene == r.PersistentScene && r.PersistentScene.name == "DontDestroyOnLoad",
                "a child's top-level object and its children move to the persistent scene");
            Expect.That(SceneManager.GetActiveScene() == here && SceneManager.sceneCount == 1 && SceneManager.GetSceneAt(0) == here,
                "the persistent scene isn't active or counted");
            int updates = counter.updates, ticks = counter.ticks;
            SceneManager.LoadScene("Cave");
            r.Step(); r.Step();
            Expect.That(!here.IsValid() && SceneManager.GetActiveScene().name == "Cave" && !keeper.destroyed && keeper.scene == r.PersistentScene,
                "a Single load unloads the scene, not the kept object");
            Expect.That(counter.starts == 1 && counter.updates == updates + 2 && counter.ticks == ticks + 2,
                $"it keeps running: one Start, Update and its coroutine every frame ({counter.starts}, {counter.updates - updates}, {counter.ticks - ticks})");
            Expect.That(Object.FindFirstObjectByType<KeptCounter>() == counter, "found in the persistent scene");
            var moved = SceneManager.GetActiveScene().Spawn("Moved");
            SceneManager.MoveGameObjectToScene(moved, r.PersistentScene);
            r.Step();
            Expect.That(moved.scene == r.PersistentScene, "MoveGameObjectToScene");
            r.PersistentScene.Destroy(moved);
            r.PersistentScene.Destroy(keeper);
        }
        finally
        {
            SceneManager.sceneLoaded -= onLoaded;
            SceneManager.sceneUnloaded -= onUnloaded;
            SceneManager.activeSceneChanged -= onChanged;
            OnLoadProbe.Armed = false;
        }

        // before any scene: objects made in a BeforeSceneLoad method land in the persistent scene and stay
        var early = new Runtime { Deterministic = true };
        early.Step();
        var menu = SceneManager.GetActiveScene().Spawn("Game Menu");
        Expect.That(menu.scene == early.PersistentScene && early.ActiveScene == null, "with no scene loaded, new objects go to the persistent scene");
        early.Load(new SceneData { Name = "Title" }, "scenes/Title.scene.json");
        Expect.That(early.ActiveScene?.name == "Title" && !menu.destroyed && SceneManager.sceneCount == 1, "the first scene becomes the active one, the early object stays");
        r.Step();

        // Camera.main: the switched-on camera with the highest depth
        var scene = SceneManager.GetActiveScene();
        var low = scene.Spawn("Low", typeof(Camera)).GetComponent<Camera>();
        var high = scene.Spawn("High", typeof(Camera)).GetComponent<Camera>();
        high.depth = 2;
        r.Step();
        Expect.That(Camera.main == high && Camera.allCamerasCount == 2, "Camera.main is the deepest camera");
        high.enabled = false;
        Expect.That(Camera.main == low && Camera.allCameras.Length == 1, "a switched-off camera isn't main");
        Expect.Equal(CameraType.Game, low.cameraType, "cameraType");

        // where a point lands on the screen, and the view's planes
        int w = Screen.width, h = Screen.height;
        Screen.width = 200; Screen.height = 100;
        try
        {
            low.transform.position = Vector3.Zero;
            low.far = 100;
            var p = low.WorldToScreenPoint(new Vector3(0, 0, 10));
            Expect.That(Vector3.Distance(p, new Vector3(100, 50, 10)) < 1e-3f, $"the point ahead is mid-screen, 10 m in ({p})");
            var up = low.WorldToScreenPoint(new Vector3(0, 10 * MathF.Tan(MathF.PI / 6), 10));
            Expect.That(MathF.Abs(up.Y - 100) < 0.01f, $"the top of the view is the top of the screen ({up.Y})");
            var planes = GeometryUtility.CalculateFrustumPlanes(low);
            Expect.That(GeometryUtility.TestPlanesAABB(planes, new Bounds(new Vector3(0, 0, 10), Vector3.One)), "a box ahead is in view");
            Expect.That(!GeometryUtility.TestPlanesAABB(planes, new Bounds(new Vector3(0, 0, -10), Vector3.One)), "a box behind isn't");
            Expect.That(!GeometryUtility.TestPlanesAABB(planes, new Bounds(new Vector3(100, 0, 10), Vector3.One)), "a box far to the side isn't");
            Expect.That(!GeometryUtility.TestPlanesAABB(planes, new Bounds(new Vector3(0, 0, 150), Vector3.One)), "a box past the far plane isn't");
            Expect.That(GeometryUtility.TestPlanesAABB(planes, new Bounds(new Vector3(0, 0, 100), Vector3.One * 4)), "a box across the far plane is");
            // Unity's own projection (looking down −Z, depth −1 to 1), as Bards builds one
            var unity = GeometryUtility.CalculateFrustumPlanes(Matrix4x4.Perspective(60, 2, 0.1f, 100));
            Expect.That(GeometryUtility.TestPlanesAABB(unity, new Bounds(new Vector3(0, 0, -10), Vector3.One))
                        && !GeometryUtility.TestPlanesAABB(unity, new Bounds(new Vector3(0, 0, 10), Vector3.One))
                        && !GeometryUtility.TestPlanesAABB(unity, new Bounds(new Vector3(0, 0, -0.01f), Vector3.One * 0.001f)),
                "planes from Matrix4x4.Perspective, near plane too");
        }
        finally { Screen.width = w; Screen.height = h; }

        // sibling order
        var parent = scene.Spawn("Parent");
        var a = scene.Spawn("a", parent); var b = scene.Spawn("b", parent); var c = scene.Spawn("c", parent);
        c.transform.SetAsFirstSibling();
        a.transform.SetSiblingIndex(2);
        Expect.Equal("c,b,a", string.Join(",", parent.children.Select(e => e.name)), "SetAsFirstSibling, SetSiblingIndex");
        b.transform.SetAsLastSibling();
        Expect.That(string.Join(",", parent.children.Select(e => e.name)) == "c,a,b" && b.transform.GetSiblingIndex() == 2, "SetAsLastSibling, GetSiblingIndex");

        // the converter: in a behaviour's static code there's no `scene`, so new objects go to the active scene
        var rules = RewriteRule.Load();
        var output = new ScriptRewriter(rules).Rewrite(new Dictionary<string, string>
        {
            ["s.cs"] = "using UnityEngine;\nusing UnityEngine.SceneManagement;\npublic class Spawner : MonoBehaviour\n{\n"
                     + "    static GameObject Shared() => new GameObject(\"Shared\");\n    GameObject Own() => new GameObject(\"Own\");\n"
                     + "    static float Roll() => Random.Range(0f, 1f);\n    void Loaded(Scene s, LoadSceneMode m) { if (s == SceneManager.GetActiveScene()) Own(); }\n}\n",
        }, out var errors)["s.cs"];
        Expect.That(output.Contains("Shared() => SceneManager.GetActiveScene().Spawn(\"Shared\")") && output.Contains("Own() => scene.Spawn(\"Own\")")
                    && output.Contains("Roll() => SceneManager.GetActiveScene().random.Range(0f, 1f)") && output.Contains("Loaded(LiveScene s, LoadSceneMode m)")
                    && errors.Count == 0,
            "static code uses the active scene, a behaviour's own code its scene: " + output + (errors.Count > 0 ? "\n" + errors[0] : ""));
        Note.Add("RuntimeInitializeOnLoadMethod in Unity's order; active scene, LoadScene (Single, Additive, next frame) and its events; "
                 + "static code's objects and random numbers in the active scene; Camera.main, WorldToScreenPoint, frustum planes; sibling order");
    }
}
