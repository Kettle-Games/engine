using System.Numerics;

namespace Kettle.UI;

/// <summary>What to draw this frame: quads, lines and text in pixels, in order, with clip rectangles. Begin it each
/// frame; drawing reuses its arrays (it only grows, so a steady UI allocates nothing).</summary>
public sealed class UiCanvas
{
    public UiFont Font { get; }
    public int Width { get; private set; }
    public int Height { get; private set; }
    UiVertex[] vertices = new UiVertex[6 * 4096];
    UiBatch[] batches = new UiBatch[64];
    int vertexCount, batchCount;
    Rect clip;

    public UiCanvas(UiFont font) { Font = font; }

    public ReadOnlySpan<UiVertex> Vertices => vertices.AsSpan(0, vertexCount);
    public ReadOnlySpan<UiBatch> Batches => batches.AsSpan(0, batchCount);
    public int Quads => vertexCount / 6;

    public void Begin(int width, int height)
    {
        Width = width; Height = height;
        vertexCount = 0; batchCount = 0;
        clip = new Rect(0, 0, width, height);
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
    {
        if (vertexCount + 6 > vertices.Length) Array.Resize(ref vertices, vertices.Length * 2);
        var v = vertices.AsSpan(vertexCount, 6);
        v[0] = new UiVertex { Position = a, Uv = ua, Color = color };
        v[1] = new UiVertex { Position = b, Uv = ub, Color = color };
        v[2] = new UiVertex { Position = c, Uv = uc, Color = color };
        v[3] = new UiVertex { Position = a, Uv = ua, Color = color };
        v[4] = new UiVertex { Position = c, Uv = uc, Color = color };
        v[5] = new UiVertex { Position = d, Uv = ud, Color = color };
        vertexCount += 6;
        batches[batchCount - 1].Count += 6;
    }

    static Vector4 V(Color c) => new(c.r, c.g, c.b, c.a);

    public void Fill(Rect r, Color color)
    {
        var w = UiFont.White;
        Quad(new(r.X, r.Y), new(r.Right, r.Y), new(r.Right, r.Bottom), new(r.X, r.Bottom), w, w, w, w, V(color));
    }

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
        var w = UiFont.White;
        Quad(a + n, b + n, b - n, a - n, w, w, w, w, V(color));
    }

    /// <summary>Text with its top-left corner at (x, y); returns its width. No font: nothing is drawn.</summary>
    public float Text(float x, float y, ReadOnlySpan<char> text, Color color, TextSize size = TextSize.Normal)
    {
        if (Font == null) return 0;
        float pen = MathF.Round(x), baseline = MathF.Round(y + Font.Ascent(size));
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
        return pen - x;
    }

    /// <summary>Text centred in a rectangle.</summary>
    public void TextIn(Rect r, ReadOnlySpan<char> text, Color color, TextSize size = TextSize.Normal)
    {
        if (Font == null) return;
        float w = Font.Measure(text, size), h = Font.LineHeight(size);
        Text(r.X + (r.W - w) / 2, r.Y + (r.H - h) / 2, text, color, size);
    }

    public float Measure(ReadOnlySpan<char> text, TextSize size = TextSize.Normal) => Font?.Measure(text, size) ?? text.Length * 8;
    public float LineHeight(TextSize size = TextSize.Normal) => Font?.LineHeight(size) ?? 16;
}
