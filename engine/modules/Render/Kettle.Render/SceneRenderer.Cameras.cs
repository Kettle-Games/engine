using System.Numerics;
using Kettle.Platform;

namespace Kettle.Render;

// Unity's camera features: which camera draws the screen, overlay cameras stacked on it, layers, and cameras that
// draw into a RenderTexture (through a renderer of the camera's own, then copied into the texture's own picture)
public sealed partial class SceneRenderer
{
    [ThreadStatic] static bool makingTextureRenderer;
    bool forTexture;            // this renderer draws one camera into a RenderTexture
    /// <summary>Set once, just after construction: the frame's passes (built in the constructor) change, since
    /// the post pass then reads the depth (a see-through background's alpha).</summary>
    bool ForTexture { init { forTexture = value; builtBloom = -1; } }
    Camera forcedCamera;        // that camera
    int gatherMask = -1;        // the layers the camera being gathered for sees
    bool drawsOnly;             // gathering for an overlay: renderers only (the base camera has the lights)
    int baseMask = -1;          // the layers the base camera saw, whose lines it has drawn
    int gatherOrder;            // the sorting order of the renderer being gathered
    // the renderers gathered for the camera and their draws, to tell which are in view (Renderer.isVisible)
    readonly List<(Renderer renderer, int first, int end)> gathered = new();
    readonly Plane[] viewPlanes = new Plane[6];
    // a renderer per camera that draws into textures, not per texture: Bards' caravan screen draws ~40 cached slot
    // pictures with one studio camera, and a renderer each was ~120 MB of pipelines and targets on lavapipe (4.8 GB).
    // Each texture keeps its own picture, copied from the camera's renderer after it drew.
    readonly Dictionary<Camera, (SceneRenderer renderer, RenderTexture last)> cameraRenderers = new();
    readonly Dictionary<RenderTexture, GpuTexture> texturePictures = new();
    readonly List<RenderTexture> releasedTextures = new();
    readonly List<Camera> goneCameras = new();
    GpuPipeline copyOutPipeline;

    /// <summary>How many renderers draw cameras into textures, and how many textures have pictures (checks).</summary>
    public int TextureRenderers => cameraRenderers.Count;
    public int TexturePictures => texturePictures.Count;
    /// <summary>GPU copies this renderer keeps of scripts' Texture2Ds (as colour and as data): checks.</summary>
    public int ScriptTextureCopies => madeTextures.Count + linearTextures.Count;

    /// <summary>How much of the depth range an overlay camera's draws are squeezed into, in front of the base
    /// camera's: Unity clears depth between them.</summary>
    const float OverlayDepth = 1e-3f;

    /// <summary>The camera that draws the screen (the highest depth that is neither an overlay nor drawing into a
    /// texture), then the overlays stacked on it, into <see cref="drawnCameras"/>.</summary>
    Camera PickCameras()
    {
        drawnCameras.Clear();
        Camera cam = forcedCamera;
        if (cam == null)
            for (int i = 0; i < cameras.Count; i++)
            {
                var c = cameras[i];
                if (c.targetTexture != null || c.IsOverlay) continue;
                if (cam == null || c.depth >= cam.depth) cam = c;
            }
        if (cam == null) return null;
        drawnCameras.Add(cam);
        if (cam.Data is { cameraStack: { } stack })
            for (int i = 0; i < stack.Count; i++)
            {
                var o = stack[i];
                if (o == null || o.isDestroyed || !o.enabled || !o.entity.activeInHierarchy || !o.IsOverlay || drawnCameras.Contains(o)) continue;
                drawnCameras.Add(o);
            }
        return cam;
    }

