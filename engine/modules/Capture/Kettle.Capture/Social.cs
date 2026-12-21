using System.Globalization;

namespace Kettle.Capture;

/// <summary>
/// One shape a social platform takes, made from a recorded run (or the replay buffer's last seconds): its size, the
/// longest it may run, and the render settings for it. Cameras are reframed to the shape, keeping the area they see
/// rather than cropping. The sound is brought to −14 LUFS (what streaming platforms normalise to), its peak held at
/// −1 dBFS. The UI is drawn unless asked otherwise.
/// </summary>
public sealed record SocialPreset(string Name, int Width, int Height, double MaxSeconds, string For)
{
    public const double TargetLufs = -14;

    /// <summary>9:16 for short vertical video, 1:1 for feeds, 16:9 for wide players (lengths each allows at most).</summary>
    public static readonly IReadOnlyList<SocialPreset> All =
    [
        new("vertical", 1080, 1920, 60, "9:16 short vertical video (Shorts, Reels, TikTok)"),
        new("square", 1080, 1080, 60, "1:1 for feeds"),
        new("wide", 1920, 1080, 140, "16:9 for wide players (X's 2 min 20 s limit)"),
    ];

    /// <summary>A preset by name (vertical, square, wide, or 9:16, 1:1, 16:9).</summary>
    public static SocialPreset Find(string name) => name?.ToLowerInvariant() switch
    {
        "vertical" or "9:16" or "portrait" => All[0],
        "square" or "1:1" => All[1],
        "wide" or "16:9" or "landscape" => All[2],
        _ => throw new ArgumentException($"no social preset \"{name}\": {string.Join(", ", All.Select(p => p.Name))}"),
    };

    public float Aspect => (float)Width / Height;

    /// <summary>The settings to render this preset at 1/<paramref name="scale"/> of its size (1: full size), the
    /// game framed for <paramref name="framedAspect"/>, with or without the UI.</summary>
    public RenderSettings Settings(float framedAspect = 16 / 9f, bool ui = true, int scale = 1, int supersample = 1)
    {
        if (scale < 1) throw new ArgumentException("scale is 1 or more");
        return new RenderSettings
        {
            Width = Even(Width / scale), Height = Even(Height / scale), Supersample = supersample,
            Layers = ui ? "all" : "no-ui",
            FramedAspect = MathF.Abs(framedAspect - Aspect) < 1e-3f ? 0 : framedAspect,
            TargetLufs = TargetLufs,
        };
        static int Even(int v) => Math.Max(2, v & ~1);
    }

    /// <summary>The seconds asked for held to the preset's limit, with a note when they were cut.</summary>
    public double Length(double asked, out string note)
    {
        note = asked > MaxSeconds ? string.Create(CultureInfo.InvariantCulture, $"{Name} runs at most {MaxSeconds:0} s: {asked:0.#} s cut to {MaxSeconds:0}") : null;
        return Math.Min(asked, MaxSeconds);
    }
}
