using System.Numerics;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using Kettle.Platform;
using Kettle.Render;
using Kettle.Render.Import;
using SDL;

namespace Kettle.Checks;

/// <summary>What the renderer and the GPU device do when something goes wrong: an exception part-way through a frame, a
/// value no lens or texture can have, a damaged file, a resource let go while it is in use, a lost device. The next
/// frame must draw as if nothing had happened, and nothing may reach the driver that ends the process.</summary>
static unsafe class ReliabilityRenderChecks
{
    const int W = 320, H = 180;
    const BindingFlags Hidden = BindingFlags.NonPublic | BindingFlags.Public | BindingFlags.Static | BindingFlags.Instance;

    /// <summary>A script that draws a mesh and, when told to, does something bad in the middle of it.</summary>
    public sealed class Trouble : Behaviour, IDrawsMeshes
    {
        [NonSerialized] public Action<SceneRenderer> before, after;
        [NonSerialized] public MeshData mesh;
        void IDrawsMeshes.Draw(SceneRenderer renderer, in Matrix4x4 world)
        {
            before?.Invoke(renderer);
            if (mesh != null) renderer.DrawMesh(mesh, 0, world, Color.red, Color.black, 0, 0.5f, true, false);
            after?.Invoke(renderer);
        }
    }

    /// <summary>The same, among what faces the camera (gathered last).</summary>
    public sealed class FacingTrouble : Behaviour, IFacesView
    {
        [NonSerialized] public Action act;
        void IFacesView.Draw(SceneRenderer renderer, in Matrix4x4 world, Vector3 eye) => act?.Invoke();
    }

    sealed class BadOverlay : IOverlay
    {
        public bool InUpload, InDraw;
        public void Upload(GpuFrame frame) { if (InUpload) throw new Injected(); }
        public void Draw(GpuPass pass, int width, int height) { if (InDraw) throw new Injected(); }
    }

    sealed class Injected : Exception { public Injected() : base("thrown on purpose") { } }

    static Runtime Valley(out LiveScene scene)
    {
        var r = new Runtime { Deterministic = true };
        RenderModule.Register(r.Types);
        r.Types.Register(typeof(ReliabilityRenderChecks).Assembly);
        scene = r.Load(SceneFormat.Read(PostChecks.Valley(false), "valley"), "valley");
        r.Step();
        return r;
    }

    static SceneRenderer Renderer(string project = null)
    {
        var rr = RenderChecks.NewRenderer(W, H, project);
        rr.TemporalAntialiasing = false;
        return rr;
    }

    static MeshData Box(string name, int copies = 1)
    {
        var d = new MeshData(name);
        Fill(d, copies);
        return d;
    }

    static void Fill(MeshData d, int copies)
    {
        var cube = MeshData.Cube();
        d.Vertices.Clear(); d.Indices.Clear();
        for (int c = 0; c < copies; c++)
        {
            uint at = (uint)d.Vertices.Count;
            d.Vertices.AddRange(cube.Vertices);
            foreach (uint i in cube.Indices) d.Indices.Add(at + i);
        }
        d.Version++;
    }

    static int Off(byte[] a, byte[] b)
    {
        int n = 0;
        for (int i = 0; i < a.Length; i += 4) if (Math.Abs(a[i] - b[i]) + Math.Abs(a[i + 1] - b[i + 1]) + Math.Abs(a[i + 2] - b[i + 2]) > 6) n++;
        return n;
    }

    static Trouble AddTrouble(Runtime r, LiveScene scene, MeshData mesh)
    {
        var e = scene.Spawn("Trouble");
        e.transform.position = new Vector3(0, 1.5f, -4);
        var t = e.AddComponent<Trouble>();
        t.mesh = mesh;
        r.Step();
        return t;
    }

