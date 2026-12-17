using System;
using System.Collections.Generic;
using System.Numerics;
using Kettle;
using Kettle.Render;
using Kettle.Shaders;
using SDL;
using static SDL.SDL3;

// BuiltinShaderPreview: Kettle's stand-ins for Unity's built-in / URP shaders on a few shapes —
// URP Lit (matte, metallic, smooth, transparent), Standard, URP Unlit, Particles/Unlit (vertex
// colour, alpha blended), Sprites/Default and UI/Default quads and the error shader, under Skybox/Procedural, with cascaded shadows
// and one point light.
// dotnet run --project tools/BuiltinShaderPreview -- --headless --frames 3 --shot docs/status/builtin-shaders.png [--camera x,y,z] [--target x,y,z] [--sun degrees]
unsafe
{
    var opt = EngineOptions.Parse(args);
    Log.Open("logs");
    using var dev = new GpuDevice(opt.Headless, opt.Width, opt.Height, "Kettle built-in shaders");
    using var compiler = new ShaderCompiler(new ShaderCompilerOptions());
    using var r = new SceneRenderer(dev, compiler);

    var lit = BuiltinShaderLibrary.Find("Universal Render Pipeline/Lit");
    var standard = BuiltinShaderLibrary.Find("Standard");
    var unlit = BuiltinShaderLibrary.Find("Universal Render Pipeline/Unlit");
    var particles = BuiltinShaderLibrary.Find("Universal Render Pipeline/Particles/Unlit");
    var sprites = BuiltinShaderLibrary.Find("Sprites/Default");
    var skyShader = BuiltinShaderLibrary.ForBuiltinShader(106);

    MaterialData Lit(Vector4 color, float smoothness = 0.3f, float metallic = 0)
    {
        var m = new MaterialData { Shader = lit, Name = "lit", Version = 0 };
        m.Props.SetVector("_BaseColor", color);
        m.Props.SetVector("_Smoothness", new Vector4(smoothness, 0, 0, 0));
        m.Props.SetVector("_Metallic", new Vector4(metallic, 0, 0, 0));
        return m;
    }
    // URP Lit, transparent the way Bards' runtime materials set it up.
    var glass = Lit(new Vector4(0.2f, 0.6f, 1.0f, 0.35f), 0.9f);
    glass.Props.SetVector("_Surface", new Vector4(1, 0, 0, 0));
    glass.Props.SetVector("_SrcBlend", new Vector4(5, 0, 0, 0));   // SrcAlpha
    glass.Props.SetVector("_DstBlend", new Vector4(10, 0, 0, 0));  // OneMinusSrcAlpha
    glass.Props.SetVector("_ZWrite", new Vector4(0, 0, 0, 0));
    glass.Keywords.Add("_SURFACE_TYPE_TRANSPARENT");
    glass.RenderQueue = 3000;

    var std = new MaterialData { Shader = standard, Name = "standard", Version = 0 };
    std.Props.SetVector("_Color", new Vector4(0.9f, 0.7f, 0.2f, 1));
    std.Props.SetVector("_Glossiness", new Vector4(0.7f, 0, 0, 0));
    std.Props.SetVector("_Metallic", new Vector4(1, 0, 0, 0));

    var unl = new MaterialData { Shader = unlit, Name = "unlit", Version = 0 };
    unl.Props.SetVector("_BaseColor", new Vector4(1.0f, 0.35f, 0.6f, 1));

    var puff = new MaterialData { Shader = particles, Name = "particles", Version = 0, RenderQueue = 3000 };
    puff.Props.SetVector("_Surface", new Vector4(1, 0, 0, 0));
    puff.Props.SetVector("_SrcBlend", new Vector4(5, 0, 0, 0));
    puff.Props.SetVector("_DstBlend", new Vector4(10, 0, 0, 0));
    puff.Props.SetVector("_ZWrite", new Vector4(0, 0, 0, 0));
    puff.Props.SetVector("_Cull", new Vector4(0, 0, 0, 0));
    puff.Keywords.Add("_SURFACE_TYPE_TRANSPARENT");

    var sprite = new MaterialData { Shader = sprites, Name = "sprite", Version = 0, RenderQueue = 3000 };
    sprite.Props.SetVector("_Color", new Vector4(0.3f, 1.0f, 0.4f, 0.6f));

    var ui = new MaterialData { Shader = BuiltinShaderLibrary.Find("UI/Default"), Name = "ui", Version = 0, RenderQueue = 3000 };
    ui.Props.SetVector("_Color", new Vector4(1.0f, 1.0f, 1.0f, 0.8f));
    var error = new MaterialData { Shader = BuiltinShaderLibrary.ErrorShader, Name = "error", Version = 0 };

    var sky = new MaterialData { Shader = skyShader, Name = "sky", Version = 0, RenderQueue = 1000 };
    // Bards' Assets/World/Generated/Sky.mat
    sky.Keywords.Add("_SUNDISK_HIGH_QUALITY");
    sky.Props.SetVector("_AtmosphereThickness", new Vector4(0.8f, 0, 0, 0));
    sky.Props.SetVector("_Exposure", new Vector4(1.2f, 0, 0, 0));
    sky.Props.SetVector("_SunSize", new Vector4(0.04f, 0, 0, 0));
    sky.Props.SetVector("_SunSizeConvergence", new Vector4(5, 0, 0, 0));
    sky.Props.SetVector("_GroundColor", new Vector4(0.54f, 0.66f, 0.79f, 1));
    sky.Props.SetVector("_SkyTint", new Vector4(0.27f, 0.48f, 0.81f, 1));

    var cube = Cube(dev);
    var sphere = Sphere(dev, 32, 16);
    var quad = Quad(dev);

    var objects = new List<(GpuMesh mesh, Matrix4x4 world, MaterialData mat, bool shadows)>
    {
        (cube, Matrix4x4.CreateScale(40, 1, 40) * Matrix4x4.CreateTranslation(0, -0.5f, 0), Lit(new Vector4(0.5f, 0.5f, 0.5f, 1), 0.1f), true),
        (cube, Matrix4x4.CreateScale(1.5f) * Matrix4x4.CreateRotationY(0.5f) * Matrix4x4.CreateTranslation(-4.5f, 0.75f, 0), Lit(new Vector4(0.8f, 0.25f, 0.2f, 1)), true),
        (sphere, Matrix4x4.CreateScale(1.6f) * Matrix4x4.CreateTranslation(-2.2f, 0.8f, 0), Lit(new Vector4(0.95f, 0.95f, 0.95f, 1), 0.85f, 1), true),
        (sphere, Matrix4x4.CreateScale(1.6f) * Matrix4x4.CreateTranslation(0, 0.8f, 0), Lit(new Vector4(0.2f, 0.45f, 0.85f, 1), 0.6f), true),
        (sphere, Matrix4x4.CreateScale(1.6f) * Matrix4x4.CreateTranslation(2.2f, 0.8f, 0), std, true),
        (cube, Matrix4x4.CreateScale(1.4f) * Matrix4x4.CreateRotationY(0.3f) * Matrix4x4.CreateTranslation(4.5f, 0.7f, 0), unl, true),
        (cube, Matrix4x4.CreateScale(1.6f, 2.2f, 1.6f) * Matrix4x4.CreateTranslation(-1.1f, 1.1f, -3f), glass, false),
        (quad, Matrix4x4.CreateScale(2.0f) * Matrix4x4.CreateTranslation(2.4f, 1.6f, -3.2f), puff, false),
        (quad, Matrix4x4.CreateScale(1.6f) * Matrix4x4.CreateTranslation(4.6f, 2.4f, -1.5f), sprite, false),
        (cube, Matrix4x4.CreateScale(1, 3, 1) * Matrix4x4.CreateTranslation(0, 1.5f, 3.5f), Lit(new Vector4(0.7f, 0.65f, 0.55f, 1)), true),
        (quad, Matrix4x4.CreateScale(1.4f) * Matrix4x4.CreateTranslation(-4.4f, 2.6f, -1.5f), ui, false),
        (cube, Matrix4x4.CreateScale(0.6f) * Matrix4x4.CreateTranslation(-3.2f, 0.3f, -2.2f), error, true),
    };

    r.GlobalKeywords.Add("_MAIN_LIGHT_SHADOWS_CASCADE");
    r.GlobalKeywords.Add("_SHADOWS_SOFT");
    r.GlobalKeywords.Add("_ADDITIONAL_LIGHTS");
    r.GlobalKeywordsChanged();
    float sunPitch = opt.Extra.TryGetValue("sun", out var sp) ? float.Parse(sp, System.Globalization.CultureInfo.InvariantCulture) : 50;
    var sun = Vector3.Normalize(new Vector3(-0.6f * MathF.Cos(sunPitch * MathF.PI / 180), -MathF.Sin(sunPitch * MathF.PI / 180), 0.8f * MathF.Cos(sunPitch * MathF.PI / 180)));
    r.Lighting.HasMainLight = true;
    r.Lighting.MainLightDirection = sun;
    r.Lighting.MainLightColor = new Vector4(1.1f, 1.0f, 0.9f, 1);
    r.Lighting.ShadowDistance = 40;
    r.Lighting.ShadowResolution = 2048;
    r.Lighting.AmbientSky = new Vector4(0.35f, 0.42f, 0.55f, 1);
    r.Lighting.AmbientEquator = new Vector4(0.3f, 0.3f, 0.3f, 1);
    r.Lighting.AmbientGround = new Vector4(0.2f, 0.18f, 0.15f, 1);
    r.Lighting.AdditionalLights.Add(new PunctualLight { Position = new Vector3(4.5f, 1.2f, 2.2f), Color = new Vector4(3, 1.2f, 0.3f, 1), Range = 6 });

    var view = new ViewSetup { Skybox = sky, Near = 0.3f, Far = 1000, FieldOfView = 55 };
    var views = new[] { view };
    int frames = opt.Frames < 0 ? int.MaxValue : opt.Frames;
    bool quit = false;
    for (int frame = 0; frame < frames && !quit; frame++)
    {
        SDL_Event e;
        while (SDL_PollEvent(&e)) if (e.type == (uint)SDL_EventType.SDL_EVENT_QUIT) quit = true;
        dev.BeginFrame();
        r.Time = frame / 60f;
        var eye = opt.Camera != null ? new Vector3(opt.Camera[0], opt.Camera[1], opt.Camera[2]) : new Vector3(1.5f, 4.5f, -11);
        var target = new Vector3(0, 1.2f, 0);
        if (opt.Extra.TryGetValue("target", out var ts))
        {
            var tp = ts.Split(',');
            target = new Vector3(float.Parse(tp[0], System.Globalization.CultureInfo.InvariantCulture), float.Parse(tp[1], System.Globalization.CultureInfo.InvariantCulture), float.Parse(tp[2], System.Globalization.CultureInfo.InvariantCulture));
        }
        SetCamera(view, eye, Vector3.Normalize(target - eye), dev.Width / (float)dev.Height);
        foreach (var (mesh, world, mat, shadows) in objects)
        {
            Matrix4x4.Invert(world, out var inv);
            var (mn, mx) = Aabb(world);
            r.Draws.Add(new DrawItem { Mesh = mesh, Material = mat, World = world, WorldInverse = inv, BoundsMin = mn, BoundsMax = mx, CastShadows = shadows, ReceiveShadows = true, RenderingLayerMask = 1 });
        }
        r.Render(views);
        string shot = null;
        for (int s = 0; s < opt.Shots.Count; s++) if (opt.ShotFrame(s) == frame) shot = opt.Shots[s].path;
        dev.EndFrame(shot);
        if (frame == 0) Log.Info($"draws {r.DrawCallsLastFrame}, shadow draws {r.ShadowDrawsLastFrame}");
    }
    cube.Dispose(); sphere.Dispose(); quad.Dispose();
}

