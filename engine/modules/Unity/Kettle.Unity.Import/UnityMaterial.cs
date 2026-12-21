using System.Numerics;
using Kettle.Render;
using StbImageSharp;

namespace Kettle.Unity.Import;

/// <summary>
/// A Unity material (class 21) as a glTF-style <see cref="MaterialData"/>: the base colour and map (URP's
/// <c>_BaseColor</c>/<c>_BaseMap</c> or the built-in <c>_Color</c>/<c>_MainTex</c>), metallic, smoothness, emission and
/// alpha clipping. Kettle's own shaders keep their look in extra properties (Kettle/Water's <c>_BodyColor</c>, Kettle/Foliage's
/// leaf colours, which are averaged into the base colour). Colours in .mat files are sRGB; glTF's factors are linear.
/// </summary>
public static class UnityMaterial
{
    public sealed class Textures
    {
        public readonly List<TextureData> List = new();
        readonly Dictionary<string, int> byGuid = new();
        public int MaxSize = 1024;
        public int Get(UnityProject project, string guid, Action<string> problem)
        {
            if (guid == null) return -1;
            if (byGuid.TryGetValue(guid, out int known)) return known;
            int index = -1;
            string rel = project.PathOf(guid);
            if (rel != null)
            {
                try
                {
                    var image = ImageResult.FromMemory(File.ReadAllBytes(project.FullPath(rel)), ColorComponents.RedGreenBlueAlpha);
                    var (w, h, rgba) = Shrink(image.Width, image.Height, image.Data, MaxSize);
                    bool srgb = !File.Exists(project.FullPath(rel) + ".meta") || !File.ReadAllText(project.FullPath(rel) + ".meta").Contains("sRGBTexture: 0");
                    List.Add(TextureData.WithMips(Path.GetFileNameWithoutExtension(rel), w, h, rgba, srgb));
                    index = List.Count - 1;
                }
                catch (Exception e) when (e is IOException or InvalidOperationException or ArgumentException or NotSupportedException)
                {
                    problem($"texture {rel}: {e.Message}");
                }
            }
            byGuid[guid] = index;
            return index;
        }
    }

    public static MaterialData Read(UnityObject mat, UnityProject project, Textures textures, Vector4 vertexColor, Action<string> problem)
    {
        var props = mat?.Body["m_SavedProperties"];
        var m = new MaterialData { Name = mat?.Body["m_Name"]?.Text ?? "default", Metallic = 0, Roughness = 0.8f };
        if (props == null) { m.BaseColor = vertexColor; return m; }
        var keywords = new HashSet<string>();
        foreach (var key in new[] { "m_ValidKeywords", "m_InvalidKeywords" })
            if (mat.Body[key] is YSeq ks) foreach (var k in ks.Items) if (k.Text != null) keywords.Add(k.Text);
        if (mat.Body["m_ShaderKeywords"]?.Text is string old) foreach (var k in old.Split(' ', StringSplitOptions.RemoveEmptyEntries)) keywords.Add(k);

        YNode Find(string list, string name)
        {
            if (props[list] is not YSeq seq) return null;
            foreach (var item in seq.Items) if (item is YMap im && im.Items.Count == 1 && im.Items[0].Key == name) return im.Items[0].Value;
            return null;
        }
        float? F(string name) => Find("m_Floats", name) is YNode n ? n.Float() : null;
        Vector4? C(string name) => Find("m_Colors", name) is YNode n ? new Vector4(n["r"].Float(), n["g"].Float(), n["b"].Float(), n["a"]?.Float(1) ?? 1) : null;

        Vector4 color = MainColor(C, F, keywords, out bool leaves);
        if (leaves) m.DoubleSided = true;
        m.BaseColor = new Vector4(Linear(color.X), Linear(color.Y), Linear(color.Z), color.W) * vertexColor;

        var tex = Find("m_TexEnvs", "_BaseMap") ?? Find("m_TexEnvs", "_MainTex");
        var texRef = UnityRef.Of(tex?["m_Texture"]);
        if (!texRef.IsNone && !texRef.BuiltIn && textures != null) m.BaseColorTexture = textures.Get(project, texRef.Guid, problem);

        m.Metallic = F("_Metallic") ?? 0;
        float? smooth = F("_Smoothness") ?? F("_Glossiness");
        if (smooth.HasValue) m.Roughness = 1 - smooth.Value;
        if (keywords.Contains("_EMISSION") && C("_EmissionColor") is Vector4 e) m.Emissive = new Vector3(Linear(e.X), Linear(e.Y), Linear(e.Z));
        if (keywords.Contains("_ALPHATEST_ON") || F("_AlphaClip") >= 0.5f || (m.BaseColorTexture >= 0 && keywords.Contains("_LEAVES")))
        { m.Alpha = Render.AlphaMode.Mask; m.AlphaCutoff = F("_Cutoff") ?? 0.5f; }
        else if (F("_Surface") >= 0.5f) m.Alpha = Render.AlphaMode.Blend;
        if (F("_Cull") is float cull && cull < 0.5f) m.DoubleSided = true;
        return m;
    }

