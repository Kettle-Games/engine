using System.Numerics;

namespace Kettle.UI;

/// <summary>What to draw this frame: quads, lines and text in points, in order, with clip rectangles. A point is
/// <see cref="Scale"/> pixels (the UI scale: 1 on a 100% display, 2 on a 200% one), so shells lay out in points and
/// look the same size on any display. Begin it each frame; drawing reuses its arrays (it only grows, so a steady UI
/// allocates nothing).</summary>
public sealed class UiCanvas
{
    public UiFont Font { get; private set; }
    /// <summary>The canvas in points (its pixels over <see cref="Scale"/>).</summary>
    public float Width { get; private set; }
    public float Height { get; private set; }
    public int PixelWidth { get; private set; }
    public int PixelHeight { get; private set; }
    /// <summary>Pixels per point. Set it with <see cref="SetFont"/>, whose glyphs are baked for it.</summary>
    public float Scale { get; private set; } = 1;
    /// <summary>Text runs this frame that didn't fit: wider than the rectangle they're centred in, or running past
    /// the clip's right edge (so cut off). A check reads it; 0 means nothing clipped.</summary>
    public int Overflows { get; private set; }
    /// <summary>When set, the first overflowing text of the frame is kept in <see cref="FirstOverflow"/> (checks only:
    /// it allocates).</summary>
    public bool RecordOverflows;
    public string FirstOverflow { get; private set; }
    UiVertex[] vertices = new UiVertex[6 * 4096];
    UiBatch[] batches = new UiBatch[64];
    int vertexCount, batchCount;
    Rect clip;

    public UiCanvas(UiFont font, float scale = 1) { Font = font; Scale = font?.Scale ?? scale; }

    /// <summary>A new font (a scale or theme change, never per frame): the canvas takes its scale.</summary>
    public void SetFont(UiFont font, float scale)
    {
        Font = font;
        Scale = font?.Scale ?? scale;
    }

    public ReadOnlySpan<UiVertex> Vertices => vertices.AsSpan(0, vertexCount);
    public ReadOnlySpan<UiBatch> Batches => batches.AsSpan(0, batchCount);
    public int Quads => vertexCount / 6;

    /// <summary>Starts a frame on a target of <paramref name="pixelWidth"/> × <paramref name="pixelHeight"/> pixels.</summary>
    public void Begin(int pixelWidth, int pixelHeight)
    {
        PixelWidth = pixelWidth; PixelHeight = pixelHeight;
        Width = pixelWidth / Scale; Height = pixelHeight / Scale;
        vertexCount = 0; batchCount = 0;
        Overflows = 0; FirstOverflow = null; BackdropQuads = 0;
        clip = new Rect(0, 0, Width, Height);
        backdrop = false;
        NewBatch();
    }

    /// <summary>Clips what follows to <paramref name="r"/> (the whole canvas: <see cref="NoClip"/>).</summary>
    public void Clip(Rect r) { clip = r; NewBatch(); }
    /// <summary>The clip now in force.</summary>
    public Rect Clipped => clip;
    /// <summary>Clips to the part of <paramref name="r"/> inside the current clip; returns the clip to restore.</summary>
    public Rect ClipWithin(Rect r)
    {
        var was = clip;
        float x = Math.Max(r.X, clip.X), y = Math.Max(r.Y, clip.Y);
        Clip(new Rect(x, y, Math.Max(0, Math.Min(r.Right, clip.Right) - x), Math.Max(0, Math.Min(r.Bottom, clip.Bottom) - y)));
        return was;
    }
    public void NoClip() => Clip(new Rect(0, 0, Width, Height));

    void NewBatch()
    {
        if (batchCount > 0 && batches[batchCount - 1].Count == 0) { batches[batchCount - 1].Clip = clip; return; }
        if (batchCount == batches.Length) Array.Resize(ref batches, batches.Length * 2);
        batches[batchCount++] = new UiBatch { First = vertexCount, Count = 0, Clip = clip };
    }