    [Check("reliability-render-throw", Order = 43)]
    static void ThrowInFrame()
    {
        using var rr = Renderer();
        var r = Valley(out var scene);
        var t = AddTrouble(r, scene, Box("box"));
        var facing = t.entity.AddComponent<FacingTrouble>();
        var overlay = new BadOverlay();
        rr.Overlay = overlay;
        r.Step();
        rr.RenderAndRead(scene);
        var good = rr.RenderAndRead(scene);

        void Fails(string what, Action set, Action clear)
        {
            var before = Leaks.Counts();
            set();
            for (int i = 0; i < 20; i++)
            {
                bool thrown = false;
                try { if (i % 2 == 0) rr.Render(scene); else rr.RenderAndRead(scene); }
                catch (Injected) { thrown = true; }
                Expect.That(thrown, $"{what}, frame {i}: its own exception comes out, not another's");
            }
            clear();
            Expect.Equal(0, Off(good, rr.RenderAndRead(scene)), $"{what}: the next frame's pixels that differ");
            string leaked = Leaks.Since(before);
            Expect.That(string.IsNullOrEmpty(leaked), $"{what}: 20 failed frames leave nothing behind: {leaked}");
        }
        void Boom(SceneRenderer _) => throw new Injected();
        Fails("a drawer", () => t.after = Boom, () => t.after = null);
        Fails("a drawer facing the camera", () => facing.act = () => throw new Injected(), () => facing.act = null);
        Fails("the overlay's upload", () => overlay.InUpload = true, () => overlay.InUpload = false);
        Fails("the overlay inside its pass", () => overlay.InDraw = true, () => overlay.InDraw = false);

        // in a camera that draws to a texture: the screen's next frame, and the texture's
        var cam = scene.Spawn("Second").AddComponent<Camera>();
        cam.transform.position = new Vector3(0, 1.7f, -10);
        var target = new RenderTexture(64, 64, 24) { name = "second" };
        cam.targetTexture = target;
        r.Step();
        rr.RenderAndRead(scene);
        good = rr.RenderAndRead(scene);
        var picture = rr.Read(target);
        Fails("a drawer, for a camera texture", () => t.after = Boom, () => t.after = null);
        Expect.Equal(0, Off(picture, rr.Read(target)), "the camera texture's pixels that differ");
        Note.Add("20 failed frames of each of five kinds; the next frame identical, nothing left behind");
    }

    [Check("reliability-gpu-frame", Order = 43)]
    static void DeviceFrame()
    {
        var device = RenderChecks.Device;
        var target = device.CreateTarget(8, 8, GpuFormat.Rgba8, sampled: true, name: "frame target");
        try
        {
            for (int i = 0; i < 10; i++)
            {
                var frame = device.BeginFrame();
                frame.BeginPass(new ColorTarget { Texture = target, Clear = new Vector4(1, 0, 0, 1) }, default);   // and never ended: its drawer threw
            }
            var next = device.BeginFrame();
            next.BeginPass(new ColorTarget { Texture = target, Clear = new Vector4(0, 1, 0, 1) }, default);
            next.EndPass();
            var px = device.EndFrameAndRead(target);
            Expect.That(px[0] == 0 && px[1] == 255, $"the frame after ten left open is drawn ({px[0]}, {px[1]})");
        }
        finally { target.Dispose(); }
    }

    [Check("reliability-gpu-disposed", Order = 43)]
    static void Disposed()
    {
        var device = RenderChecks.Device;
        var buffer = device.CreateBuffer(BufferUsage.Vertex, 64, "gone buffer");
        var target = device.CreateTarget(8, 8, GpuFormat.Rgba8, sampled: true, name: "still here");
        var gone = device.CreateTarget(8, 8, GpuFormat.Rgba8, sampled: true, name: "gone target");
        buffer.Dispose(); gone.Dispose();
        try
        {
            Expect.Throws<ObjectDisposedException>(() => device.BeginFrame().BeginPass(new ColorTarget { Texture = gone }, default), "a pass into a disposed target", "gone target");
            Expect.Throws<ObjectDisposedException>(() => device.BeginFrame().Upload<byte>(buffer, new byte[16]), "an upload to a disposed buffer");
            Expect.Throws<ObjectDisposedException>(() => device.BeginFrame().BeginPass(new ColorTarget { Texture = target }, default).BindVertices(buffer), "a disposed buffer bound");
            device.BeginFrame();
            device.EndFrameAndRead(target);
        }
        finally { target.Dispose(); }
    }

