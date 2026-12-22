using System.Numerics;
using Kettle.Platform;
using Kettle.Render;

namespace Kettle.Capture;

/// <summary>What <see cref="ScenePictures.Make"/> wrote, and from where it looked.</summary>
public sealed class PicturesReport
{
    /// <summary>The pictures' paths (null when that picture couldn't be made; see <see cref="Problems"/>).</summary>
    public string Before, After, Compare;
    /// <summary>Changed objects found in at least one of the two scenes.</summary>
    public int Changed;
    /// <summary>The camera both pictures were drawn from: its position, the point it looks at, and its vertical field
    /// of view in degrees.</summary>
    public Vector3 Eye, Target;
    public float Fov;
    public readonly List<string> Problems = new();
}

/// <summary>
/// Before-and-after pictures of a scene change (the Changes panel, pull-request comments). One camera frames every
/// changed object as saved in either scene — from above at an angle, a three-quarter view — and draws both scenes
/// from it: before.png, after.png, and compare.png (the two side by side, each changed object outlined: amber where it
/// was in the before picture, green where it is in the after one). With nothing changed it frames the whole scene.
/// A tool, not the frame loop: it allocates freely.
/// </summary>
public static class ScenePictures
{
    /// <summary>The camera looks down this many degrees, turned this many degrees about the vertical, with this
    /// vertical field of view.</summary>
    public const float Pitch = 40, Yaw = 35, Fov = 50;
    /// <summary>The framed bounds are at least this radius in metres, so a single small object keeps its surroundings.</summary>
    public const float MinRadius = 3;

    static readonly Color32 Amber = new(255, 176, 0), Green = new(70, 220, 90), Ink = new(24, 27, 31), Paper = new(235, 238, 242);

    /// <summary>
    /// Draws <paramref name="before"/> and <paramref name="after"/> from one camera framing <paramref name="changed"/>
    /// and writes before.png, after.png and compare.png into <paramref name="outDir"/>. <paramref name="load"/> turns
    /// saved data into a live scene to draw (it is called once for each scene; the caller owns the runtime and
    /// unloads or drops what it made). The renderer is used at <paramref name="width"/>×<paramref name="height"/>
    /// without its overlay, and is given back as it was, drawing from the scene camera.
    /// </summary>
    public static PicturesReport Make(SceneRenderer renderer, Func<SceneData, LiveScene> load, SceneData before, SceneData after,
        IReadOnlyCollection<ObjectId> changed, string outDir, int width, int height, string beforeLabel = "BEFORE", string afterLabel = "AFTER")
    {
        ArgumentNullException.ThrowIfNull(renderer);
        ArgumentNullException.ThrowIfNull(load);
        if (width < 16 || height < 16) throw new ArgumentException($"pictures of {width}x{height} are too small");
        var report = new PicturesReport { Fov = Fov };
        changed ??= Array.Empty<ObjectId>();

        // what to frame: every changed object in both scenes (one that is in only one scene still counts)
        var points = new List<Vector3>();
        foreach (var id in changed)
        {
            bool found = false;
            if (before?.Contains(id) == true) { AddPoints(before, id, points); found = true; }
            if (after?.Contains(id) == true) { AddPoints(after, id, points); found = true; }
            if (found) report.Changed++;
            else report.Problems.Add($"changed object {id} is in neither scene");
        }
        if (points.Count == 0)
        {
            if (changed.Count > 0) report.Problems.Add("none of the changed objects were found: framing the whole scene");
            if (before != null) AddScene(before, points);
            if (after != null) AddScene(after, points);
        }

        var (eye, rotation, target) = Frame(points, (float)width / height);
        report.Eye = eye; report.Target = target;
        var viewProjection = ViewProjection(eye, rotation, (float)width / height);

        Directory.CreateDirectory(outDir);
        var overlay = renderer.Overlay;
        int oldWidth = renderer.Width, oldHeight = renderer.Height;
        byte[] beforePx = null, afterPx = null;
        try
        {
            renderer.Overlay = null;
            renderer.Resize(width, height);
            renderer.UseSceneCamera();   // an editor shell's view (SetView) would win over the framing; shells set it each frame
            renderer.SetCamera(eye, rotation, Fov);
            beforePx = Draw(renderer, load, before, "before", report);
            afterPx = Draw(renderer, load, after, "after", report);
        }
        finally
        {
            renderer.UseSceneCamera();
            renderer.Overlay = overlay;
            renderer.Resize(oldWidth, oldHeight);
        }

        if (beforePx != null) GpuDevice.WritePng(report.Before = Path.Combine(outDir, "before.png"), beforePx, width, height);
        if (afterPx != null) GpuDevice.WritePng(report.After = Path.Combine(outDir, "after.png"), afterPx, width, height);
        if (beforePx != null && afterPx != null)
        {
            var (px, cw, ch) = Compose(beforePx, afterPx, width, height, before, after, changed, viewProjection, beforeLabel, afterLabel);
            GpuDevice.WritePng(report.Compare = Path.Combine(outDir, "compare.png"), px, cw, ch);
        }
        return report;
    }