    void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Vector2 ua, Vector2 ub, Vector2 uc, Vector2 ud, Vector4 color)
        => Quad(a, b, c, d, ua, ub, uc, ud, color, color, color, color);

    void Quad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Vector2 ua, Vector2 ub, Vector2 uc, Vector2 ud, Vector4 ca, Vector4 cb, Vector4 cc, Vector4 cd)
    {
        if (backdrop)
        {
            // the panel's own alpha rides in u (see ui.hlsl), the same at every corner of the fill
            float q = 2 * MathF.Round(Math.Clamp(backdropTint, 0, 1) * 63);
            ua = BackdropUv(a) - new Vector2(q, 0); ub = BackdropUv(b) - new Vector2(q, 0);
            uc = BackdropUv(c) - new Vector2(q, 0); ud = BackdropUv(d) - new Vector2(q, 0);
            BackdropQuads++;
        }
        if (vertexCount + 6 > vertices.Length) Array.Resize(ref vertices, vertices.Length * 2);
        var v = vertices.AsSpan(vertexCount, 6);
        v[0] = new UiVertex { Position = a, Uv = ua, Color = ca };
        v[1] = new UiVertex { Position = b, Uv = ub, Color = cb };
        v[2] = new UiVertex { Position = c, Uv = uc, Color = cc };
        v[3] = new UiVertex { Position = a, Uv = ua, Color = ca };
        v[4] = new UiVertex { Position = c, Uv = uc, Color = cc };
        v[5] = new UiVertex { Position = d, Uv = ud, Color = cd };
        vertexCount += 6;
        batches[batchCount - 1].Count += 6;
    }

    static Vector4 V(Color c) => new(c.r, c.g, c.b, c.a);

    // ---- the backdrop seam ----
    // A glass fill (a Frost panel) marks its vertices with a texture coordinate below zero that carries where it is
    // on screen, uv = -(1 + position / size), so -1..-2 across the canvas, with u further down by twice the panel's
    // alpha in 64ths. When the renderer hands the overlay its blurred picture, the ui shader draws the panel as that
    // blur with the panel's colour over it; otherwise its clamping sampler reads the atlas's white corner, which is
    // exactly a solid fill.
    bool backdrop;
    float backdropTint;
    /// <summary>Glass quads drawn this frame (the overlay asks the renderer for its blur while there are any).</summary>
    public int BackdropQuads { get; private set; }

    /// <summary>The backdrop coordinate of a canvas point (see the seam above).</summary>
    public Vector2 BackdropUv(Vector2 p) => new(-1 - p.X / MathF.Max(1, Width), -1 - p.Y / MathF.Max(1, Height));

    Vector2 WhitePoint => Font?.White ?? UiFont.WhiteFor(512);

    // ---- pictures: colour tiles from an atlas (the editor's thumbnails) ----

    /// <summary>Where pictures are kept (the overlay's atlas); null when nothing draws them (no renderer).</summary>
    public IPictureAtlas PictureAtlas;
    /// <summary>What gives a picture for a key (a file's path); null: none.</summary>
    public IPictureSource Pictures;

    /// <summary>Draws atlas tile <paramref name="slot"/> over <paramref name="r"/>, tinted by <paramref name="tint"/>.</summary>
    public void Picture(Rect r, int slot, Color tint)
    {
        if (PictureAtlas == null) return;
        var uv = PictureAtlas.PictureUv(slot);
        float u0 = uv.X + 2, u1 = uv.Right + 2;
        Quad(new(r.X, r.Y), new(r.Right, r.Y), new(r.Right, r.Bottom), new(r.X, r.Bottom),
            new(u0, uv.Y), new(u1, uv.Y), new(u1, uv.Bottom), new(u0, uv.Bottom), V(tint));
    }

    /// <summary>Draws the picture for <paramref name="key"/> if there is one yet (asking for it makes it, a little
    /// later); false while there isn't.</summary>
    /// <summary>Whether a picture is ready for <paramref name="key"/>.</summary>
    public bool HasPicture(string key) => PictureAtlas != null && Pictures != null && Pictures.TryGet(key, out _);

    public bool Picture(Rect r, string key, Color tint)
    {
        if (PictureAtlas == null || Pictures == null || !Pictures.TryGet(key, out int slot)) return false;
        Picture(r, slot, tint);
        return true;
    }

    /// <summary>Like <see cref="Picture(Rect, string, Color)"/>, for a picture of <paramref name="r"/>'s own shape (a
    /// wide one is letterboxed in its square tile): only the tile's middle part that shape covers is drawn.</summary>
    public bool PictureCropped(Rect r, string key, Color tint)
    {
        if (PictureAtlas == null || Pictures == null || !Pictures.TryGet(key, out int slot)) return false;
        var uv = PictureAtlas.PictureUv(slot);
        float u0 = uv.X + 2, u1 = uv.Right + 2, v0 = uv.Y, v1 = uv.Bottom;
        if (r.W > r.H && r.W > 0) { float band = uv.H * r.H / r.W; v0 = uv.Y + (uv.H - band) / 2; v1 = v0 + band; }
        else if (r.H > r.W && r.H > 0) { float band = uv.W * r.W / r.H; u0 = uv.X + 2 + (uv.W - band) / 2; u1 = u0 + band; }
        Quad(new(r.X, r.Y), new(r.Right, r.Y), new(r.Right, r.Bottom), new(r.X, r.Bottom),
            new(u0, v0), new(u1, v0), new(u1, v1), new(u0, v1), V(tint));
        return true;
    }

    /// <summary>Draws the image file <paramref name="key"/> from a wide slot (16:9, sharper than a tile), cropped to
    /// <paramref name="r"/>'s shape; false until it is loaded (asking loads it).</summary>
    public bool PictureWide(Rect r, string key, Color tint)
    {
        if (PictureAtlas == null || Pictures == null || !Pictures.TryGetWide(key, out int slot)) return false;
        var uv = PictureAtlas.WidePictureUv(slot);
        float u0 = uv.X + 2, u1 = uv.Right + 2, v0 = uv.Y, v1 = uv.Bottom;
        float shape = r.H > 0 ? r.W / r.H : 16f / 9, pic = 16f / 9;
        if (shape > pic) { float band = uv.H * pic / shape; v0 = uv.Y + (uv.H - band) / 2; v1 = v0 + band; }
        else if (shape < pic) { float band = uv.W * shape / pic; u0 += (uv.W - band) / 2; u1 = u0 + band; }
        Quad(new(r.X, r.Y), new(r.Right, r.Y), new(r.Right, r.Bottom), new(r.X, r.Bottom),
            new(u0, v0), new(u1, v0), new(u1, v1), new(u0, v1), V(tint));
        return true;
    }

    /// <summary>A rectangle of glass: a fill marked to show the blurred scene behind it once the renderer offers one
    /// (see the backdrop seam), or a plain fill when it has none.</summary>
    public void GlassFill(Rect r, Color color)
    {
        backdrop = true; backdropTint = color.a;
        Fill(r, color);
        backdrop = false;
    }

    public void Fill(Rect r, Color color)
    {
        var w = WhitePoint;
        Quad(new(r.X, r.Y), new(r.Right, r.Y), new(r.Right, r.Bottom), new(r.X, r.Bottom), w, w, w, w, V(color));
    }

    /// <summary>A filled four-cornered shape (corners in order round it): a ground cell seen in perspective.</summary>
    public void FillQuad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color color)
    {
        var w = WhitePoint;
        Quad(a, b, c, d, w, w, w, w, V(color));
    }

    /// <summary>A four-cornered shape with a colour at each corner, blended across it (a brush's soft wash).</summary>
    public void FillQuad(Vector2 a, Vector2 b, Vector2 c, Vector2 d, Color ca, Color cb, Color cc, Color cd)
    {
        var w = WhitePoint;
        Quad(a, b, c, d, w, w, w, w, V(ca), V(cb), V(cc), V(cd));
    }

    const int CornerSteps = 8;
    static readonly Vector2[] Arc = MakeArc();
    static Vector2[] MakeArc()
    {
        // a quarter circle from pointing left (-1, 0) to pointing up (0, -1)
        var a = new Vector2[CornerSteps + 1];
        for (int i = 0; i <= CornerSteps; i++)
        {
            float t = MathF.PI / 2 * i / CornerSteps;
            a[i] = new Vector2(-MathF.Cos(t), -MathF.Sin(t));
        }
        return a;
    }

    /// <summary>A rounded rectangle, its edge smoothed over one pixel. <paramref name="feather"/> (points) widens
    /// the fade to transparent outside it: a soft shadow.</summary>
    public void RoundFill(Rect r, float radius, Color color, float feather = 0, bool backdrop = false)
    {
        this.backdrop = backdrop; backdropTint = color.a;
        try { RoundFillQuads(r, radius, color, feather); } finally { this.backdrop = false; }
    }

    void RoundFillQuads(Rect r, float radius, Color color, float feather)
    {
        radius = MathF.Max(0, MathF.Min(radius, MathF.Min(r.W, r.H) / 2));
        float aa = 1 / Scale, fade = MathF.Max(feather, aa);
        // the inside shrinks by half the fade, so the colour's edge sits on the rectangle's edge
        float shrink = feather > 0 ? 0 : aa / 2;
        var inner = new Rect(r.X + shrink, r.Y + shrink, MathF.Max(0, r.W - 2 * shrink), MathF.Max(0, r.H - 2 * shrink));
        float rad = MathF.Max(0, radius - shrink);
        var w = WhitePoint;
        var solid = V(color);
        var clear = solid with { W = 0 };
        // the middle: a cross of two rectangles
        Quad(new(inner.X + rad, inner.Y), new(inner.Right - rad, inner.Y), new(inner.Right - rad, inner.Bottom), new(inner.X + rad, inner.Bottom), w, w, w, w, solid);
        if (rad > 0)
        {
            Quad(new(inner.X, inner.Y + rad), new(inner.X + rad, inner.Y + rad), new(inner.X + rad, inner.Bottom - rad), new(inner.X, inner.Bottom - rad), w, w, w, w, solid);
            Quad(new(inner.Right - rad, inner.Y + rad), new(inner.Right, inner.Y + rad), new(inner.Right, inner.Bottom - rad), new(inner.Right - rad, inner.Bottom - rad), w, w, w, w, solid);
        }
        // the edges' fades
        Quad(new(inner.X + rad, inner.Y - fade), new(inner.Right - rad, inner.Y - fade), new(inner.Right - rad, inner.Y), new(inner.X + rad, inner.Y), w, w, w, w, clear, clear, solid, solid);
        Quad(new(inner.X + rad, inner.Bottom), new(inner.Right - rad, inner.Bottom), new(inner.Right - rad, inner.Bottom + fade), new(inner.X + rad, inner.Bottom + fade), w, w, w, w, solid, solid, clear, clear);
        Quad(new(inner.X - fade, inner.Y + rad), new(inner.X, inner.Y + rad), new(inner.X, inner.Bottom - rad), new(inner.X - fade, inner.Bottom - rad), w, w, w, w, clear, solid, solid, clear);
        Quad(new(inner.Right, inner.Y + rad), new(inner.Right + fade, inner.Y + rad), new(inner.Right + fade, inner.Bottom - rad), new(inner.Right, inner.Bottom - rad), w, w, w, w, solid, clear, clear, solid);
        // the corners: a fan and its fade, each a run of quads
        Span<Vector2> centres = stackalloc Vector2[4];
        centres[0] = new(inner.X + rad, inner.Y + rad); centres[1] = new(inner.Right - rad, inner.Y + rad);
        centres[2] = new(inner.Right - rad, inner.Bottom - rad); centres[3] = new(inner.X + rad, inner.Bottom - rad);
        for (int corner = 0; corner < 4; corner++)
        {
            var c = centres[corner];
            for (int i = 0; i < CornerSteps; i++)
            {
                var d0 = Turn(Arc[i], corner); var d1 = Turn(Arc[i + 1], corner);
                var p0 = c + d0 * rad; var p1 = c + d1 * rad;
                if (rad > 0) Quad(c, p0, p1, p1, w, w, w, w, solid);
                Quad(p0, p0 + d0 * fade, p1 + d1 * fade, p1, w, w, w, w, solid, clear, clear, solid);
            }
        }
    }

    /// <summary>A rounded rectangle's edge, <paramref name="thickness"/> wide, inside <paramref name="r"/>
    /// (a ring: someone's field highlight, the selection's outline).</summary>
    public void RoundOutline(Rect r, float radius, Color color, float thickness = 1)
    {
        radius = MathF.Max(thickness, MathF.Min(radius, MathF.Min(r.W, r.H) / 2));
        float t = thickness;
        Fill(new Rect(r.X + radius, r.Y, r.W - 2 * radius, t), color);
        Fill(new Rect(r.X + radius, r.Bottom - t, r.W - 2 * radius, t), color);
        Fill(new Rect(r.X, r.Y + radius, t, r.H - 2 * radius), color);
        Fill(new Rect(r.Right - t, r.Y + radius, t, r.H - 2 * radius), color);
        var w = WhitePoint;
        var solid = V(color);
        Span<Vector2> centres = stackalloc Vector2[4];
        centres[0] = new(r.X + radius, r.Y + radius); centres[1] = new(r.Right - radius, r.Y + radius);
        centres[2] = new(r.Right - radius, r.Bottom - radius); centres[3] = new(r.X + radius, r.Bottom - radius);
        for (int corner = 0; corner < 4; corner++)
        {
            var c = centres[corner];
            for (int i = 0; i < CornerSteps; i++)
            {
                var d0 = Turn(Arc[i], corner); var d1 = Turn(Arc[i + 1], corner);
                Quad(c + d0 * radius, c + d1 * radius, c + d1 * (radius - t), c + d0 * (radius - t), w, w, w, w, solid);
            }
        }
    }

    /// <summary>A direction of the top-left corner's arc turned to corner 0..3 (clockwise from top left).</summary>
    static Vector2 Turn(Vector2 d, int corner) => corner switch
    {
        0 => d,
        1 => new Vector2(-d.Y, d.X),
        2 => -d,
        _ => new Vector2(d.Y, -d.X),
    };

    /// <summary>When its alpha is above 0, text gets this shadow, a point below it (legible over any picture).</summary>
    public Color TextShadow;

    public void Outline(Rect r, Color color, float thickness = 1)
    {
        Fill(new Rect(r.X, r.Y, r.W, thickness), color);
        Fill(new Rect(r.X, r.Bottom - thickness, r.W, thickness), color);
        Fill(new Rect(r.X, r.Y + thickness, thickness, r.H - 2 * thickness), color);
        Fill(new Rect(r.Right - thickness, r.Y + thickness, thickness, r.H - 2 * thickness), color);
    }

    public void Line(Vector2 a, Vector2 b, Color color, float thickness = 1)
    {
        var d = b - a;
        float len = d.Length();
        if (len < 1e-4f) return;
        var n = new Vector2(-d.Y, d.X) / len * (thickness / 2);
        var w = WhitePoint;
        Quad(a + n, b + n, b - n, a - n, w, w, w, w, V(color));
    }

    /// <summary>A sprite the font baked (an icon) centred on <paramref name="centre"/>, at the baked size nearest
    /// <paramref name="points"/>, tinted <paramref name="color"/>; its corner sits on a whole pixel so it stays as sharp
    /// as it was baked. False when the font has no such sprite.</summary>
    public bool Sprite(int image, int layer, Vector2 centre, float points, Color color)
    {
        if (Font == null) return false;
        ref readonly var g = ref Font.Sprite(image, layer, points);
        if (g.W <= 0) return false;
        float s = Scale;
        float x = MathF.Round((centre.X - g.W / 2) * s) / s, y = MathF.Round((centre.Y - g.H / 2) * s) / s;
        Quad(new(x, y), new(x + g.W, y), new(x + g.W, y + g.H), new(x, y + g.H),
             new(g.U0, g.V0), new(g.U1, g.V0), new(g.U1, g.V1), new(g.U0, g.V1), V(color));
        return true;
    }

    /// <summary>Text with its top-left corner at (x, y); returns its width. No font: nothing is drawn.</summary>
    public float Text(float x, float y, ReadOnlySpan<char> text, Color color, TextSize size = TextSize.Normal)
    {
        if (Font == null) return 0;
        // glyphs start on whole pixels, so they stay as sharp as they were baked
        float s = Scale;
        float pen = MathF.Round(x * s) / s, baseline = MathF.Round((y + Font.Ascent(size)) * s) / s;
        if (TextShadow.a > 0)
        {
            // every shadow first, so no shadow falls on a letter
            var sc = V(TextShadow) with { W = TextShadow.a * color.a };
            float sp = pen, sb = baseline + MathF.Max(1, MathF.Round(s)) / s;
            foreach (char ch in text)
            {
                ref readonly var g = ref Font.Get(ch, size);
                if (g.W > 0)
                {
                    float gx = sp + g.X, gy = sb + g.Y;
                    Quad(new(gx, gy), new(gx + g.W, gy), new(gx + g.W, gy + g.H), new(gx, gy + g.H),
                         new(g.U0, g.V0), new(g.U1, g.V0), new(g.U1, g.V1), new(g.U0, g.V1), sc);
                }
                sp += g.Advance;
            }
        }
        var c = V(color);
        foreach (char ch in text)
        {
            ref readonly var g = ref Font.Get(ch, size);
            if (g.W > 0)
            {
                float gx = pen + g.X, gy = baseline + g.Y;
                Quad(new(gx, gy), new(gx + g.W, gy), new(gx + g.W, gy + g.H), new(gx, gy + g.H),
                     new(g.U0, g.V0), new(g.U1, g.V0), new(g.U1, g.V1), new(g.U0, g.V1), c);
            }
            pen += g.Advance;
        }
        if (pen > clip.Right + 0.5f && x < clip.Right) Overflow(text);
        return pen - x;
    }

    /// <summary>Text turned a quarter: <paramref name="up"/> reads bottom to top, starting at (x, y) with the line's
    /// top on the left (a tab on the left edge); otherwise top to bottom from (x, y) with its top on the right (a tab
    /// on the right edge). Either way it fills x .. x + line height across. Returns its length.</summary>
    public float TextTurned(float x, float y, ReadOnlySpan<char> text, Color color, bool up, TextSize size = TextSize.Normal)
    {
        if (Font == null) return 0;
        float lh = Font.LineHeight(size), asc = Font.Ascent(size), pen = 0;
        var c = V(color);
        // text space (u along the line, v down from its top) to the screen
        Vector2 At(float u, float v) => up ? new Vector2(x + v, y - u) : new Vector2(x + lh - v, y + u);
        foreach (char ch in text)
        {
            ref readonly var g = ref Font.Get(ch, size);
            if (g.W > 0)
            {
                float gu = pen + g.X, gv = asc + g.Y;
                Quad(At(gu, gv), At(gu + g.W, gv), At(gu + g.W, gv + g.H), At(gu, gv + g.H),
                     new(g.U0, g.V0), new(g.U1, g.V0), new(g.U1, g.V1), new(g.U0, g.V1), c);
            }
            pen += g.Advance;
        }
        return pen;
    }

    void Overflow(ReadOnlySpan<char> text)
    {
        Overflows++;
        if (RecordOverflows && FirstOverflow == null) FirstOverflow = text.ToString();
    }

    /// <summary>Text centred in a rectangle.</summary>
    public void TextIn(Rect r, ReadOnlySpan<char> text, Color color, TextSize size = TextSize.Normal)
    {
        if (Font == null) return;
        float w = Font.Measure(text, size), h = Font.LineHeight(size);
        if (w > r.W + 0.5f) Overflow(text);
        Text(r.X + (r.W - w) / 2, r.Y + (r.H - h) / 2, text, color, size);
    }

    /// <summary>Text wrapped at spaces to lines no wider than <paramref name="maxW"/>. Returns how many lines it took.</summary>
    public int TextWrap(float x, float y, float maxW, ReadOnlySpan<char> text, Color color, TextSize size = TextSize.Normal, float lineH = 0)
    {
        if (lineH <= 0) lineH = LineHeight(size);
        int lines = 0;
        while (text.Length > 0)
        {
            int end = text.Length;
            if (Measure(text, size) > maxW)
            {
                // the last space that keeps the line within maxW (else the first space: a word too long goes alone)
                int fit = -1;
                for (int i = 0; i < text.Length; i++)
                    if (text[i] == ' ') { if (Measure(text[..i], size) <= maxW) fit = i; else break; }
                if (fit < 0) fit = text.IndexOf(' ');
                if (fit > 0) end = fit;
            }
            Text(x, y + lines * lineH, text[..end], color, size);
            lines++;
            text = end < text.Length ? text[(end + 1)..] : default;
        }
        return lines;
    }

    /// <summary>Text cut to <paramref name="maxW"/> with an ellipsis when it doesn't fit ("Atmosphere Gr…"). Returns its width.</summary>
    public float TextFit(float x, float y, float maxW, ReadOnlySpan<char> text, Color color, TextSize size = TextSize.Normal)
    {
        if (Measure(text, size) <= maxW) return Text(x, y, text, color, size);
        float dots = Measure("…", size);
        int n = text.Length;
        while (n > 0 && Measure(text[..n], size) + dots > maxW) n--;
        while (n > 0 && text[n - 1] == ' ') n--;
        float w = Text(x, y, text[..n], color, size);
        return w + Text(x + w, y, "…", color, size);
    }

    public float Measure(ReadOnlySpan<char> text, TextSize size = TextSize.Normal) => Font?.Measure(text, size) ?? text.Length * 8;
    public float LineHeight(TextSize size = TextSize.Normal) => Font?.LineHeight(size) ?? 16;
}
