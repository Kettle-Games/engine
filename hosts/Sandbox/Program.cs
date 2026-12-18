using System;
using System.Collections.Generic;
using System.Numerics;
using Kettle;
using Kettle.Render;
using Kettle.Shaders;
using SDL;
using static SDL.SDL3;

// Sandbox: the scene renderer on its own with Bards' real shaders (Flat Lit, Gradient Sky), cascaded shadows and post.
// dotnet run --project hosts/Sandbox -- --headless --frames 10 --shot docs/status/sandbox-scene.png
// (Kettle's own Standard and procedural sky shaders; --project C:\Projects\bards uses Bards' shaders instead)
unsafe
{
    var opt = EngineOptions.Parse(args);
    Log.Open("logs");
    using var dev = new GpuDevice(opt.Headless, opt.Width, opt.Height, "Kettle Sandbox");
    // Kettle's own shaders (Standard, Skybox/Procedural) unless --project names a Unity project whose shaders to use
    // (Bards': --project C:\Projects\bards for its Flat Lit and Gradient Sky, and --terrain for its Overworld heightmap)
    string bards = opt.Project;
    using var compiler = new ShaderCompiler(new ShaderCompilerOptions { ProjectRoot = bards });
    using var r = new SceneRenderer(dev, compiler);

    var flat = bards != null ? ShaderLab.ParseFile(System.IO.Path.Combine(bards, "Assets/Resources/BardsFlatLit.shader")) : Kettle.Shaders.BuiltinShaderLibrary.Find("Standard");
    var skyShader = bards != null ? ShaderLab.ParseFile(System.IO.Path.Combine(bards, "Assets/Resources/BardsGradientSky.shader")) : Kettle.Shaders.BuiltinShaderLibrary.Find("Skybox/Procedural");
    MaterialData Mat(Vector4 color)
    {
        var m = new MaterialData { Shader = flat, Name = "flat", Version = 0 };
        m.Props.SetVector("_BaseColor", color);
        m.Props.SetVector("_Color", color);
        m.Props.SetFloat("_Glossiness", 0.3f);
        m.Props.SetFloat("_Faceted", 1);
        m.Props.SetVector("_BaseMap_ST", new Vector4(1, 1, 0, 0));
        return m;
    }
    var sky = new MaterialData { Shader = skyShader, Name = "sky", Version = 0, RenderQueue = 1000 };

    var cube = new GpuMesh();
    {
        var verts = new MeshVertex[24]; var idx = new int[36];
        Vector3[] n = { new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0), new(0, -1, 0), new(0, 0, 1), new(0, 0, -1) };
        for (int f = 0; f < 6; f++)
        {
            Vector3 N = n[f], U = MathF.Abs(N.Y) > 0.5f ? new Vector3(1, 0, 0) : new Vector3(0, 1, 0), R = Vector3.Cross(N, U);   // clockwise from outside (Unity front faces)
            Vector3[] p = { N - R - U, N - R + U, N + R + U, N + R - U };
            for (int k = 0; k < 4; k++)
                verts[f * 4 + k] = new MeshVertex { Px = p[k].X * 0.5f, Py = p[k].Y * 0.5f, Pz = p[k].Z * 0.5f, Nx = N.X, Ny = N.Y, Nz = N.Z, Tx = R.X, Ty = R.Y, Tz = R.Z, Tw = 1, R = 1, G = 1, B = 1, A = 1, U0 = k >= 2 ? 1 : 0, V0 = k == 1 || k == 2 ? 1 : 0 };
            int b = f * 4;
            new[] { b, b + 1, b + 2, b, b + 2, b + 3 }.CopyTo(idx, f * 6);
        }
        cube.Upload(dev, verts, idx);
        cube.SubMeshes = new[] { new SubMeshRange { IndexCount = 36 } };
    }

    var objects = new List<(Matrix4x4 world, MaterialData mat)>
    {
        (Matrix4x4.CreateScale(60, 1, 60) * Matrix4x4.CreateTranslation(0, -0.5f, 0), Mat(new Vector4(0.45f, 0.62f, 0.3f, 1))),
        (Matrix4x4.CreateScale(2, 4, 2) * Matrix4x4.CreateTranslation(0, 2, 0), Mat(new Vector4(0.8f, 0.75f, 0.65f, 1))),
        (Matrix4x4.CreateScale(1.5f) * Matrix4x4.CreateRotationY(0.6f) * Matrix4x4.CreateTranslation(-4, 0.75f, -2), Mat(new Vector4(0.8f, 0.3f, 0.2f, 1))),
        (Matrix4x4.CreateScale(1) * Matrix4x4.CreateRotationY(0.3f) * Matrix4x4.CreateTranslation(3, 0.5f, -3), Mat(new Vector4(0.3f, 0.45f, 0.85f, 1))),
        (Matrix4x4.CreateScale(1, 6, 1) * Matrix4x4.CreateTranslation(6, 3, 4), Mat(new Vector4(0.6f, 0.6f, 0.6f, 1))),
    };

    r.GlobalKeywords.Add("_MAIN_LIGHT_SHADOWS_CASCADE");
    r.GlobalKeywords.Add("_SHADOWS_SOFT");
    r.GlobalKeywordsChanged();
    var sun = Vector3.Normalize(new Vector3(-0.5f, -0.75f, 0.45f));   // travel direction
    r.Lighting.HasMainLight = true;
    r.Lighting.MainLightDirection = sun;
    r.Lighting.MainLightColor = new Vector4(1.1f, 1.0f, 0.9f, 1);
    r.Lighting.ShadowDistance = 60;
    r.Lighting.ShadowResolution = 2048;
    sky.Props.SetVector("_SunDirection", new Vector4(-sun, 0));

    // --terrain: Bards' real Overworld heightmap (binary TerrainData) with the Flat Terrain shader
    TerrainMesher terrain = null; MaterialData terrainMat = null;
    bool terrainMode = bards != null && (opt.Extra.ContainsKey("terrain") || opt.Extra.ContainsKey("--terrain"));
    if (terrainMode)
    {
        using var f = Kettle.Serialization.Binary.SerializedFileReader.Open(System.IO.Path.Combine(bards, "Assets/World/Generated/Overworld Terrain.asset"));
        var td = f.ReadObject(f.FindFirst("TerrainData").Value.PathID);
        var hm = td["m_Heightmap"];
        int res = hm["m_Resolution"].AsInt();
        var sc = hm["m_Scale"].AsVector3();
        var raw = hm["m_Heights"].AsInt16Array();
        var hts = new float[raw.Length];
        for (int i = 0; i < raw.Length; i++) hts[i] = raw[i] / 32766f * sc.Y;
        terrain = new TerrainMesher(dev) { Resolution = res, Size = new Vector3(sc.X * (res - 1), sc.Y, sc.Z * (res - 1)), Heights = hts };
        if (hm.Has("m_Holes")) terrain.Holes = hm["m_Holes"].AsByteArray();
        terrainMat = new MaterialData { Shader = ShaderLab.ParseFile(System.IO.Path.Combine(bards, "Assets/Resources/BardsFlatTerrain.shader")), Name = "terrain", Version = 0, RenderQueue = 1900 };
        terrainMat.Props.SetVector("_BaseColor", new Vector4(0.55f, 0.68f, 0.38f, 1));
        objects.Clear();
        r.Lighting.ShadowDistance = 150;
        r.Lighting.ShadowResolution = 4096;
    }

    var view = new ViewSetup { Skybox = sky, Near = 0.3f, Far = 3000, FieldOfView = 60 };
    if (opt.Extra.ContainsKey("post"))
    {
        var ps = PostSettings.Default;
        ps.DofOn = true; ps.DofStart = 12; ps.DofEnd = 40; ps.DofMaxRadius = 1;
        ps.BloomOn = true; ps.BloomIntensity = 1; ps.BloomThreshold = 0.8f;
        ps.TonemapNeutral = true; ps.VignetteOn = true; ps.VignetteIntensity = 0.3f; ps.VignetteSmoothness = 0.4f;
        view.Post = ps;
    }
    var views = new[] { view };
    int frames = opt.Frames < 0 ? int.MaxValue : opt.Frames;
    bool quit = false;
    for (int frame = 0; frame < frames && !quit; frame++)
    {
        SDL_Event e;
        while (SDL_PollEvent(&e)) if (e.type == (uint)SDL_EventType.SDL_EVENT_QUIT) quit = true;
        dev.BeginFrame();
        float t = frame / 60f;
        r.Time = t;
        // camera: orbit, looking at the tower
        if (terrainMode)
        {
            var world = Matrix4x4.CreateTranslation(-1200, 0, -1200);
            var tpl = new DrawItem { Material = terrainMat, CastShadows = true, ReceiveShadows = true, RenderingLayerMask = 1 };
            var ceye = opt.Camera != null ? new Vector3(opt.Camera[0], opt.Camera[1], opt.Camera[2]) : new Vector3(0, 140, -420);
            float yaw = opt.Camera != null && opt.Camera.Length > 3 ? opt.Camera[3] : 0, pitch = opt.Camera != null && opt.Camera.Length > 4 ? opt.Camera[4] : 12;
            var cf = new Vector3(MathF.Sin(yaw * MathF.PI / 180) * MathF.Cos(pitch * MathF.PI / 180), -MathF.Sin(pitch * MathF.PI / 180), MathF.Cos(yaw * MathF.PI / 180) * MathF.Cos(pitch * MathF.PI / 180));
            SetCamera(view, ceye, cf, dev.Width / (float)dev.Height);
            terrain.AddDraws(r.Draws, tpl, world, ceye);
        }
        var eye = opt.Camera != null ? new Vector3(opt.Camera[0], opt.Camera[1], opt.Camera[2]) : new Vector3(MathF.Sin(0.7f + t * 0.2f) * 14, 6, -MathF.Cos(0.7f + t * 0.2f) * 14);
        var fwd = Vector3.Normalize(new Vector3(0, 2, 0) - eye);
        if (!terrainMode) SetCamera(view, eye, fwd, dev.Width / (float)dev.Height);
        foreach (var (world, mat) in objects)
        {
            Matrix4x4.Invert(world, out var inv);
            var (mn, mx) = Aabb(world);
            r.Draws.Add(new DrawItem { Mesh = cube, Material = mat, World = world, WorldInverse = inv, BoundsMin = mn, BoundsMax = mx, CastShadows = true, ReceiveShadows = true, RenderingLayerMask = 1 });
        }
        r.Render(views);
        string shot = null;
        for (int s = 0; s < opt.Shots.Count; s++) if (opt.ShotFrame(s) == frame) shot = opt.Shots[s].path;
        dev.EndFrame(shot);
        if (frame == 0) Log.Info($"draws {r.DrawCallsLastFrame}, shadow draws {r.ShadowDrawsLastFrame}");
    }
    cube.Dispose();
    terrain?.Dispose();
}

