using System.Numerics;
using System.Security.Cryptography;
using System.Text.Json;
using Kettle.Platform;
using Kettle.Render;
using Kettle.UI;

namespace Kettle.UI;

/// <summary>
/// The project window's pictures of models, materials, textures and prefabs. Each is made once, off-screen (a
/// 128-pixel renderer of its own drawing a private stage scene: a sun, a grey backdrop and the asset turned to a
/// three-quarter view), then kept on disk under its content's hash (<c>.kettle/cache/thumbs</c>), so it is never made
/// again until the file's bytes change. Pictures are made one a frame, when first asked for, and live in tiles of the
/// UI overlay's picture atlas (the least recently shown tile is reused when it fills up).
/// <para>Asking for one that is there allocates nothing; making one allocates freely (it happens once per asset).</para>
/// </summary>
public sealed class Thumbnails : IPictureSource, IDisposable
{
    /// <summary>Changed when the way pictures are made changes, so old cached ones are made again.</summary>
    public const string Version = "thumb-2";   // 2: nothing drawn makes no picture (the library shows the kind's tile)
    public const int Size = UiOverlay.PictureSize;

    enum State { Queued, Ready, Failed }

    sealed class Item
    {
        public string Path, Kind, Hash;
        public State State;
        public int Slot = -1;
        public long Shown;
    }

    readonly string root, cacheDir;
    readonly IPictureAtlas atlas;
    readonly GpuDevice device;
    readonly Func<string, ShaderStage, byte[]> shaders;
    readonly Func<string, ModelData> models;
    readonly Func<byte[], string, TextureData> images;
    readonly Dictionary<string, Item> items = new(StringComparer.Ordinal);
    readonly Queue<Item> queue = new();
    readonly Item[] slots;
    readonly System.Collections.Concurrent.ConcurrentQueue<string> changed = new();
    readonly FileSystemWatcher watcher;
    long frame;

    // wide pictures: image files shown as they are, big (the Changes panel's before and after)
    sealed class Wide { public string Path; public int Slot = -1; public bool Waiting = true, Failed; public long Shown, LookAgain; }
    readonly Dictionary<string, Wide> wides = new(StringComparer.Ordinal);
    readonly Wide[] wideSlots;
    /// <summary>Wide pictures read from their files (checks read this).</summary>
    public int WideLoaded { get; private set; }

    SceneRenderer stage;
    Runtime stageRuntime;
    LiveScene stageScene;
    Entity sun, backdrop;

    /// <summary>Pictures made by drawing them, and pictures read back from the disk cache (checks read these).</summary>
    public int Rendered { get; private set; }
    public int FromDisk { get; private set; }
    /// <summary>Pictures waiting to be made.</summary>
    public int Pending => queue.Count;
    /// <summary>The last picture's problem, if it couldn't be made (it shows its type label instead).</summary>
    public string LastProblem { get; private set; }

    /// <param name="models">Reads a model file (the renderer's model loader).</param>
    /// <param name="images">Decodes an image file into a texture with mips.</param>
    /// <param name="watch">Remakes a picture when its file changes on disk (the editor; checks call
    /// <see cref="Changed"/> themselves).</param>
    public Thumbnails(string projectRoot, IPictureAtlas atlas, GpuDevice device, Func<string, ShaderStage, byte[]> shaders,
        Func<string, ModelData> models, Func<byte[], string, TextureData> images, bool watch = true)
    {
        root = projectRoot; this.atlas = atlas; this.device = device; this.shaders = shaders;
        this.models = models; this.images = images;
        cacheDir = System.IO.Path.Combine(projectRoot, ".kettle", "cache", "thumbs");
        slots = new Item[atlas.PictureSlots];
        wideSlots = new Wide[atlas.WideSlots];
        if (watch && Directory.Exists(projectRoot))
        {
            watcher = new FileSystemWatcher(projectRoot) { IncludeSubdirectories = true, NotifyFilter = NotifyFilters.LastWrite | NotifyFilters.FileName | NotifyFilters.Size };
            watcher.Changed += (_, e) => changed.Enqueue(e.FullPath);
            watcher.Created += (_, e) => changed.Enqueue(e.FullPath);
            watcher.Renamed += (_, e) => changed.Enqueue(e.FullPath);
            watcher.EnableRaisingEvents = true;
        }
    }