    static byte[] Draw(SceneRenderer renderer, Func<SceneData, LiveScene> load, SceneData data, string which, PicturesReport report)
    {
        if (data == null) { report.Problems.Add($"no {which} scene"); return null; }
        try
        {
            var scene = load(data);
            if (scene == null) { report.Problems.Add($"the {which} scene didn't load"); return null; }
            return renderer.RenderAndRead(scene);
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            report.Problems.Add($"the {which} scene couldn't be drawn: {e.GetType().Name}: {e.Message}");
            return null;
        }
    }

    // ---- the camera ----

    /// <summary>How much of the picture (from the centre to each edge) the framed points may fill.</summary>
    const float Fill = 0.8f;

    /// <summary>The camera for a set of world points: a three-quarter view from above, as close as it can be with
    /// every point inside <see cref="Fill"/> of the picture and centred in it, and never closer than a sphere of
    /// <see cref="MinRadius"/> needs.</summary>
    public static (Vector3 eye, Quaternion rotation, Vector3 target) Frame(List<Vector3> points, float aspect)
    {
        Vector3 min = new(float.MaxValue), max = new(float.MinValue);
        foreach (var p in points) { min = Vector3.Min(min, p); max = Vector3.Max(max, p); }
        if (points.Count == 0) { min = max = Vector3.Zero; }
        var target = (min + max) * 0.5f;
        float tanHigh = MathF.Tan(Fov * MathF.PI / 360), tanWide = tanHigh * aspect;
        float sinHalf = MathF.Sin(MathF.Atan(MathF.Min(tanHigh, tanWide)));
        var rotation = Euler.ToQuaternion(new Vector3(Pitch, Yaw, 0));
        var right = Vector3.Transform(Vector3.UnitX, rotation);
        var up = Vector3.Transform(Vector3.UnitY, rotation);
        var forward = Vector3.Transform(Vector3.UnitZ, rotation);

        // the bounding sphere always fits at this distance; the smallest one shows MinRadius around the target
        float sphere = MathF.Max(MinRadius, (max - min).Length() * 0.5f) / (sinHalf * Fill);
        float closest = MinRadius / (sinHalf * Fill);
        float distance = sphere;
        for (int pass = 0; pass < 4; pass++)
        {
            // centre the points, then the shortest distance that still fits (fitting only gets easier further away)
            Fits(points, target, forward, right, up, distance, tanWide, tanHigh, out var cx, out var cy);
            target += right * (cx * distance * tanWide) + up * (cy * distance * tanHigh);
            float lo = closest, hi = sphere * 2;
            if (Fits(points, target, forward, right, up, lo, tanWide, tanHigh, out _, out _)) hi = lo;
            for (int i = 0; i < 24 && hi - lo > hi * 0.002f; i++)
            {
                float mid = (lo + hi) * 0.5f;
                if (Fits(points, target, forward, right, up, mid, tanWide, tanHigh, out _, out _)) hi = mid; else lo = mid;
            }
            distance = hi;
        }
        return (target - forward * distance, rotation, target);
    }