    [Check("reliability-render-mesh-edits", Order = 43)]
    static void MeshEdits()
    {
        using var rr = Renderer();
        var r = Valley(out var scene);
        var mesh = Box("edited");
        var t = AddTrouble(r, scene, mesh);
        rr.RenderAndRead(scene);
        var good = rr.RenderAndRead(scene);

        // grown after it was gathered: what the draw queued no longer fits the buffer
        t.after = _ => { t.after = null; Fill(mesh, 40); };
        mesh.Version++;
        rr.RenderAndRead(scene);
        Expect.Equal(0, Off(good, rr.RenderAndRead(scene)), "a mesh grown while the frame was gathered");
        // moved, the frame lost, then shrunk below the span that was queued
        t.after = _ => { t.after = null; throw new Injected(); };
        mesh.MarkVertices(mesh.Vertices.Count - 24, 24);
        try { rr.Render(scene); } catch (Injected) { }
        Fill(mesh, 1);
        Expect.Equal(0, Off(good, rr.RenderAndRead(scene)), "a mesh shrunk after a lost frame");
        // let go right after it was drawn
        t.after = x => { t.after = null; x.Forget(mesh); };
        rr.RenderAndRead(scene);
        Expect.Equal(0, Off(good, rr.RenderAndRead(scene)), "a mesh forgotten while the frame was gathered");
    }

    [Check("reliability-render-mesh-leak", Order = 43)]
    static void MeshLeak()
    {
        using var rr = Renderer();
        var r = Valley(out var scene);
        var t = AddTrouble(r, scene, Box("first"));
        rr.RenderAndRead(scene);
        long before = Leaks.Of("GPU buffer").Live;
        [MethodImpl(MethodImplOptions.NoInlining)] void Many() { for (int i = 0; i < 200; i++) { t.mesh = Box("one of many"); rr.Render(scene); } }
        Many();
        for (int i = 0; i < 12; i++) { GC.Collect(); GC.WaitForPendingFinalizers(); rr.Render(scene); }
        long grew = Leaks.Of("GPU buffer").Live - before;
        Expect.That(grew <= 8, $"200 meshes made one after another by a script leave {grew} buffers");
        Expect.That(rr.RenderAndRead(scene).Length > 0, "and the last is still drawn");
    }

    [Check("reliability-render-texture-swap", Order = 43)]
    static void TextureChanged()
    {
        using var rr = Renderer();
        var r = Valley(out var scene);
        var tex = new Texture2D(4, 4) { name = "swapped" };
        tex.SetPixels(Enumerable.Repeat(Color.green, 16).ToArray()); tex.Apply();
        var mat = new Material(Shader.Find("Kettle/Flat Lit")) { name = "swap" };
        mat.SetTexture("_BaseMap", tex);
        foreach (float x in new[] { -2f, 2f })
        {
            var e = scene.Spawn("Wall");
            e.transform.position = new Vector3(x, 0, -5);
            e.AddComponent<MeshFilter>().sharedMesh = FlatLitChecks.Wall();
            e.AddComponent<MeshRenderer>().sharedMaterial = mat;
            if (x < 0) AddTrouble(r, scene, null).before = _ => { tex.SetPixels(Enumerable.Repeat(Color.blue, 16).ToArray()); tex.Apply(); };
        }
        r.Step();
        for (int i = 0; i < 4; i++) rr.RenderAndRead(scene);   // it changes between the two walls that show it
    }

