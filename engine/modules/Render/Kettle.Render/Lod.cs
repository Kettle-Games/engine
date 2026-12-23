using System.Numerics;

namespace Kettle.Render;

public enum LODFadeMode { None, CrossFade, SpeedTree }

/// <summary>One level of a <see cref="LODGroup"/>: drawn while the group is at least
/// <see cref="screenRelativeTransitionHeight"/> of the screen's height.</summary>
[Serializable]
public struct LOD
{
    public float screenRelativeTransitionHeight;
    public float fadeTransitionWidth;
    public Renderer[] renderers;

    public LOD(float screenRelativeTransitionHeight, Renderer[] renderers)
    {
        this.screenRelativeTransitionHeight = screenRelativeTransitionHeight;
        fadeTransitionWidth = 0;
        this.renderers = renderers;
    }
}

/// <summary>
/// Unity's LODGroup: levels of detail, most detailed first. Each camera's frame picks the first level whose
/// transition height the group still fills (its <see cref="size"/>, seen from the camera, over the screen's height,
/// times <see cref="QualitySettings.lodBias"/>); the other levels' renderers aren't drawn, and past the last level
/// none are. Shadows follow the main camera's choice. With <see cref="LODFadeMode.CrossFade"/>, a level's
/// <see cref="LOD.fadeTransitionWidth"/> (a share of its range of heights, at its far end) cross-fades it with the
/// next level (or with nothing, past the last) by a screen-door dither: the two draw complementary pixels, the
/// next one's share growing as the group shrinks. Only the fading-out level casts shadows meanwhile. The fade
/// follows the size on screen, also with <see cref="animateCrossFading"/> (Unity fades that one over time).
/// </summary>
public sealed class LODGroup : Behaviour
{
    /// <summary>The group's centre, in its object's space.</summary>
    public Vector3 localReferencePoint;
    /// <summary>The group's size, in its object's space (the largest side of the box round its renderers).</summary>
    public float size = 1;
    public LODFadeMode fadeMode;
    public bool animateCrossFading;
    [SerializeField] LOD[] lods = [];

    int forced = -1;
    /// <summary>The level drawn by the last camera that looked (-1: none, past the last level).</summary>
    internal int current = -1;

    public int lodCount => lods.Length;

    public LOD[] GetLODs()
    {
        var copy = (LOD[])lods.Clone();
        for (int i = 0; i < copy.Length; i++) copy[i].renderers = (Renderer[])copy[i].renderers?.Clone();
        return copy;
    }

    public void SetLODs(LOD[] value)
    {
        Show();   // renderers left out are no longer the group's to hide
        lods = value == null ? [] : (LOD[])value.Clone();
        for (int i = 0; i < lods.Length; i++) lods[i].renderers = (Renderer[])lods[i].renderers?.Clone() ?? [];
    }

    /// <summary>Draws level <paramref name="index"/> whatever the distance; -1 goes back to choosing by size on screen.</summary>
    public void ForceLOD(int index) => forced = index;

    /// <summary>Fits <see cref="localReferencePoint"/> and <see cref="size"/> round the levels' renderers.</summary>
    public void RecalculateBounds()
    {
        Bounds? box = null;
        foreach (var l in lods)
            foreach (var r in l.renderers ?? [])
            {
                if (r == null || r.isDestroyed) continue;
                var b = r.bounds;
                if (box is { } have) { have.Encapsulate(b); box = have; } else box = b;
            }
        if (box is not { } world) return;
        Matrix4x4.Invert(transform.localToWorldMatrix, out var toLocal);
        localReferencePoint = Vector3.Transform(world.center, toLocal);
        float scale = Scale(transform.localToWorldMatrix);
        size = MathF.Max(world.size.X, MathF.Max(world.size.Y, world.size.Z)) / MathF.Max(scale, 1e-6f);
    }

    static float Scale(in Matrix4x4 m) => MathF.Sqrt(MathF.Max(new Vector3(m.M11, m.M12, m.M13).LengthSquared(),
        MathF.Max(new Vector3(m.M21, m.M22, m.M23).LengthSquared(), new Vector3(m.M31, m.M32, m.M33).LengthSquared())));

    /// <summary>The group's height on screen over the screen's: <paramref name="focal"/> is the projection's M22 / 2
    /// (1 / (2 tan(fov / 2)), or 1 / (2 × orthographic size)).</summary>
    internal float ScreenHeight(in Matrix4x4 world, Vector3 eye, float focal, bool orthographic)
    {
        float s = size * Scale(world) * focal;
        if (orthographic) return s;
        float d = Vector3.Distance(Vector3.Transform(localReferencePoint, world), eye);
        return s / MathF.Max(d, 1e-4f);
    }

    /// <summary>Chooses this camera's level and hides the others' renderers.</summary>
    internal void Choose(in Matrix4x4 world, Vector3 eye, float focal, bool orthographic)
    {
        int level;
        if (forced >= 0) level = Math.Min(forced, lods.Length - 1);
        else
        {
            float h = ScreenHeight(world, eye, focal, orthographic) * QualitySettings.lodBias;
            level = -1;
            for (int i = 0; i < lods.Length; i++)
                if (h >= lods[i].screenRelativeTransitionHeight) { level = i; break; }
            if (level >= 0) level = Math.Min(Math.Max(level, QualitySettings.maximumLODLevel), lods.Length - 1);
        }
        current = level;
        // cross-fading: how far into the level's fade zone the group is (1: not fading)
        float fade = 1;
        if (fadeMode == LODFadeMode.CrossFade && forced < 0 && level >= 0 && level >= QualitySettings.maximumLODLevel)
        {
            float h = ScreenHeight(world, eye, focal, orthographic) * QualitySettings.lodBias;
            float low = lods[level].screenRelativeTransitionHeight;
            float high = level == 0 ? 1 : lods[level - 1].screenRelativeTransitionHeight;
            float zone = lods[level].fadeTransitionWidth * (high - low);
            if (zone > 0 && h < low + zone) fade = Math.Clamp((h - low) / zone, 1e-4f, 1);
        }
        for (int i = 0; i < lods.Length; i++)
            foreach (var r in lods[i].renderers ?? []) if (r != null) { r.lodHidden = true; r.lodFade = 0; }   // null: a level just added in the inspector
        if (level < 0) return;
        if (fade < 1 && level + 1 < lods.Length)
            foreach (var r in lods[level + 1].renderers ?? []) if (r != null) { r.lodHidden = false; r.lodFade = -fade; }
        foreach (var r in lods[level].renderers ?? [])
            if (r != null)
            {
                // a renderer in both levels just stays
                r.lodFade = fade >= 1 || (!r.lodHidden && r.lodFade < 0) ? 0 : fade;
                r.lodHidden = false;
            }
    }

    /// <summary>Every level's renderers drawn again (the group is off or gone).</summary>
    internal void Show()
    {
        current = -1;
        foreach (var l in lods)
            foreach (var r in l.renderers ?? []) if (r != null) { r.lodHidden = false; r.lodFade = 0; }
    }
}