    /// <summary>Whether every point lands within <see cref="Fill"/> of the picture (and in front of the eye) seen from
    /// <paramref name="distance"/> back from <paramref name="target"/>; and the middle of the points' projected
    /// bounds, as a fraction of the half-picture (to centre on).</summary>
    static bool Fits(List<Vector3> points, Vector3 target, Vector3 forward, Vector3 right, Vector3 up, float distance,
        float tanWide, float tanHigh, out float cx, out float cy)
    {
        var eye = target - forward * distance;
        float x0 = float.MaxValue, x1 = float.MinValue, y0 = float.MaxValue, y1 = float.MinValue;
        bool fits = true;
        foreach (var p in points)
        {
            var d = p - eye;
            float z = Vector3.Dot(d, forward);
            if (z < 0.2f) { fits = false; z = 0.2f; }
            float x = Vector3.Dot(d, right) / (z * tanWide), y = Vector3.Dot(d, up) / (z * tanHigh);
            x0 = MathF.Min(x0, x); x1 = MathF.Max(x1, x); y0 = MathF.Min(y0, y); y1 = MathF.Max(y1, y);
        }
        cx = points.Count == 0 ? 0 : (x0 + x1) * 0.5f;
        cy = points.Count == 0 ? 0 : (y0 + y1) * 0.5f;
        return fits && (points.Count == 0 || (x0 >= -Fill && x1 <= Fill && y0 >= -Fill && y1 <= Fill));
    }

    /// <summary>The renderer's view and projection for a camera (left-handed, row vectors: world × view × projection).
    /// The clip planes don't change where a point lands on screen, so any will do.</summary>
    static Matrix4x4 ViewProjection(Vector3 eye, Quaternion rotation, float aspect)
    {
        Matrix4x4.Invert(Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(eye), out var view);
        return view * Matrix4x4.CreatePerspectiveFieldOfViewLeftHanded(Fov * MathF.PI / 180, aspect, 0.1f, 1000);
    }

    // ---- objects' saved extent ----

    /// <summary>The built-in meshes' points, by name, each once: their outline is the shape's own, where a box's
    /// corners would stand well clear of a sphere or a cylinder seen from above.</summary>
    static readonly Dictionary<string, Vector3[]> MeshPoints = MakeMeshPoints();

    static Dictionary<string, Vector3[]> MakeMeshPoints()
    {
        var d = new Dictionary<string, Vector3[]>();
        foreach (var m in MeshData.Builtins())
        {
            var seen = new HashSet<Vector3>();
            foreach (var v in m.Vertices) seen.Add(v.Position);
            d[m.Name] = [.. seen];
        }
        return d;
    }

    /// <summary>Adds the world-space points of an object's shapes and its descendants' (as saved). An object with no
    /// shape under it adds a box of its world scale around its position.</summary>
    static void AddPoints(SceneData scene, ObjectId id, List<Vector3> points)
    {
        int start = points.Count;
        AddShapes(scene, scene.Get(id), points);
        if (points.Count > start) return;
        var world = SavedWorld(scene, id);
        var half = 0.5f * new Vector3(
            new Vector3(world.M11, world.M12, world.M13).Length(),
            new Vector3(world.M21, world.M22, world.M23).Length(),
            new Vector3(world.M31, world.M32, world.M33).Length());
        AddBox(-half, half, Matrix4x4.CreateTranslation(world.Translation), points);
    }

    static void AddShapes(SceneData scene, ObjectData o, List<Vector3> points)
    {
        if (o == null) return;
        var shape = o.GetComponent("Shape");
        if (shape != null)
        {
            var mesh = shape.Get("mesh") is { Kind: ValueKind.String } v ? v.AsString : "cube";
            if (MeshPoints.TryGetValue(mesh, out var at))
            {
                var world = SavedWorld(scene, o.Id);
                foreach (var p in at) points.Add(Vector3.Transform(p, world));
            }
        }
        foreach (var child in o.Children) AddShapes(scene, scene.Get(child), points);
    }

    /// <summary>Every shape in the scene (the whole scene, when nothing changed); every object if it has none.</summary>
    static void AddScene(SceneData scene, List<Vector3> points)
    {
        int start = points.Count;
        foreach (var id in scene.Roots) AddShapes(scene, scene.Get(id), points);
        if (points.Count > start) return;
        foreach (var o in scene.Objects) points.Add(SavedWorld(scene, o.Id).Translation);
    }

    static void AddBox(Vector3 min, Vector3 max, in Matrix4x4 world, List<Vector3> points)
    {
        for (int i = 0; i < 8; i++)
            points.Add(Vector3.Transform(new Vector3((i & 1) == 0 ? min.X : max.X, (i & 2) == 0 ? min.Y : max.Y, (i & 4) == 0 ? min.Z : max.Z), world));
    }

    /// <summary>An object's saved local-to-world matrix: its Transform's localScale, localRotation (Euler degrees) and
    /// localPosition, then its parents'.</summary>
    public static Matrix4x4 SavedWorld(SceneData scene, ObjectId id)
    {
        var m = Matrix4x4.Identity;
        for (var o = scene.Get(id); o != null; o = o.Parent.IsNone ? null : scene.Get(o.Parent)) m *= Local(o);
        return m;
    }