    [Check("reliability-render-lens", Order = 43)]
    static void Lens()
    {
        using var rr = Renderer();
        var r = Valley(out var scene);
        var cam = scene.Find("Camera").GetComponent<Camera>();
        var good = rr.RenderAndRead(scene);
        float nan = float.NaN;
        foreach (var (fov, near, far, ortho, size) in new[]
        {
            (0f, 0.1f, 400f, false, 5f), (-10f, 0.1f, 400f, false, 5f), (180f, 0.1f, 400f, false, 5f), (nan, 0.1f, 400f, false, 5f),
            (60f, 0f, 400f, false, 5f), (60f, -1f, 400f, false, 5f), (60f, 10f, 10f, false, 5f), (60f, 10f, 1f, false, 5f), (60f, nan, nan, false, 5f),
            (60f, 0.1f, 400f, true, 0f), (60f, 10f, 10f, true, 5f),
        })
        {
            (cam.fov, cam.near, cam.far, cam.orthographic, cam.orthographicSize) = (fov, near, far, ortho, size);
            try { rr.RenderAndRead(scene); }
            catch (Exception e) when (e is not CheckFailed) { throw new CheckFailed($"fov {fov}, near {near}, far {far}, orthographic {ortho} {size}: {e.GetType().Name}: {e.Message}"); }
        }
        (cam.fov, cam.near, cam.far, cam.orthographic, cam.orthographicSize) = (60, 0.1f, 400, false, 5);
        rr.RenderAndRead(scene);
        Expect.Equal(0, Off(good, rr.RenderAndRead(scene)), "the lens set right again");
    }

    [Check("reliability-render-target-size", Order = 43)]
    static void TargetSize()
    {
        using var rr = Renderer();
        var r = Valley(out var scene);
        rr.RenderAndRead(scene);
        var good = rr.RenderAndRead(scene);
        // refused before the GPU is asked (Metal ends the program)
        try { rr.Device.CreateTarget(GpuTexture.MaxSize + 1, 4, GpuFormat.Rgba8, sampled: true, name: "wide").Dispose(); throw new CheckFailed("a texture wider than any GPU takes was made"); }
        catch (InvalidOperationException e) { Expect.That(e.Message.Contains("more than a GPU takes"), "refused by Kettle: " + e.Message); }
        // a size the GPU can't make fails once, and the renderer goes on at one it can
        try { rr.Resize(40000, 40000); } catch (Exception e) when (e is InvalidOperationException or ArgumentException) { }
        rr.Resize(0, 0);
        rr.Resize(W, H);
        rr.RenderAndRead(scene);
        Expect.Equal(0, Off(good, rr.RenderAndRead(scene)), "after a size that can't be made");

        var cam = scene.Spawn("Second").AddComponent<Camera>();
        cam.targetTexture = new RenderTexture(40000, 40000, 24) { name = "too big" };
        r.Step();
        for (int i = 0; i < 3; i++) rr.RenderAndRead(scene);
        Expect.Equal(0, Off(good, rr.RenderAndRead(scene)), "with a camera texture that can't be made");
    }

    [Check("reliability-render-lod-null", Order = 43)]
    static void LodWithoutRenderers()
    {
        using var rr = Renderer();
        var r = Valley(out var scene);
        var group = scene.Spawn("Group").AddComponent<LODGroup>();
        // as the inspector leaves a level just added
        typeof(LODGroup).GetField("lods", Hidden).SetValue(group, new LOD[2]);
        r.Step();
        rr.RenderAndRead(scene);
    }

    [Check("reliability-particle-rate", Order = 43)]
    static void ParticleRate()
    {
        var r = Valley(out var scene);
        var ps = scene.Spawn("Fire").AddComponent<ParticleSystem>();
        r.Step();
        var emission = ps.emission;
        foreach (float rate in new[] { 1e12f, float.PositiveInfinity, float.NaN, 10f })
        {
            emission.rateOverTime = rate;
            var steps = Task.Run(() => { for (int i = 0; i < 5; i++) r.Step(); });
            Expect.That(steps.Wait(TimeSpan.FromSeconds(10)), $"a rate of {rate} a second doesn't hang the step");
        }
        Expect.That(ps.particleCount <= 1000, $"no more than it holds: {ps.particleCount}");
    }

