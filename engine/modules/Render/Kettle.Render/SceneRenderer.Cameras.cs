using System.Numerics;
using Kettle.Platform;

namespace Kettle.Render;

// Unity's camera features: which camera draws the screen, overlay cameras stacked on it, layers, and cameras that
// draw into a RenderTexture (each through a renderer of its own, sized to the texture)
public sealed partial class SceneRenderer
{
    [ThreadStatic] static bool makingTextureRenderer;
    bool forTexture;            // this renderer draws one camera into a RenderTexture
    Camera forcedCamera;        // that camera
    int gatherMask = -1;        // the layers the camera being gathered for sees
    bool drawsOnly;             // gathering for an overlay: renderers only (the base camera has the lights)
    int baseMask = -1;          // the layers the base camera saw, whose lines it has drawn
    int gatherOrder;            // the sorting order of the renderer being gathered
    // the renderers gathered for the camera and their draws, to tell which are in view (Renderer.isVisible)
    readonly List<(Renderer renderer, int first, int end)> gathered = new();
    readonly Plane[] viewPlanes = new Plane[6];
    readonly Dictionary<RenderTexture, SceneRenderer> textureRenderers = new();
    readonly List<RenderTexture> releasedTextures = new();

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
        var proj = overlay.Projection((float)Width / Height);
        for (int i = firstGlass; i < glassLineCount; i++) glassLines[i].ViewProjection = view * proj;   // its glass wedges, from its view
        proj.M13 *= OverlayDepth; proj.M23 *= OverlayDepth; proj.M33 *= OverlayDepth; proj.M43 *= OverlayDepth;
        var vp = view * Jitter(proj);
        for (int i = first; i < drawCount; i++) { draws[i].Object.ViewProjection = vp; draws[i].CastsShadows = false; }
    }

    /// <summary>Each camera with a target texture draws into it, before the screen's frame.</summary>
    void DrawTextures(LiveScene scene)
    {
        // textures let go since last frame
        foreach (var (t, r) in textureRenderers) if (!t.created) releasedTextures.Add(t);
        for (int i = 0; i < releasedTextures.Count; i++)
        {
            var t = releasedTextures[i];
            textureRenderers.Remove(t, out var r);
            r.Dispose();
            t.gpu = null;
        }
        releasedTextures.Clear();

        cameras.Clear();
        FindCamerasIn(scene);
        // cameras asked to draw once (Camera.Render), switched on or not
        lock (Camera.requested)
        {
            for (int i = 0; i < Camera.requested.Count; i++)
            {
                var c = Camera.requested[i];
                if (c.isDestroyed || (c.entity?.scene != scene && c.entity?.scene != PersistentOf(scene))) continue;
                if (!cameras.Contains(c)) cameras.Add(c);
                Camera.requested.RemoveAt(i--);
            }
        }
        for (int i = 0; i < cameras.Count; i++)
        {
            var c = cameras[i];
            var t = c.targetTexture;
            if (t == null) continue;
            if (!t.created) t.Create();
            var r = TextureRenderer(t);
            r.forcedCamera = c;
            r.DrawFrame(scene);
            Device.EndFrame(null);
            r.Drawn();
            r.forcedCamera = null;
            t.gpu = r.Output;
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
        if (!t.created) t.Create();
        bool fresh = !textureRenderers.ContainsKey(t);
        var r = TextureRenderer(t);
        if (fresh) r.TemporalAntialiasing = false;   // a picture drawn once has no history to blend
        framesOpen++;
        try
        {
            r.forcedCamera = c;
            r.DrawFrame(scene);
            Device.EndFrame(null);
            r.Drawn();
        }
        finally { r.forcedCamera = null; framesOpen--; }
        t.gpu = r.Output;
        t.updateCount++;
        return true;
    }

    SceneRenderer TextureRenderer(RenderTexture t)
    {
        if (textureRenderers.TryGetValue(t, out var r)) return r;
        makingTextureRenderer = true;
        try { r = new SceneRenderer(Device, Shaders, t.width, t.height) { forTexture = true }; }
        finally { makingTextureRenderer = false; }
        r.TemporalAntialiasing = TemporalAntialiasing;
        textureRenderers[t] = r;
        return r;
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
        foreach (var (t, r) in textureRenderers) { r.Dispose(); t.gpu = null; }
        textureRenderers.Clear();
    }
}