    static Matrix4x4 Local(ObjectData o)
    {
        var t = o.GetComponent("Transform");
        Vector3 p = Vector3.Zero, r = Vector3.Zero, s = Vector3.One;
        if (t?.Get("localPosition") is { } pv && !pv.TryVector3(out p)) p = Vector3.Zero;
        if (t?.Get("localRotation") is { } rv && !rv.TryVector3(out r)) r = Vector3.Zero;
        if (t?.Get("localScale") is { } sv && !sv.TryVector3(out s)) s = Vector3.One;
        return Matrix4x4.CreateScale(s) * Matrix4x4.CreateFromQuaternion(Euler.ToQuaternion(r)) * Matrix4x4.CreateTranslation(p);
    }

    // ---- the side-by-side picture ----

    static (byte[] px, int width, int height) Compose(byte[] beforePx, byte[] afterPx, int w, int h, SceneData before, SceneData after,
        IReadOnlyCollection<ObjectId> changed, in Matrix4x4 viewProjection, string beforeLabel, string afterLabel)
    {
        int s = Math.Max(2, h / 180);           // label pixel size
        int bar = 11 * s, divider = Math.Max(2, w / 240);
        int cw = 2 * w + divider, ch = bar + h;
        var c = new Canvas(new byte[cw * ch * 4], cw, ch);
        c.Fill(0, 0, cw, ch, Ink);
        Blit(beforePx, w, h, c, 0, bar);
        Blit(afterPx, w, h, c, w + divider, bar);

        // labels: a dark bar over each half with its name and a strip of its outline colour
        int accent = Math.Max(2, s);
        c.Fill(0, bar - accent, w, accent, Amber);
        c.Fill(w + divider, bar - accent, w, accent, Green);
        Text(c, beforeLabel, 3 * s, 2 * s, s, Paper);
        Text(c, afterLabel, w + divider + 3 * s, 2 * s, s, Paper);

        // outlines: amber in before for objects removed or changed, green in after for objects added or changed
        int thick = Math.Max(2, h / 240);
        var points = new List<Vector3>();
        foreach (var id in changed)
        {
            if (before?.Contains(id) == true) Outline(c, before, id, viewProjection, 0, bar, w, h, thick, Amber, points);
            if (after?.Contains(id) == true) Outline(c, after, id, viewProjection, w + divider, bar, w, h, thick, Green, points);
        }
        return (c.Px, cw, ch);
    }

    static void Blit(byte[] src, int w, int h, Canvas c, int x0, int y0)
    {
        for (int y = 0; y < h; y++) Array.Copy(src, y * w * 4, c.Px, ((y0 + y) * c.W + x0) * 4, w * 4);
        for (int y = 0; y < h; y++)
            for (int x = 0; x < w; x++) c.Px[((y0 + y) * c.W + x0 + x) * 4 + 3] = 255;
    }

    /// <summary>Outlines the object's projected screen bounds within the half at (<paramref name="x0"/>,
    /// <paramref name="y0"/>) of size <paramref name="w"/>×<paramref name="h"/>, with a dark edge either side so it
    /// reads on any background.</summary>
    static void Outline(Canvas c, SceneData scene, ObjectId id, in Matrix4x4 viewProjection, int x0, int y0, int w, int h,
        int thick, Color32 color, List<Vector3> points)
    {
        points.Clear();
        AddPoints(scene, id, points);
        float minX = float.MaxValue, minY = float.MaxValue, maxX = float.MinValue, maxY = float.MinValue;
        foreach (var p in points)
        {
            var clip = Vector4.Transform(new Vector4(p, 1), viewProjection);
            float cwv = MathF.Max(clip.W, 0.05f);   // behind the eye: pushed to its edge (the framing keeps this rare)
            float sx = (clip.X / cwv * 0.5f + 0.5f) * w, sy = (0.5f - clip.Y / cwv * 0.5f) * h;
            minX = MathF.Min(minX, sx); maxX = MathF.Max(maxX, sx);
            minY = MathF.Min(minY, sy); maxY = MathF.Max(maxY, sy);
        }
        int pad = thick + 2;
        int l = (int)MathF.Floor(minX) - pad, t = (int)MathF.Floor(minY) - pad;
        int r = (int)MathF.Ceiling(maxX) + pad, b = (int)MathF.Ceiling(maxY) + pad;
        if (r < 0 || b < 0 || l >= w || t >= h) return;   // off screen
        l = Math.Max(l, 0); t = Math.Max(t, 0); r = Math.Min(r, w - 1); b = Math.Min(b, h - 1);
        var clipRect = (x0, y0, w, h);
        Rect(c, x0 + l - 1, y0 + t - 1, r - l + 3, b - t + 3, thick + 2, Ink, clipRect);
        Rect(c, x0 + l, y0 + t, r - l + 1, b - t + 1, thick, color, clipRect);
    }