    /// <summary>What a file's picture would show: model, material, texture or prefab; null when it has none.</summary>
    public static string KindOf(string path)
    {
        // the kinds the project's file index gives these (Kettle.Kernel's FileIndex.TypeOf, which a module can't see)
        string p = path.ToLowerInvariant();
        if (p.EndsWith(".mat.json", StringComparison.Ordinal)) return "material";
        if (p.EndsWith(".prefab.json", StringComparison.Ordinal)) return "prefab";
        return System.IO.Path.GetExtension(p) switch
        {
            ".png" or ".jpg" or ".jpeg" or ".tga" or ".ktx2" or ".exr" or ".hdr" => "texture",
            ".gltf" or ".glb" or ".fbx" or ".obj" or ".kmodel" => "model",
            ".mat" => "material",
            _ => null,
        };
    }

    public bool TryGetWide(string path, out int slot)
    {
        slot = -1;
        if (path == null || wideSlots.Length == 0) return false;
        if (!wides.TryGetValue(path, out var w)) wides[path] = w = new Wide { Path = path };
        w.Shown = frame;
        if (w.Waiting || w.Failed || w.Slot < 0 || wideSlots[w.Slot] != w) { if (!w.Failed) w.Waiting = true; return false; }
        slot = w.Slot;
        return true;
    }