    /// <summary>Stamps each gathered renderer that has a draw inside the view (lines, particles and sprites count as
    /// in view: their shapes are made later).</summary>
    void MarkVisible(in Matrix4x4 vp)
    {
        GeometryUtility.CalculateFrustumPlanes(vp, viewPlanes, glDepth: false);
        long now = Time.frameCount;
        for (int g = 0; g < gathered.Count; g++)
        {
            var (r, first, end) = gathered[g];
            bool seen = first == end;
            for (int i = first; i < end && !seen; i++)
            {
                var s = draws[i].Sphere;
                seen = true;
                for (int p = 0; p < 6 && seen; p++) seen = Plane.DotCoordinate(viewPlanes[p], new Vector3(s.X, s.Y, s.Z)) >= -s.W;
            }
            if (seen) r.visibleFrame = now;
        }
        // each draw so far (the main camera's; overlays come after) against the view: what's wholly outside is skipped
        if (!FrustumCulling) return;
        for (int i = 0; i < drawCount; i++)
        {
            var s = draws[i].Sphere;
            bool inside = true;
            for (int p = 0; p < 6 && inside; p++) inside = Plane.DotCoordinate(viewPlanes[p], new Vector3(s.X, s.Y, s.Z)) >= -s.W;
            draws[i].OutOfView = !inside;
        }
    }

    // The scene given is drawn with DontDestroyOnLoad's objects (the runtime's persistent scene), as Unity draws them.
    // Other scenes the runtime holds aren't: checks and the editor keep several side by side, and Bards loads none
    // additively.
    static LiveScene PersistentOf(LiveScene scene)
    {
        var r = scene.runtime;
        if (r == null || r.IsPersistent(scene)) return null;
        for (int k = 0; k < r.Scenes.Count; k++) if (r.IsPersistent(r.Scenes[k])) return r.Scenes[k];
        return null;
    }

    void FindCamerasIn(LiveScene scene)
    {
        for (int i = 0; i < scene.roots.Count; i++) FindCameras(scene.roots[i]);
        if (PersistentOf(scene) is { } kept) for (int i = 0; i < kept.roots.Count; i++) FindCameras(kept.roots[i]);
    }

    void GatherIn(LiveScene scene)
    {
        for (int i = 0; i < scene.roots.Count; i++) Gather(scene.roots[i], Matrix4x4.Identity);
        if (PersistentOf(scene) is { } kept) for (int i = 0; i < kept.roots.Count; i++) Gather(kept.roots[i], Matrix4x4.Identity);
    }

    /// <summary>An overlay camera's renderers, from its own view, nearer than everything the base camera drew.</summary>
    void AddOverlay(LiveScene scene, Camera overlay)
    {
        int first = drawCount, firstFacing = facing.Count, firstGlass = glassLineCount;
        baseMask = drawnCameras[0].cullingMask;
        gatherMask = overlay.cullingMask; drawsOnly = true;
        GatherIn(scene);
        DrawQueued(overlay);
        gatherMask = -1; drawsOnly = false;
        var world = overlay.transform.localToWorldMatrix;
        // its lines, built for its own eye (they're gathered after the base camera's were built)
        for (int i = firstFacing; i < facing.Count; i++) facing[i].what.Draw(this, facing[i].world, world.Translation);
        for (int i = 0; i < gathered.Count; i++) if (gathered[i].first >= first) gathered[i].renderer.visibleFrame = Time.frameCount;
        Matrix4x4.Invert(Matrix4x4.CreateFromQuaternion(Quaternion.CreateFromRotationMatrix(Normalized(world))) * Matrix4x4.CreateTranslation(world.Translation), out var view);
        var proj = overlay.Projection((float)Width / Height, FramedAspect);
        for (int i = firstGlass; i < glassLineCount; i++) glassLines[i].ViewProjection = view * proj;   // its glass wedges, from its view
        proj.M13 *= OverlayDepth; proj.M23 *= OverlayDepth; proj.M33 *= OverlayDepth; proj.M43 *= OverlayDepth;
        var vp = view * Jitter(proj);
        for (int i = first; i < drawCount; i++) { draws[i].Object.ViewProjection = vp; draws[i].CastsShadows = false; }
    }