    static void Rect(Canvas c, int x, int y, int w, int h, int thick, Color32 color, (int x, int y, int w, int h) clip)
    {
        thick = Math.Min(thick, Math.Min(w, h) / 2 + 1);
        c.Fill(x, y, w, thick, color, clip);
        c.Fill(x, y + h - thick, w, thick, color, clip);
        c.Fill(x, y, thick, h, color, clip);
        c.Fill(x + w - thick, y, thick, h, color, clip);
    }

    // ---- a few letters (5×7), enough for the labels (BEFORE, AFTER, MINE, THEIRS) ----

    static readonly Dictionary<char, byte[]> Glyphs = new()
    {
        ['A'] = new byte[] { 0b01110, 0b10001, 0b10001, 0b11111, 0b10001, 0b10001, 0b10001 },
        ['B'] = new byte[] { 0b11110, 0b10001, 0b10001, 0b11110, 0b10001, 0b10001, 0b11110 },
        ['E'] = new byte[] { 0b11111, 0b10000, 0b10000, 0b11110, 0b10000, 0b10000, 0b11111 },
        ['F'] = new byte[] { 0b11111, 0b10000, 0b10000, 0b11110, 0b10000, 0b10000, 0b10000 },
        ['H'] = new byte[] { 0b10001, 0b10001, 0b10001, 0b11111, 0b10001, 0b10001, 0b10001 },
        ['I'] = new byte[] { 0b01110, 0b00100, 0b00100, 0b00100, 0b00100, 0b00100, 0b01110 },
        ['M'] = new byte[] { 0b10001, 0b11011, 0b10101, 0b10101, 0b10001, 0b10001, 0b10001 },
        ['N'] = new byte[] { 0b10001, 0b11001, 0b10101, 0b10011, 0b10001, 0b10001, 0b10001 },
        ['O'] = new byte[] { 0b01110, 0b10001, 0b10001, 0b10001, 0b10001, 0b10001, 0b01110 },
        ['R'] = new byte[] { 0b11110, 0b10001, 0b10001, 0b11110, 0b10100, 0b10010, 0b10001 },
        ['S'] = new byte[] { 0b01111, 0b10000, 0b10000, 0b01110, 0b00001, 0b00001, 0b11110 },
        ['T'] = new byte[] { 0b11111, 0b00100, 0b00100, 0b00100, 0b00100, 0b00100, 0b00100 },
    };

    static void Text(Canvas c, string text, int x, int y, int scale, Color32 color)
    {
        foreach (char ch in text)
        {
            if (Glyphs.TryGetValue(ch, out var rows))
                for (int gy = 0; gy < 7; gy++)
                    for (int gx = 0; gx < 5; gx++)
                        if ((rows[gy] >> (4 - gx) & 1) != 0) c.Fill(x + gx * scale, y + gy * scale, scale, scale, color);
            x += 6 * scale;
        }
    }

    readonly record struct Color32(byte R, byte G, byte B);

    readonly record struct Canvas(byte[] Px, int W, int H)
    {
        public void Fill(int x, int y, int w, int h, Color32 c) => Fill(x, y, w, h, c, (0, 0, W, H));

        public void Fill(int x, int y, int w, int h, Color32 c, (int x, int y, int w, int h) clip)
        {
            int x1 = Math.Min(Math.Min(x + w, clip.x + clip.w), W), y1 = Math.Min(Math.Min(y + h, clip.y + clip.h), H);
            for (int py = Math.Max(Math.Max(y, clip.y), 0); py < y1; py++)
                for (int px = Math.Max(Math.Max(x, clip.x), 0); px < x1; px++)
                {
                    int i = (py * W + px) * 4;
                    Px[i] = c.R; Px[i + 1] = c.G; Px[i + 2] = c.B; Px[i + 3] = 255;
                }
        }
    }
}