    // reads one waiting wide picture's file, cover-crops it to 16:9 and puts it in a slot (the least recently shown)
    bool LoadWide()
    {
        Wide next = null;
        foreach (var w in wides.Values) if (w.Waiting && !w.Failed && w.Shown >= frame - 2 && w.LookAgain <= frame) { next = w; break; }
        if (next == null) return false;
        next.Waiting = false;
        string full = System.IO.Path.Combine(root, next.Path);
        if (!File.Exists(full)) { next.Waiting = true; next.LookAgain = frame + 15; return false; }   // not written yet: a look every 15 frames
        byte[] px;
        try
        {
            var image = StbImageSharp.ImageResult.FromMemory(File.ReadAllBytes(full), StbImageSharp.ColorComponents.RedGreenBlueAlpha);
            px = CoverCrop(image.Data, image.Width, image.Height, IPictureAtlas.WideWidth, IPictureAtlas.WideHeight);
        }
        catch (Exception e) when (e is IOException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
        { next.Failed = true; LastProblem = next.Path + ": " + e.Message; return true; }
        int slot = next.Slot >= 0 && wideSlots[next.Slot] == next ? next.Slot : -1;
        for (int i = 0; i < wideSlots.Length && slot < 0; i++) if (wideSlots[i] == null) slot = i;
        if (slot < 0)
        {
            slot = 0;
            for (int i = 1; i < wideSlots.Length; i++) if (wideSlots[i].Shown < wideSlots[slot].Shown) slot = i;
            wideSlots[slot].Slot = -1;
        }
        wideSlots[slot] = next;
        next.Slot = slot;
        atlas.SetWidePicture(slot, px);
        WideLoaded++;
        return true;
    }

    /// <summary>An RGBA8 image scaled to cover <paramref name="w"/> × <paramref name="h"/> (cropped, not stretched),
    /// each pixel the average of the source pixels under it.</summary>
    public static byte[] CoverCrop(byte[] src, int sw, int sh, int w, int h)
    {
        float scale = MathF.Max((float)w / sw, (float)h / sh);
        float ox = (sw - w / scale) / 2, oy = (sh - h / scale) / 2, step = 1 / scale;
        var dst = new byte[w * h * 4];
        for (int y = 0; y < h; y++)
        {
            int y0 = Math.Clamp((int)(oy + y * step), 0, sh - 1), y1 = Math.Clamp((int)MathF.Ceiling(oy + (y + 1) * step), y0 + 1, sh);
            for (int x = 0; x < w; x++)
            {
                int x0 = Math.Clamp((int)(ox + x * step), 0, sw - 1), x1 = Math.Clamp((int)MathF.Ceiling(ox + (x + 1) * step), x0 + 1, sw);
                int r = 0, g = 0, b = 0, a = 0, n = 0;
                for (int sy = y0; sy < y1; sy++)
                    for (int sx = x0; sx < x1; sx++)
                    {
                        int i = (sy * sw + sx) * 4;
                        r += src[i]; g += src[i + 1]; b += src[i + 2]; a += src[i + 3]; n++;
                    }
                int o = (y * w + x) * 4;
                dst[o] = (byte)(r / n); dst[o + 1] = (byte)(g / n); dst[o + 2] = (byte)(b / n); dst[o + 3] = (byte)(a / n);
            }
        }
        return dst;
    }

    public bool TryGet(string path, out int slot)
    {
        slot = -1;
        if (path == null) return false;
        if (!items.TryGetValue(path, out var item))
        {
            string kind = KindOf(path);
            items[path] = item = new Item { Path = path, Kind = kind, State = kind == null ? State.Failed : State.Queued };
            if (kind != null) queue.Enqueue(item);
        }
        item.Shown = frame;
        if (item.State != State.Ready) return false;
        if (item.Slot < 0)   // its tile was given to another picture: read it back from the disk cache
        {
            item.State = State.Queued;
            queue.Enqueue(item);
            return false;
        }
        slot = item.Slot;
        return true;
    }

    /// <summary>Marks a file as changed (by a path relative to the project, or a full one): its picture is checked
    /// against its bytes again and made again if they differ.</summary>
    public void Changed(string path) => changed.Enqueue(path);

    /// <summary>Once a frame, before the shells draw: takes in file changes and makes at most one waiting picture.</summary>
    public void Pump()
    {
        frame++;
        while (changed.TryDequeue(out var p))
        {
            string rel = System.IO.Path.IsPathRooted(p) ? System.IO.Path.GetRelativePath(root, p).Replace('\\', '/') : p;
            if (wides.TryGetValue(rel, out var wide)) { wide.Waiting = true; wide.Failed = false; }
            if (items.TryGetValue(rel, out var item) && item.State != State.Queued && item.Kind != null)
            {
                item.State = State.Queued;
                queue.Enqueue(item);
            }
        }
        if (LoadWide()) return;   // one picture a frame, a wide one first (it's in front of someone)
        while (queue.Count > 0)
        {
            var item = queue.Dequeue();
            if (item.State != State.Queued) continue;
            Make(item);
            break;
        }
    }

    /// <summary>Makes every waiting picture now (checks; the editor makes one a frame).</summary>
    public void Finish(int max = 1000)
    {
        do Pump(); while (queue.Count > 0 && --max > 0);
    }

    void Make(Item item)
    {
        try
        {
            string full = System.IO.Path.Combine(root, item.Path);
            if (!File.Exists(full)) { item.State = State.Failed; return; }
            byte[] bytes = File.ReadAllBytes(full);
            string hash = Hash(bytes, item.Kind);
            string cached = System.IO.Path.Combine(cacheDir, hash[..2], hash + ".png");
            byte[] px = null;
            if (item.Hash == hash && item.Slot >= 0 && slots[item.Slot] == item) { item.State = State.Ready; return; }
            if (File.Exists(cached))
            {
                var t = images(File.ReadAllBytes(cached), "thumbnail");
                if (t.Width == Size && t.Height == Size) { px = t.Levels[0]; FromDisk++; }
            }
            if (px == null)
            {
                px = item.Kind == "texture" ? Picture(images(bytes, item.Path)) : Draw(item);
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(cached));
                GpuDevice.WritePng(cached, px, Size, Size);
                Rendered++;
            }
            item.Hash = hash;
            Place(item, px);
            item.State = State.Ready;
        }
        catch (NothingToDraw)
        {
            item.State = State.Failed;
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            item.State = State.Failed;
            LastProblem = $"{item.Path}: {e.GetType().Name}: {e.Message}";
            Log.Warn("thumbnail of " + LastProblem);
        }
    }