    [Check("reliability-model-damaged", Order = 43)]
    static void DamagedModel()
    {
        var mesh = Box("box");
        mesh.SubMeshes.Add(new SubMesh { FirstIndex = 0, IndexCount = mesh.Indices.Count });
        var model = new ModelData();
        model.Meshes.Add(mesh);
        model.Nodes.Add(new ModelNode { Name = "root", Parent = -1, Mesh = 0, Local = Matrix4x4.Identity, Skin = -1 });
        var whole = ModelFormat.Write(model);
        ModelFormat.Read(whole, "whole");
        void Reads(byte[] bytes, string what)
        {
            try { ModelFormat.Read(bytes, "damaged"); }
            catch (Exception e) when (e is FormatException or IOException) { }
            catch (Exception e) { throw new CheckFailed($"{what}: {e.GetType().Name}: {e.Message}"); }
        }
        for (int n = 0; n < whole.Length; n += Math.Max(1, whole.Length / 400)) Reads(whole[..n], $"cut to {n} of {whole.Length} bytes");
        for (int at = 0; at + 4 <= whole.Length; at++)
            foreach (int v in new[] { -1, int.MaxValue, 0x7fffff })
            {
                var bad = (byte[])whole.Clone();
                BitConverter.TryWriteBytes(bad.AsSpan(at), v);
                Reads(bad, $"{v} written at {at}");
            }
        Expect.Throws<FormatException>(() => GltfImport.Import("glTF and then nothing like it"u8.ToArray(), "bad.glb"), "a file that isn't glTF");
        Expect.Throws<FormatException>(() => GltfImport.Import(System.Text.Encoding.UTF8.GetBytes("{\"asset\":{\"version\":\"2.0\"},\"nodes\":[{\"mesh\":7}],\"scenes\":[{\"nodes\":[0,9]}],\"scene\":0}"), "bad.gltf"), "a glTF naming what it hasn't got");
        foreach (var text in new[] { "", "{}", "{\"kettle\": 1}", "[]", "{" }) MaterialIs(text);

        static void MaterialIs(string text)
        {
            bool isOne;
            try { isOne = MaterialFile.Is(System.Text.Encoding.UTF8.GetBytes(text)); }
            catch (Exception e) { throw new CheckFailed($"material '{text}': {e.GetType().Name}"); }
            Expect.That(!isOne, $"'{text}' isn't a material");
        }
    }

    [Check("reliability-text-input", Order = 43)]
    static void LongText()
    {
        var device = RenderChecks.Device;
        var type = typeof(GpuDevice).Assembly.GetType("Kettle.Platform.TextInput");
        var begin = type.GetMethod("BeginFrame", Hidden);
        var handler = type.GetMethod("Event", Hidden);
        begin?.Invoke(null, null);
        var text = Marshal.StringToCoTaskMemUTF8(string.Concat(Enumerable.Repeat("é日😀abc", 30)));
        try
        {
            SDL_Event e = default;
            e.text.type = SDL_EventType.SDL_EVENT_TEXT_INPUT;
            e.text.text = (byte*)text;
            for (int i = 0; i < 6; i++)
                try { handler.Invoke(null, [Pointer.Box(&e, typeof(SDL_Event*))]); }
                catch (TargetInvocationException x) { throw new CheckFailed($"text {i}: {x.InnerException.GetType().Name}: {x.InnerException.Message}"); }
        }
        finally { Marshal.FreeCoTaskMem(text); begin?.Invoke(null, null); }
    }

    /// <summary>The folder picker's callback throwing: an exception can't cross SDL's code (it ends the process), so it
    /// comes out of the next Pump.</summary>
    [Check("reliability-folder-callback", Order = 43)]
    static void FolderCallback()
    {
        var device = RenderChecks.Device;
        var method = typeof(GpuDevice).GetMethod("FolderChosen", Hidden);
        var call = (delegate* unmanaged[Cdecl]<IntPtr, byte**, int, void>)method.MethodHandle.GetFunctionPointer();
        Action<string> chosen = _ => throw new Injected();
        call(GCHandle.ToIntPtr(GCHandle.Alloc(chosen)), null, 0);
        Expect.Throws<Injected>(() => device.Pump(), "the next Pump throws it");
        device.Pump();
    }