static GpuMesh Cube(GpuDevice dev)
{
    var mesh = new GpuMesh();
    var verts = new MeshVertex[24]; var idx = new int[36];
    Vector3[] n = { new(1, 0, 0), new(-1, 0, 0), new(0, 1, 0), new(0, -1, 0), new(0, 0, 1), new(0, 0, -1) };
    for (int f = 0; f < 6; f++)
    {
        Vector3 N = n[f], U = MathF.Abs(N.Y) > 0.5f ? new Vector3(1, 0, 0) : new Vector3(0, 1, 0), R = Vector3.Cross(N, U);
        Vector3[] p = { N - R - U, N - R + U, N + R + U, N + R - U };
        for (int k = 0; k < 4; k++)
            verts[f * 4 + k] = new MeshVertex { Px = p[k].X * 0.5f, Py = p[k].Y * 0.5f, Pz = p[k].Z * 0.5f, Nx = N.X, Ny = N.Y, Nz = N.Z, Tx = R.X, Ty = R.Y, Tz = R.Z, Tw = 1, R = 1, G = 1, B = 1, A = 1, U0 = k >= 2 ? 1 : 0, V0 = k == 1 || k == 2 ? 1 : 0 };
        int b = f * 4;
        new[] { b, b + 1, b + 2, b, b + 2, b + 3 }.CopyTo(idx, f * 6);
    }
    mesh.Upload(dev, verts, idx);
    mesh.SubMeshes = new[] { new SubMeshRange { IndexCount = 36 } };
    return mesh;
}