    static string Hash(byte[] bytes, string kind)
    {
        using var sha = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        sha.AppendData(System.Text.Encoding.UTF8.GetBytes(Version + "|" + kind + "|"));
        sha.AppendData(bytes);
        return Convert.ToHexStringLower(sha.GetHashAndReset(), 0, 16);
    }

    /// <summary>Gives the item a tile: its own, a free one, or the one shown longest ago.</summary>
    void Place(Item item, byte[] px)
    {
        int slot = item.Slot >= 0 && slots[item.Slot] == item ? item.Slot : -1;
        for (int i = 0; i < slots.Length && slot < 0; i++) if (slots[i] == null) slot = i;
        if (slot < 0)
        {
            slot = 0;
            for (int i = 1; i < slots.Length; i++) if (slots[i].Shown < slots[slot].Shown) slot = i;
            slots[slot].Slot = -1;
        }
        slots[slot] = item;
        item.Slot = slot;
        atlas.SetPicture(slot, px);
    }

    // ---- textures: the image itself, fitted into the square ----

    static byte[] Picture(TextureData t)
    {
        // the smallest mip still at least the tile's size, then a box average into the tile (the long side fits)
        int level = 0, w = t.Width, h = t.Height;
        while (level + 1 < t.Levels.Count && Math.Max(w / 2, h / 2) >= Size) { level++; w = Math.Max(1, w / 2); h = Math.Max(1, h / 2); }
        var src = t.Levels[level];
        float scale = (float)Size / Math.Max(w, h);
        int dw = Math.Max(1, (int)MathF.Round(w * scale)), dh = Math.Max(1, (int)MathF.Round(h * scale));
        int ox = (Size - dw) / 2, oy = (Size - dh) / 2;
        // on the backdrop, as the drawn pictures are (what is see-through in the image shows it)
        var px = new byte[Size * Size * 4];
        byte br = (byte)(Backdrop.r * 255 + 0.5f), bgc = (byte)(Backdrop.g * 255 + 0.5f), bb = (byte)(Backdrop.b * 255 + 0.5f);
        for (int i = 0; i < px.Length; i += 4) { px[i] = br; px[i + 1] = bgc; px[i + 2] = bb; px[i + 3] = 255; }
        for (int y = 0; y < dh; y++)
            for (int x = 0; x < dw; x++)
            {
                int x0 = x * w / dw, x1 = Math.Max(x0 + 1, (x + 1) * w / dw), y0 = y * h / dh, y1 = Math.Max(y0 + 1, (y + 1) * h / dh);
                int r = 0, g = 0, b = 0, a = 0, n = 0;
                for (int sy = y0; sy < y1; sy++)
                    for (int sx = x0; sx < x1; sx++)
                    {
                        int i = (sy * w + sx) * 4;
                        r += src[i]; g += src[i + 1]; b += src[i + 2]; a += src[i + 3]; n++;
                    }
                int o = ((oy + y) * Size + ox + x) * 4;
                float al = a / (255f * n);
                px[o] = (byte)(r / n * al + px[o] * (1 - al)); px[o + 1] = (byte)(g / n * al + px[o + 1] * (1 - al));
                px[o + 2] = (byte)(b / n * al + px[o + 2] * (1 - al));
            }
        return px;
    }

    // ---- models, materials and prefabs: drawn on the stage ----

    /// <summary>The components a prefab's picture keeps: what draws, and where (never its scripts).</summary>
    static readonly HashSet<string> Drawn = new(StringComparer.Ordinal) { "Transform", "Shape", "Model" };

    /// <summary>The pictures' backdrop (the library draws their rounded tiles in it).</summary>
    public static Color Backdrop => UiOverlay.PictureBackdrop;