    /// <summary>Two controllers, the one in use unplugged: the other takes over.</summary>
    [Check("reliability-gamepad-unplugged", Order = 43)]
    static void GamepadUnplugged()
    {
        var device = RenderChecks.Device;
        var virtuals = new List<SDL_JoystickID>();
        Gamepad.Start();
        if (!SDL3.SDL_WasInit(SDL_InitFlags.SDL_INIT_GAMEPAD).HasFlag(SDL_InitFlags.SDL_INIT_GAMEPAD)) throw new SkipCheck("no gamepad subsystem here");
        var name = Marshal.StringToCoTaskMemUTF8("Kettle check pad");
        try
        {
            for (int i = 0; i < 2; i++)
            {
                SDL_VirtualJoystickDesc desc = default;
                desc.version = (uint)sizeof(SDL_VirtualJoystickDesc);
                desc.type = (ushort)SDL_JoystickType.SDL_JOYSTICK_TYPE_GAMEPAD;
                desc.naxes = 6; desc.nbuttons = 15;
                desc.name = (byte*)name;
                var id = SDL3.SDL_AttachVirtualJoystick(&desc);
                if (id == 0) throw new SkipCheck("no virtual controllers here: " + SDL3.SDL_GetError());
                virtuals.Add(id);
            }
            device.Pump();
            Expect.That(Gamepad.Connected, "a controller is in use");
            var used = (SDL_JoystickID)typeof(Gamepad).GetField("padId", Hidden).GetValue(null);
            if (!virtuals.Remove(used)) throw new SkipCheck("a real controller is plugged in");
            SDL3.SDL_DetachVirtualJoystick(used);
            for (int i = 0; i < 3; i++) device.Pump();
            Expect.That(Gamepad.Connected, "the other controller takes over");
            Expect.That(!Gamepad.Down(Gamepad.Button.South), "and is read");
        }
        finally
        {
            foreach (var id in virtuals) SDL3.SDL_DetachVirtualJoystick(id);
            for (int i = 0; i < 2; i++) device.Pump();
            typeof(Gamepad).GetMethod("Stop", Hidden)?.Invoke(null, null);
            Marshal.FreeCoTaskMem(name);
        }
    }

    /// <summary>A frame that throws between a headset's two eyes: the next ones reach it again.</summary>
    [Check("reliability-xr-throw", Order = 85)]
    static void XrThrow()
    {
        var r = Valley(out var scene);
        var rig = Kettle.XR.XrModule.Register(r);
        scene.Spawn("XR Origin").AddComponent<Kettle.XR.XrOrigin>();
        var t = AddTrouble(r, scene, Box("box"));
        using var rr = RenderChecks.NewRenderer(XrMock.EyeSize, XrMock.EyeSize);
        XrMock.Reset();
        var session = Kettle.Platform.Xr.XrSession.Create(rr.Device, XrMock.Api(), XrMock.SystemId, XrMock.Hooks(rr.Device), _ => { });
        try
        {
            rig.Session = session;
            void Frame() { rig.BeforeFrame(); r.Step(); rig.RenderEyes(rr, scene); }
            for (int i = 0; i < 20; i++) Frame();
            Expect.That(XrMock.Errors == 0 && session.FramesSubmitted > 0, "frames reach the headset: " + XrMock.FirstError);
            int eye = 0;
            t.after = _ => { if (++eye == 2) throw new Injected(); };
            Expect.Throws<Injected>(Frame, "the second eye's drawer");
            t.after = null;
            long before = session.FramesSubmitted;
            for (int i = 0; i < 5; i++) Frame();
            Expect.That(XrMock.Errors == 0, "the frame loop still follows OpenXR's order: " + XrMock.FirstError);
            Expect.Equal(before + 5, session.FramesSubmitted, "every later frame reaches it");
        }
        finally { rig.Session = null; session.Dispose(); XrMock.DisposeImages(); }
    }