    static Vector4 MainColor(Func<string, Vector4?> C, Func<string, float?> F, HashSet<string> keywords, out bool leaves)
    {
        Vector4 color = C("_BaseColor") ?? C("_Color") ?? C("_BodyColor") ?? Vector4.One;   // _BodyColor: Kettle/Water's
        leaves = keywords.Contains("_LEAVES") || F("_Leaves") >= 0.5f;
        if (!leaves) return color;
        // Kettle/Foliage: leaves take one of up to four colours by where they stand; use their average
        int count = Math.Clamp((int)MathF.Round(F("_LeafColorCount") ?? 1), 1, 4);
        var sum = Vector4.Zero;
        for (int i = 0; i < count; i++) sum += C("_LeafColor" + i) ?? color;
        return sum / count;
    }

    /// <summary>A material's main colour as authored, in sRGB (for built-in shapes, whose colours are authored that way).</summary>
    public static Vector4 SrgbColor(UnityObject mat)
    {
        var props = mat?.Body["m_SavedProperties"];
        if (props == null) return Vector4.One;
        var keywords = new HashSet<string>();
        if (mat.Body["m_ValidKeywords"] is YSeq ks) foreach (var k in ks.Items) if (k.Text != null) keywords.Add(k.Text);
        YNode Find(string list, string name)
        {
            if (props[list] is not YSeq seq) return null;
            foreach (var item in seq.Items) if (item is YMap im && im.Items.Count == 1 && im.Items[0].Key == name) return im.Items[0].Value;
            return null;
        }
        return MainColor(n => Find("m_Colors", n) is YNode c ? new Vector4(c["r"].Float(), c["g"].Float(), c["b"].Float(), c["a"]?.Float(1) ?? 1) : null,
            n => Find("m_Floats", n)?.Float(), keywords, out _);
    }

    public static float Linear(float s) => s <= 0.04045f ? s / 12.92f : MathF.Pow((s + 0.055f) / 1.055f, 2.4f);
    public static float Srgb(float l) => l <= 0.0031308f ? l * 12.92f : 1.055f * MathF.Pow(l, 1 / 2.4f) - 0.055f;

    static (int w, int h, byte[] rgba) Shrink(int w, int h, byte[] rgba, int max)
    {
        while ((w > max || h > max) && w > 1 && h > 1)
        {
            int nw = w / 2, nh = h / 2;
            var o = new byte[nw * nh * 4];
            for (int y = 0; y < nh; y++)
                for (int x = 0; x < nw; x++)
                    for (int c = 0; c < 4; c++)
                    {
                        int s = rgba[((2 * y) * w + 2 * x) * 4 + c] + rgba[((2 * y) * w + 2 * x + 1) * 4 + c] + rgba[((2 * y + 1) * w + 2 * x) * 4 + c] + rgba[((2 * y + 1) * w + 2 * x + 1) * 4 + c];
                        o[(y * nw + x) * 4 + c] = (byte)((s + 2) / 4);
                    }
            w = nw; h = nh; rgba = o;
        }
        return (w, h, rgba);
    }
}
