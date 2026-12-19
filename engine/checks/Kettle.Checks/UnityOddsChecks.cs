using System.Numerics;
using Kettle.Render;
using Kettle.Terrain;

namespace Kettle.Checks;

public sealed class FindMe : Behaviour { }

/// <summary>Milestone 13: the smaller Unity names Bards' scripts lean on: RenderSettings (ambient and fog in the
/// picture), volume parameters' Override, the built-in primitive meshes, textures on materials, TerrainData's
/// Unity names, Application's, and the static object searches.</summary>
static class UnityOddsChecks
{
    const int W = 160, H = 90;
    static (int r, int g, int b) Px(byte[] p, int x, int y) { int i = (y * W + x) * 4; return (p[i], p[i + 1], p[i + 2]); }

    [Check("unity-odds", Order = 51)]
    static void Odds()
    {
        using var rr = RenderChecks.NewRenderer(W, H);
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        r.Types.Register<FindMe>();
        var scene = r.Load(SceneFormat.Load(Paths.Of("games/Meadow/scenes/meadow.scene.json")), "meadow");
        var eye = new Vector3(0, 12, -6);
        rr.SetCamera(eye, RenderChecks.Look(eye, new Vector3(0, 0, 6)), 50);
        var plain = rr.RenderAndRead(scene);
        var ground = Px(plain, W / 2, H / 2);

        // RenderSettings: thick magenta fog paints the ground magenta; switched off, the picture is back
        RenderSettings.fog = true;
        RenderSettings.fogMode = FogMode.Linear;
        RenderSettings.fogColor = new Color(1, 0, 1);
        RenderSettings.fogStartDistance = 0;
        RenderSettings.fogEndDistance = 1;
        var fogged = Px(rr.RenderAndRead(scene), W / 2, H / 2);
        Expect.That(fogged.r > 200 && fogged.b > 200 && fogged.g < 60, $"RenderSettings fog paints the ground {fogged}, was {ground}");
        RenderSettings.fog = false;
        var clear = Px(rr.RenderAndRead(scene), W / 2, H / 2);
        Expect.That(clear == ground, $"fog off: {clear}, as before {ground}");
        // ambient: a strong flat red ambient reddens the ground
        RenderSettings.ambientMode = AmbientMode.Flat;
        RenderSettings.ambientLight = new Color(1, 0, 0);
        var lit = Px(rr.RenderAndRead(scene), W / 2, H / 2);
        Expect.That(lit.r > ground.r + 20 && Math.Abs(lit.g - ground.g) < 20, $"red ambient: {lit}, was {ground}");
        Expect.That(SceneLighting.Of(scene).ambientSkyColor == new Color(1, 0, 0), "settings live on the active scene");

        // a volume parameter's Override sets it
        var tone = new Tonemapping();
        tone.mode.Override(TonemappingMode.Neutral);
        var adjust = new ColorAdjustments();
        adjust.postExposure.Override(1.5f);
        Expect.That(tone.mode == TonemappingMode.Neutral && adjust.postExposure == 1.5f, "Override sets the value");

        // the built-in meshes, at Unity's sizes, the same mesh each time
        var cube = Resources.GetBuiltinResource<Mesh>("Cube.fbx");
        Expect.That(cube != null && ReferenceEquals(cube, Resources.GetBuiltinResource<Mesh>("Cube.fbx")), "one cube");
        Expect.That(Vector3.Distance(cube.bounds.size, Vector3.One) < 1e-4f, $"the cube is 1 m: {cube.bounds.size}");
        var cylinder = Resources.GetBuiltinResource<Mesh>("Cylinder.fbx");
        Expect.That(MathF.Abs(cylinder.bounds.size.Y - 2) < 1e-3f && MathF.Abs(cylinder.bounds.size.X - 1) < 1e-2f, $"the cylinder is 2 m tall, 1 m across: {cylinder.bounds.size}");
        var plane = Resources.GetBuiltinResource<Mesh>("Plane.fbx");
        Expect.That(MathF.Abs(plane.bounds.size.X - 10) < 1e-3f, $"the plane is 10 m: {plane.bounds.size}");
        var quad = Resources.GetBuiltinResource<Mesh>("Quad.fbx");
        Expect.That(quad.vertexCount == 4 && quad.Data.BadTriangles() == 0 && quad.normals[0] == -Vector3.UnitZ, "the quad faces -Z");
        Expect.That(Resources.GetBuiltinResource<Mesh>("Sphere.fbx").Data.BadTriangles() == 0, "the sphere faces out");
        Expect.That(cube.isReadable && Texture2D.whiteTexture.isReadable, "meshes and textures are readable");

        // textures on materials, blocks and globals
        var m = new Material(Shader.Find("Universal Render Pipeline/Lit"));
        var tex = new Texture2D(4, 4);
        m.mainTexture = tex;
        m.SetTexture("_Heightmap", Texture2D.blackTexture);
        Expect.That(m.mainTexture == tex && m.GetTexture("_MainTex") == tex && m.GetTexture("_Heightmap") == Texture2D.blackTexture && m.HasTexture("_BaseMap"), "material textures");
        Expect.That(new Material(m).mainTexture == tex, "a copied material keeps its textures");
        var block = new MaterialPropertyBlock();
        block.SetTexture(Shader.PropertyToID("_Mist"), tex);
        Expect.That(!block.isEmpty && block.GetTexture("_Mist") == tex, "block textures");
        Shader.SetGlobalTexture("_Noise", tex);
        Expect.That(Shader.GetGlobalTexture("_Noise") == tex, "global textures");

        // TerrainData's Unity names
        var td = new TerrainData { Resolution = 33, Size = new Vector3(64, 20, 64), BaseHeight = 3 };
        td.Rebuild();
        Expect.That(td.size == new Vector3(64, 20, 64) && td.heightmapResolution == 33, "size and resolution");
        Expect.That(MathF.Abs(td.GetInterpolatedHeight(0.5f, 0.5f) - 3) < 1e-4f && td.GetInterpolatedNormal(0.2f, 0.7f) == Vector3.UnitY, "interpolated height and normal");
        var hm = td.heightmapTexture as Kettle.Render.FloatTexture;
        Expect.That(hm is { width: 33, height: 33 } && MathF.Abs(hm.values[17 * 33 + 5] - 3f / 20 * 32766f / 65535f) < 1e-6f,
            $"heightmapTexture: Unity's normalised heights (3 m of 20 → {hm?.values[0]})");
        td.size = new Vector3(128, 20, 128);
        Expect.That(MathF.Abs(td.StepX - 4) < 1e-5f, $"a new size spreads the samples: step {td.StepX}");
        td.size = new Vector3(128, 40, 128);
        Expect.That(ReferenceEquals(td.heightmapTexture, hm) && MathF.Abs(hm.values[0] - 3f / 40 * 32766f / 65535f) < 1e-6f,
            "the same heightmapTexture, refreshed when the heights change");

        // Application
        Expect.That(!Application.isEditor && Application.isPlaying && Application.targetFrameRate == -1, "Application's flags");
        Expect.That(Application.streamingAssetsPath.EndsWith("StreamingAssets"), $"streamingAssetsPath {Application.streamingAssetsPath}");
        bool? focus = null;
        Action<bool> onFocus = f => focus = f;
        Application.focusChanged += onFocus;
        Application.SetFocus(false);
        Application.SetFocus(true);
        Application.focusChanged -= onFocus;
        Expect.That(focus == true && Application.isFocused, "focusChanged");

        // the static searches, over the running game's scenes, in scene order
        var a = scene.Spawn("A"); a.AddComponent<FindMe>();
        var b = scene.Spawn("B"); var bFind = b.AddComponent<FindMe>();
        b.SetActive(false);
        Expect.That(Behaviour.FindFirstObjectByType<FindMe>() == a.GetComponent<FindMe>(), "FindFirstObjectByType: the first in scene order");
        Expect.Equal(1, Behaviour.FindObjectsByType<FindMe>(FindObjectsSortMode.None).Length, "switched-off objects are left out");
        Expect.Equal(2, Kettle.Object.FindObjectsByType<FindMe>(FindObjectsInactive.Include, FindObjectsSortMode.None).Length, "unless asked (Object.FindObjectsByType)");
        Expect.That(Kettle.Object.FindAnyObjectByType<Camera>() != null, "Object.FindAnyObjectByType finds the camera");
        Note.Add($"fog {fogged}, red ambient {lit}; Override; Cube/Sphere/Capsule/Cylinder/Plane/Quad; textures kept; TerrainData's names; Application; Find* in scene order");
    }
}