    [Check("reliability-detail-broken", Order = 43)]
    static void BrokenDetail()
    {
        string project = Paths.Scratch("broken-detail");
        string folder = Path.Combine(project, "shaders", "details");
        Directory.CreateDirectory(folder);
        File.WriteAllText(Path.Combine(folder, "Broken.json"), "{\"extends\": \"Kettle/Flat Lit\", \"on\": {\"float\": \"_Broken\"}}");
        File.WriteAllText(Path.Combine(folder, "Broken.hlsli"), "void Detail(inout DetailSurface s) { s.albedo *= 0.5; }");
        ExpectLog.Error("surface detail Broken");
        // its program is there and the driver refuses it
        var cache = new Pipeline.ContentCache(Path.Combine(Paths.Engine, ".artifacts", "shader-cache"));
        var library = Pipeline.Shaders.ShaderCompiler.Library(Paths.Engine, RenderChecks.Device.Bytecode, cache);
        using var rr = new SceneRenderer(RenderChecks.Device, (name, stage) => name.Contains('+') ? new byte[64] : library(name, stage), W, H) { ContentRoot = project };
        rr.TemporalAntialiasing = false;
        var r = Valley(out var scene);
        var mat = new Material(Shader.Find("Kettle/Flat Lit")) { name = "broken" };
        mat.SetFloat("_Broken", 1);
        var wall = scene.Spawn("Wall");
        wall.AddComponent<MeshFilter>().sharedMesh = FlatLitChecks.Wall();
        wall.AddComponent<MeshRenderer>().sharedMaterial = mat;
        r.Step();
        for (int i = 0; i < 3; i++) rr.RenderAndRead(scene);
    }

    [DllImport("d3d12.dll")] static extern int D3D12CreateDevice(IntPtr adapter, int minimumFeatureLevel, Guid* riid, IntPtr* device);
    [DllImport("dxgi.dll")] static extern int CreateDXGIFactory1(Guid* riid, IntPtr* factory);

    /// <summary>The GPU device removed under the renderer (a driver update or reset, a laptop switching GPUs): each
    /// frame says so in an exception, nothing ends the process, everything can be let go, and a new device works.</summary>
    [Check("reliability-device-lost", Order = 99, Slow = true)]
    static void DeviceLost()
    {
        if (!OperatingSystem.IsWindows() || RenderChecks.Device.Bytecode != ShaderBytecode.Dxil) throw new SkipCheck("needs Direct3D 12");
        var rr = Renderer();
        var r = Valley(out var scene);
        rr.RenderAndRead(scene);
        Expect.That(Remove(), "SDL's device found and removed");
        int threw = 0;
        string said = null;
        for (int i = 0; i < 5; i++)
        {
            try { if (i % 2 == 0) rr.RenderAndRead(scene); else rr.Render(scene); }
            catch (InvalidOperationException e) { threw++; said = e.Message; }
        }
        Expect.Equal(5, threw, "frames that say the device is lost");
        Expect.That(said.Contains("device removed"), $"it says so: {said}");
        rr.Dispose();
        RenderChecks.AfterFault(new InvalidOperationException("removed on purpose"));
        using var again = Renderer();
        Expect.That(again.RenderAndRead(scene).Any(b => b != 0), "a new device draws");
        Note.Add($"said: {said}");
    }

    static bool Remove()
    {
        IntPtr factory, adapter, device, device5;
        Guid factoryId = new("c1b6694f-ff09-44a9-b03c-77900a0a1d17"), adapterId = new("29038f61-3839-4626-91fd-086879011a05");   // IDXGIFactory6, IDXGIAdapter1
        Guid deviceId = new("189819f1-1db6-4b57-be54-1821339b85f7"), device5Id = new("8b4f173b-2fea-4b80-8f58-4307191ab95d");
        if (CreateDXGIFactory1(&factoryId, &factory) < 0) return false;
        // the fast adapter first, as SDL picks it; D3D12CreateDevice gives the device the process already has there
        int hr = ((delegate* unmanaged[Stdcall]<IntPtr, uint, int, Guid*, IntPtr*, int>)(*(void***)factory)[29])(factory, 0, 2, &adapterId, &adapter);
        Marshal.Release(factory);
        if (hr < 0) return false;
        hr = D3D12CreateDevice(adapter, 0xb000, &deviceId, &device);
        Marshal.Release(adapter);
        if (hr < 0) return false;
        hr = Marshal.QueryInterface(device, in device5Id, out device5);
        Marshal.Release(device);
        if (hr < 0) return false;
        ((delegate* unmanaged[Stdcall]<IntPtr, void>)(*(void***)device5)[58])(device5);   // ID3D12Device5::RemoveDevice
        Marshal.Release(device5);
        return true;
    }
}