static (Vector3, Vector3) Aabb(Matrix4x4 m)
{
    Vector3 mn = new(float.MaxValue), mx = new(float.MinValue);
    for (int i = 0; i < 8; i++)
    {
        var p = Vector3.Transform(new Vector3((i & 1) != 0 ? 0.5f : -0.5f, (i & 2) != 0 ? 0.5f : -0.5f, (i & 4) != 0 ? 0.5f : -0.5f), m);
        mn = Vector3.Min(mn, p); mx = Vector3.Max(mx, p);
    }
    return (mn, mx);
}

// Unity conventions: world is left-handed (x right, y up, z forward); view space looks down -Z; GL projection.
static void SetCamera(ViewSetup v, Vector3 eye, Vector3 fwd, float aspect)
{
    var right = Vector3.Normalize(Vector3.Cross(Vector3.UnitY, fwd));
    var up = Vector3.Cross(fwd, right);
    v.View = new Matrix4x4(right.X, up.X, -fwd.X, 0, right.Y, up.Y, -fwd.Y, 0, right.Z, up.Z, -fwd.Z, 0,
        -Vector3.Dot(eye, right), -Vector3.Dot(eye, up), Vector3.Dot(eye, fwd), 1);
    float t = MathF.Tan(v.FieldOfView * MathF.PI / 360), n = v.Near, f = v.Far;
    v.Projection = new Matrix4x4(1 / (aspect * t), 0, 0, 0, 0, 1 / t, 0, 0, 0, 0, -(f + n) / (f - n), -1, 0, 0, -2 * f * n / (f - n), 0);
    v.Position = eye; v.Forward = fwd;
}