    void Ready()
    {
        if (stage != null) return;
        stage = new SceneRenderer(device, shaders, Size, Size) { ContentRoot = root, ModelLoader = models, ShadowResolution = 512, ShadowCascades = 1 };
        // a private runtime: no game, no scripts, so loading the stage touches nothing of the game's
        stageRuntime = new Runtime { Deterministic = true };
        RenderModule.Register(stageRuntime.Types);
        var data = new SceneData { Name = "thumbnail stage" };
        stageScene = stageRuntime.Load(data, "(thumbnails)");
        sun = stageScene.Spawn("Sun", typeof(Light));
        sun.transform.localRotation = Euler.ToQuaternion(new Vector3(45, -40, 0));
        var light = sun.GetComponent<Light>();
        light.kind = LightKind.Directional; light.intensity = 1.25f; light.color = new Color(1f, 0.97f, 0.92f);
        backdrop = stageScene.Spawn("Backdrop", typeof(Camera));
        backdrop.GetComponent<Camera>().background = Backdrop;
    }

    byte[] Draw(Item item)
    {
        Ready();
        Entity made;
        switch (item.Kind)
        {
            case "prefab":
            {
                var data = SceneFormat.Load(System.IO.Path.Combine(root, item.Path));
                foreach (var o in data.Objects) o.Components.RemoveAll(c => !Drawn.Contains(c.Type));
                var fresh = new Dictionary<ObjectId, ObjectId>();
                made = stageScene.SpawnPrefab(data, id => fresh.TryGetValue(id, out var n) ? n : fresh[id] = ObjectId.New(), Vector3.Zero);
                if (made == null) throw new InvalidOperationException("the prefab has no objects");
                break;
            }
            case "model":
                made = stageScene.Spawn("Model", typeof(Model));
                made.GetComponent<Model>().model = item.Path;
                break;
            default:   // a material on a sphere
                made = stageScene.Spawn("Ball", typeof(Shape));
                Material(made.GetComponent<Shape>(), File.ReadAllText(System.IO.Path.Combine(root, item.Path)));
                break;
        }
        try
        {
            var points = new List<Vector3>();
            var renderers = new List<Kettle.Render.Renderer>();
            var some = new List<Kettle.Render.Renderer>();
            foreach (var e in stageScene.roots)
                if (e != sun && e != backdrop) { e.GetComponentsInChildren(some); renderers.AddRange(some); }
            foreach (var r in renderers)
            {
                if (r is Model m && m.model != null) ModelPoints(m, points);
                else { var b = r.bounds; points.Add(b.min); points.Add(b.max); }
            }
            if (points.Count == 0) throw new NothingToDraw();   // a prefab with no renderer: its kind's tile reads better than an empty backdrop
            var (eye, rotation) = Frame(points);
            stage.SetCamera(eye, rotation, Fov);
            var px = stage.RenderAndRead(stageScene);
            for (int i = 3; i < px.Length; i += 4) px[i] = 255;
            return px;
        }
        finally
        {
            // everything spawned goes (a prefab with several roots leaves none behind)
            for (int i = stageScene.roots.Count - 1; i >= 0; i--)
                if (stageScene.roots[i] != sun && stageScene.roots[i] != backdrop) stageScene.Destroy(stageScene.roots[i]);
        }
    }

    sealed class NothingToDraw : Exception { }

    void ModelPoints(Model m, List<Vector3> points)
    {
        var data = models(m.model);
        var worlds = data.WorldMatrices();
        var to = m.transform.localToWorldMatrix;
        for (int n = 0; n < data.Nodes.Count; n++)
        {
            if (data.Nodes[n].Mesh < 0) continue;
            var mesh = data.Meshes[data.Nodes[n].Mesh];
            var w = worlds[n] * to;
            Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
            foreach (var v in mesh.Vertices) { lo = Vector3.Min(lo, v.Position); hi = Vector3.Max(hi, v.Position); }
            if (lo.X > hi.X) continue;
            for (int i = 0; i < 8; i++)
                points.Add(Vector3.Transform(new Vector3((i & 1) != 0 ? hi.X : lo.X, (i & 2) != 0 ? hi.Y : lo.Y, (i & 4) != 0 ? hi.Z : lo.Z), w));
        }
    }