// Unit-diameter UV sphere, clockwise from outside (Unity front faces).
static GpuMesh Sphere(GpuDevice dev, int segments, int rings)
{
    var verts = new List<MeshVertex>(); var idx = new List<int>();
    for (int y = 0; y <= rings; y++)
        for (int x = 0; x <= segments; x++)
        {
            float v = y / (float)rings, u = x / (float)segments;
            float theta = v * MathF.PI, phi = u * MathF.PI * 2;
            var N = new Vector3(MathF.Sin(theta) * MathF.Cos(phi), MathF.Cos(theta), MathF.Sin(theta) * MathF.Sin(phi));
            var T = new Vector3(-MathF.Sin(phi), 0, MathF.Cos(phi));
            verts.Add(new MeshVertex { Px = N.X * 0.5f, Py = N.Y * 0.5f, Pz = N.Z * 0.5f, Nx = N.X, Ny = N.Y, Nz = N.Z, Tx = T.X, Ty = T.Y, Tz = T.Z, Tw = 1, R = 1, G = 1, B = 1, A = 1, U0 = u, V0 = 1 - v });
        }
    for (int y = 0; y < rings; y++)
        for (int x = 0; x < segments; x++)
        {
            int a = y * (segments + 1) + x, b = a + segments + 1;
            idx.AddRange(new[] { a, a + 1, b, a + 1, b + 1, b });
        }
    var mesh = new GpuMesh();
    mesh.Upload(dev, verts.ToArray(), idx.ToArray());
    mesh.SubMeshes = new[] { new SubMeshRange { IndexCount = idx.Count } };
    return mesh;
}

// Unit quad in XY facing -Z (toward a camera at -Z), vertex colours fading to transparent at the top.
static GpuMesh Quad(GpuDevice dev)
{
    var verts = new MeshVertex[4];
    for (int k = 0; k < 4; k++)
    {
        float x = (k == 1 || k == 2) ? 0.5f : -0.5f, y = k >= 2 ? 0.5f : -0.5f;
        verts[k] = new MeshVertex { Px = x, Py = y, Nz = -1, Tx = 1, Tw = 1, R = 1, G = 0.85f, B = 0.4f, A = y > 0 ? 0.15f : 0.9f, U0 = x + 0.5f, V0 = y + 0.5f };
    }
    var mesh = new GpuMesh();
    mesh.Upload(dev, verts, new[] { 0, 3, 2, 0, 2, 1 });
    mesh.SubMeshes = new[] { new SubMeshRange { IndexCount = 6 } };
    return mesh;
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

// Unity conventions: left-handed world (x right, y up, z forward); view space looks down -Z; GL projection.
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