    /// <summary>Each camera with a target texture draws into it, before the screen's frame.</summary>
    void DrawTextures(LiveScene scene)
    {
        // textures let go since last frame, and cameras gone
        foreach (var (t, _) in texturePictures) if (!t.created) releasedTextures.Add(t);
        for (int i = 0; i < releasedTextures.Count; i++)
        {
            var t = releasedTextures[i];
            texturePictures.Remove(t, out var picture);
            Device.WaitIdle();
            picture.Dispose();
            t.gpu = null;
        }
        releasedTextures.Clear();
        foreach (var (c, _) in cameraRenderers) if (c.isDestroyed) goneCameras.Add(c);
        for (int i = 0; i < goneCameras.Count; i++) { cameraRenderers.Remove(goneCameras[i], out var had); had.renderer.Dispose(); }
        goneCameras.Clear();

        cameras.Clear();
        FindCamerasIn(scene);
        // cameras asked to draw once (Camera.Render), switched on or not
        lock (Camera.requested)
        {
            for (int i = 0; i < Camera.requested.Count; i++)
            {
                var c = Camera.requested[i];
                if (c.isDestroyed) { Camera.requested.RemoveAt(i--); continue; }
                if ((c.entity?.scene != scene && c.entity?.scene != PersistentOf(scene))) continue;
                if (!cameras.Contains(c)) cameras.Add(c);
                Camera.requested.RemoveAt(i--);
            }
        }
        for (int i = 0; i < cameras.Count; i++)
        {
            var c = cameras[i];
            var t = c.targetTexture;
            if (t == null || c.isDestroyed) continue;   // destroyed: by a callback of one drawn before it
            if (!Drawable(t)) continue;
            if (!t.created) t.Create();
            var r = TextureRenderer(c, t);
            var picture = PictureOf(t);
            r.DrawInto(c, scene, picture);
            t.gpu = picture;
            t.updateCount++;
        }
    }

    // Camera.Render, during the call: outside a frame of the screen's, the camera draws into its texture at once
    [ThreadStatic] static int framesOpen;   // screen frames being drawn on this thread
    Func<Camera, bool> drawNowHook;
    LiveScene lastScene;
    int drawThread;   // the thread the screen is drawn on: only there may a camera draw at once

    bool DrawNow(Camera c)
    {
        if (framesOpen > 0 || Device == null || Environment.CurrentManagedThreadId != drawThread) return false;
        var t = c.targetTexture;
        var scene = c.entity?.scene;
        if (t == null || scene == null || c.isDestroyed) return false;
        if (lastScene != null && scene.runtime != null && scene.runtime.IsPersistent(scene)) scene = lastScene;   // DontDestroyOnLoad's: drawn with the scene shown
        if (!Drawable(t)) return true;   // nothing to draw later either
        if (!t.created) t.Create();
        bool fresh = !cameraRenderers.ContainsKey(c);
        var r = TextureRenderer(c, t);
        if (fresh) r.TemporalAntialiasing = false;   // a picture drawn once has no history to blend
        var picture = PictureOf(t);
        framesOpen++;
        try { r.DrawInto(c, scene, picture); }
        finally { framesOpen--; }
        t.gpu = picture;
        t.updateCount++;
        return true;
    }

    RenderTexture refused;   // the last one warned about

    /// <summary>Whether a texture has a size the GPU can draw into; one that hasn't is warned of, and its camera waits.</summary>
    bool Drawable(RenderTexture t)
    {
        const int most = GpuTexture.MaxSize;
        if (t.width is > 0 and <= most && t.height is > 0 and <= most) return true;
        if (!ReferenceEquals(refused, t)) Log.Warn($"a camera can't draw into render texture {t.name}: {t.width}x{t.height} (1 to {most} each way)");
        refused = t;
        return false;
    }