    /// <summary>A material file's look on the sphere: its colour (color, baseColor or _Color), metallic, roughness
    /// (or smoothness) and emissive. What it doesn't say stays at the sphere's defaults.</summary>
    static void Material(Shape s, string json)
    {
        s.mesh = "sphere";
        using var doc = JsonDocument.Parse(json);
        var r = doc.RootElement;
        if (r.ValueKind != JsonValueKind.Object) return;
        foreach (var name in new[] { "color", "baseColor", "_Color", "_BaseColor" })
            if (r.TryGetProperty(name, out var c) && ColorOf(c, out var col)) { s.color = col; break; }
        foreach (var name in new[] { "emissive", "emission", "_EmissionColor" })
            if (r.TryGetProperty(name, out var c) && ColorOf(c, out var col)) { s.emissive = col; break; }
        if (r.TryGetProperty("metallic", out var m) && m.ValueKind == JsonValueKind.Number) s.metallic = m.GetSingle();
        if (r.TryGetProperty("roughness", out var ro) && ro.ValueKind == JsonValueKind.Number) s.roughness = ro.GetSingle();
        else if (r.TryGetProperty("smoothness", out var sm) && sm.ValueKind == JsonValueKind.Number) s.roughness = 1 - sm.GetSingle();
    }

    static bool ColorOf(JsonElement e, out Color c)
    {
        c = default;
        if (e.ValueKind == JsonValueKind.String) return Color.TryParse(e.GetString(), out c);
        if (e.ValueKind != JsonValueKind.Array || e.GetArrayLength() < 3) return false;
        float At(int i) => e[i].ValueKind == JsonValueKind.Number ? e[i].GetSingle() : 0;
        c = new Color(At(0), At(1), At(2), e.GetArrayLength() > 3 ? At(3) : 1);
        return true;
    }

    // ---- the camera: a three-quarter view from above, everything inside the picture ----

    const float Fov = 30, Fill = 0.86f;

    static (Vector3 eye, Quaternion rotation) Frame(List<Vector3> points)
    {
        Vector3 lo = new(float.MaxValue), hi = new(float.MinValue);
        foreach (var p in points) { lo = Vector3.Min(lo, p); hi = Vector3.Max(hi, p); }
        if (points.Count == 0) { lo = -Vector3.One * 0.5f; hi = Vector3.One * 0.5f; }
        var rotation = Euler.ToQuaternion(new Vector3(25, -35, 0));
        var forward = Vector3.Transform(Vector3.UnitZ, rotation);
        var right = Vector3.Transform(Vector3.UnitX, rotation);
        var up = Vector3.Transform(Vector3.UnitY, rotation);
        var centre = (lo + hi) * 0.5f;
        float radius = MathF.Max(0.05f, (hi - lo).Length() * 0.5f);
        float tan = MathF.Tan(Fov * MathF.PI / 360);
        // start from the bounding sphere, then pull in until the box's corners touch the picture's edge
        float distance = radius / MathF.Sin(Fov * MathF.PI / 360);
        for (int pass = 0; pass < 2; pass++)
        {
            float need = 0, cx = 0, cy = 0, x0 = float.MaxValue, x1 = float.MinValue, y0 = float.MaxValue, y1 = float.MinValue;
            var eye = centre - forward * distance;
            for (int i = 0; i < 8; i++)
            {
                var p = new Vector3((i & 1) != 0 ? hi.X : lo.X, (i & 2) != 0 ? hi.Y : lo.Y, (i & 4) != 0 ? hi.Z : lo.Z) - eye;
                float z = MathF.Max(0.01f, Vector3.Dot(p, forward));
                float x = Vector3.Dot(p, right) / (z * tan), y = Vector3.Dot(p, up) / (z * tan);
                x0 = MathF.Min(x0, x); x1 = MathF.Max(x1, x); y0 = MathF.Min(y0, y); y1 = MathF.Max(y1, y);
            }
            cx = (x0 + x1) * 0.5f; cy = (y0 + y1) * 0.5f;
            need = MathF.Max(x1 - x0, y1 - y0) * 0.5f;
            centre += (right * cx + up * cy) * distance * tan;
            distance *= MathF.Max(0.3f, need / Fill);
        }
        return (centre - forward * distance, rotation);
    }

    public void Dispose()
    {
        watcher?.Dispose();
        stage?.Dispose();
    }
}