    /// <summary>A camera's texture renderer: one whole frame from <paramref name="c"/> into <paramref name="picture"/>.</summary>
    void DrawInto(Camera c, LiveScene scene, GpuTexture picture)
    {
        try
        {
            forcedCamera = c;
            var frame = DrawFrame(scene);
            CopyOut(frame, picture);
            Device.EndFrame(null);
            Drawn();
            forcedCamera = null;
        }
        catch { FrameFailed(); throw; }
    }

    /// <summary>The camera's renderer, at the texture's size; one drawing into another texture than last time has no
    /// history for it (TAA off from then on: the slot pictures are each drawn once).</summary>
    SceneRenderer TextureRenderer(Camera c, RenderTexture t)
    {
        if (cameraRenderers.TryGetValue(c, out var had))
        {
            var r = had.renderer;
            if (!ReferenceEquals(had.last, t))
            {
                r.TemporalAntialiasing = false;
                r.Resize(t.width, t.height);
                cameraRenderers[c] = (r, t);
            }
            return r;
        }
        SceneRenderer made;
        makingTextureRenderer = true;
        try { made = new SceneRenderer(Device, Shaders, t.width, t.height) { ForTexture = true }; }
        finally { makingTextureRenderer = false; }
        made.TemporalAntialiasing = TemporalAntialiasing;
        cameraRenderers[c] = (made, t);
        return made;
    }

    /// <summary>The texture's own picture (what its materials sample), at its size.</summary>
    GpuTexture PictureOf(RenderTexture t)
    {
        if (texturePictures.TryGetValue(t, out var p) && p.Width == t.width && p.Height == t.height) return p;
        var old = p;
        p = Device.CreateTarget(t.width, t.height, GpuFormat.Rgba8Srgb, sampled: true, name: string.IsNullOrEmpty(t.name) ? "camera texture" : t.name);
        texturePictures[t] = p;
        if (old != null && ReferenceEquals(t.gpu, old)) t.gpu = p;   // a material showing it samples the new one
        Retire(old);
        return p;
    }

    /// <summary>Copies the picture just drawn into <paramref name="into"/> (the same size), in the same frame.</summary>
    void CopyOut(GpuFrame frame, GpuTexture into)
    {
        if (copyOutPipeline == null)
            using (var vs = Device.CreateShader(Shaders("copy", ShaderStage.Vertex), ShaderStage.Vertex, "VSMain"))
            using (var ps = Device.CreateShader(Shaders("copy", ShaderStage.Fragment), ShaderStage.Fragment, "PSMain", samplers: 1))
                copyOutPipeline = Pipeline(new PipelineDesc { Name = "copy-out", Vertex = vs, Fragment = ps, Color = GpuFormat.Rgba8Srgb });
        var pass = frame.BeginPass(new ColorTarget { Texture = into }, default);
        pass.Bind(copyOutPipeline);
        pass.BindFragmentTexture(0, Output, pointSampler);
        pass.Draw(3);
        frame.EndPass();
    }

    /// <summary>The GPU picture a camera last drew into <paramref name="texture"/> (null before its first frame).</summary>
    public GpuTexture TextureOf(RenderTexture texture) => texture?.gpu as GpuTexture;

    /// <summary>Reads what a camera drew into <paramref name="texture"/> (RGBA8, rows top to bottom): checks and tools.</summary>
    public byte[] Read(RenderTexture texture)
    {
        var t = TextureOf(texture) ?? throw new InvalidOperationException("no camera has drawn into this texture yet");
        Device.BeginFrame();
        return Device.EndFrameAndRead(t);
    }

    void DisposeTextures()
    {
        if (drawNowHook != null && Camera.drawNow == drawNowHook) Camera.drawNow = null;
        foreach (var (_, had) in cameraRenderers) had.renderer.Dispose();
        cameraRenderers.Clear();
        foreach (var (t, p) in texturePictures) { p.Dispose(); t.gpu = null; }
        texturePictures.Clear();
        Release(copyOutPipeline);
    }
}
