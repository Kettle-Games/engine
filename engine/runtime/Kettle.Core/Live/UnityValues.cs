using System.Numerics;

namespace Kettle;

// Unity's small value types, with their names and meanings (written from Unity's documentation), on System.Numerics'
// vectors where Unity has its own.

/// <summary>A colour as four bytes.</summary>
public record struct Color32(byte r, byte g, byte b, byte a)
{
    public static implicit operator Color(Color32 c) => new(c.r / 255f, c.g / 255f, c.b / 255f, c.a / 255f);
    public static implicit operator Color32(Color c) => new(B(c.r), B(c.g), B(c.b), B(c.a));
    static byte B(float f) => (byte)MathF.Round(Math.Clamp(f, 0f, 1f) * 255f);
    public static Color32 Lerp(Color32 a, Color32 b, float t) => LerpUnclamped(a, b, Math.Clamp(t, 0f, 1f));
    public static Color32 LerpUnclamped(Color32 a, Color32 b, float t) =>
        new((byte)(a.r + (b.r - a.r) * t), (byte)(a.g + (b.g - a.g) * t), (byte)(a.b + (b.b - a.b) * t), (byte)(a.a + (b.a - a.a) * t));
}

/// <summary>A 2D rectangle: x and y are its minimum corner.</summary>
public record struct Rect(float x, float y, float width, float height)
{
    public Rect(Vector2 position, Vector2 size) : this(position.X, position.Y, size.X, size.Y) { }
    public static Rect zero => default;
    public static Rect MinMaxRect(float xmin, float ymin, float xmax, float ymax) => new(xmin, ymin, xmax - xmin, ymax - ymin);

    public Vector2 position { readonly get => new(x, y); set { x = value.X; y = value.Y; } }
    public Vector2 size { readonly get => new(width, height); set { width = value.X; height = value.Y; } }
    public Vector2 center { readonly get => new(x + width / 2, y + height / 2); set { x = value.X - width / 2; y = value.Y - height / 2; } }
    public Vector2 min { readonly get => new(xMin, yMin); set { xMin = value.X; yMin = value.Y; } }
    public Vector2 max { readonly get => new(xMax, yMax); set { xMax = value.X; yMax = value.Y; } }
    public float xMin { readonly get => MathF.Min(x, x + width); set { float m = xMax; x = value; width = m - x; } }
    public float yMin { readonly get => MathF.Min(y, y + height); set { float m = yMax; y = value; height = m - y; } }
    public float xMax { readonly get => MathF.Max(x, x + width); set => width = value - x; }
    public float yMax { readonly get => MathF.Max(y, y + height); set => height = value - y; }

    public readonly bool Contains(Vector2 p) => p.X >= xMin && p.X < xMax && p.Y >= yMin && p.Y < yMax;
    public readonly bool Contains(Vector3 p) => Contains(new Vector2(p.X, p.Y));
    public readonly bool Overlaps(Rect o) => o.xMax > xMin && o.xMin < xMax && o.yMax > yMin && o.yMin < yMax;
    /// <summary>The point at normalized coordinates (0–1 across the rectangle).</summary>
    public static Vector2 NormalizedToPoint(Rect r, Vector2 n) => new(r.x + r.width * n.X, r.y + r.height * n.Y);
    public static Vector2 PointToNormalized(Rect r, Vector2 p) =>
        new(r.width != 0 ? Math.Clamp((p.X - r.x) / r.width, 0, 1) : 0, r.height != 0 ? Math.Clamp((p.Y - r.y) / r.height, 0, 1) : 0);
}

/// <summary>An axis-aligned box: a centre and half its size (extents).</summary>
public record struct Bounds(Vector3 center, Vector3 size)
{
    public Vector3 extents { readonly get => size * 0.5f; set => size = value * 2f; }
    public Vector3 min { readonly get => center - extents; set => SetMinMax(value, max); }
    public Vector3 max { readonly get => center + extents; set => SetMinMax(min, value); }

    public void SetMinMax(Vector3 min, Vector3 max) { size = max - min; center = min + size * 0.5f; }
    public void Encapsulate(Vector3 point) => SetMinMax(Vector3.Min(min, point), Vector3.Max(max, point));
    public void Encapsulate(Bounds b) { Encapsulate(b.min); Encapsulate(b.max); }
    public void Expand(float amount) => size += new Vector3(amount);
    public void Expand(Vector3 amount) => size += amount;
    public readonly bool Contains(Vector3 p) { var a = min; var b = max; return p.X >= a.X && p.X <= b.X && p.Y >= a.Y && p.Y <= b.Y && p.Z >= a.Z && p.Z <= b.Z; }
    public readonly bool Intersects(Bounds o)
    {
        var a = min; var b = max; var c = o.min; var d = o.max;
        return a.X <= d.X && b.X >= c.X && a.Y <= d.Y && b.Y >= c.Y && a.Z <= d.Z && b.Z >= c.Z;
    }
    public readonly Vector3 ClosestPoint(Vector3 p) => Vector3.Clamp(p, min, max);
    public readonly float SqrDistance(Vector3 p) => Vector3.DistanceSquared(p, ClosestPoint(p));
}

/// <summary>A 2D vector of ints.</summary>
public record struct Vector2Int(int x, int y)
{
    public static Vector2Int zero => default;
    public static Vector2Int one => new(1, 1);
    public static Vector2Int up => new(0, 1);
    public static Vector2Int down => new(0, -1);
    public static Vector2Int left => new(-1, 0);
    public static Vector2Int right => new(1, 0);
    public readonly float magnitude => MathF.Sqrt(x * x + y * y);
    public readonly int sqrMagnitude => x * x + y * y;
    public static Vector2Int operator +(Vector2Int a, Vector2Int b) => new(a.x + b.x, a.y + b.y);
    public static Vector2Int operator -(Vector2Int a, Vector2Int b) => new(a.x - b.x, a.y - b.y);
    public static Vector2Int operator -(Vector2Int a) => new(-a.x, -a.y);
    public static Vector2Int operator *(Vector2Int a, int k) => new(a.x * k, a.y * k);
    public static Vector2Int operator *(int k, Vector2Int a) => new(a.x * k, a.y * k);
    public static Vector2Int operator *(Vector2Int a, Vector2Int b) => new(a.x * b.x, a.y * b.y);
    public static Vector2Int operator /(Vector2Int a, int k) => new(a.x / k, a.y / k);
    public static implicit operator Vector2(Vector2Int v) => new(v.x, v.y);
    public static explicit operator Vector3Int(Vector2Int v) => new(v.x, v.y, 0);
    public static Vector2Int FloorToInt(Vector2 v) => new((int)MathF.Floor(v.X), (int)MathF.Floor(v.Y));
    public static Vector2Int CeilToInt(Vector2 v) => new((int)MathF.Ceiling(v.X), (int)MathF.Ceiling(v.Y));
    public static Vector2Int RoundToInt(Vector2 v) => new((int)MathF.Round(v.X), (int)MathF.Round(v.Y));
    public static float Distance(Vector2Int a, Vector2Int b) => (a - b).magnitude;
    public static Vector2Int Min(Vector2Int a, Vector2Int b) => new(Math.Min(a.x, b.x), Math.Min(a.y, b.y));
    public static Vector2Int Max(Vector2Int a, Vector2Int b) => new(Math.Max(a.x, b.x), Math.Max(a.y, b.y));
}

/// <summary>A 3D vector of ints.</summary>
public record struct Vector3Int(int x, int y, int z)
{
    public static Vector3Int zero => default;
    public static Vector3Int one => new(1, 1, 1);
    public static Vector3Int up => new(0, 1, 0);
    public static Vector3Int down => new(0, -1, 0);
    public static Vector3Int left => new(-1, 0, 0);
    public static Vector3Int right => new(1, 0, 0);
    public static Vector3Int forward => new(0, 0, 1);
    public static Vector3Int back => new(0, 0, -1);
    public readonly float magnitude => MathF.Sqrt(x * x + y * y + z * z);
    public readonly int sqrMagnitude => x * x + y * y + z * z;
    public static Vector3Int operator +(Vector3Int a, Vector3Int b) => new(a.x + b.x, a.y + b.y, a.z + b.z);
    public static Vector3Int operator -(Vector3Int a, Vector3Int b) => new(a.x - b.x, a.y - b.y, a.z - b.z);
    public static Vector3Int operator -(Vector3Int a) => new(-a.x, -a.y, -a.z);
    public static Vector3Int operator *(Vector3Int a, int k) => new(a.x * k, a.y * k, a.z * k);
    public static Vector3Int operator *(int k, Vector3Int a) => new(a.x * k, a.y * k, a.z * k);
    public static Vector3Int operator /(Vector3Int a, int k) => new(a.x / k, a.y / k, a.z / k);
    public static implicit operator Vector3(Vector3Int v) => new(v.x, v.y, v.z);
    public static Vector3Int FloorToInt(Vector3 v) => new((int)MathF.Floor(v.X), (int)MathF.Floor(v.Y), (int)MathF.Floor(v.Z));
    public static Vector3Int CeilToInt(Vector3 v) => new((int)MathF.Ceiling(v.X), (int)MathF.Ceiling(v.Y), (int)MathF.Ceiling(v.Z));
    public static Vector3Int RoundToInt(Vector3 v) => new((int)MathF.Round(v.X), (int)MathF.Round(v.Y), (int)MathF.Round(v.Z));
    public static float Distance(Vector3Int a, Vector3Int b) => (a - b).magnitude;
}

/// <summary>Unity's flags for hiding objects from its editor and from saving. Kettle never saves what scripts make
/// (live data isn't authored data), so they are kept for code that sets them and change nothing yet.</summary>
[Flags]
public enum HideFlags
{
    None = 0,
    HideInHierarchy = 1,
    HideInInspector = 2,
    DontSaveInEditor = 4,
    NotEditable = 8,
    DontSaveInBuild = 16,
    DontUnloadUnusedAsset = 32,
    DontSave = DontSaveInEditor | DontSaveInBuild | DontUnloadUnusedAsset,
    HideAndDontSave = HideInHierarchy | DontSave | NotEditable,
}

/// <summary>A set of layers as bits (Unity's LayerMask); it converts to and from an int mask. Layer names are Unity's
/// built-in ones until a project names its own (<see cref="names"/>).</summary>
public record struct LayerMask(int value)
{
    /// <summary>The project's layer names by number; empty for an unnamed layer.</summary>
    public static readonly string[] names = ["Default", "TransparentFX", "Ignore Raycast", "", "Water", "UI", "", "", "", "", "", "", "", "", "", "", "", "", "", "", "", "", "", "", "", "", "", "", "", "", "", ""];

    public static implicit operator int(LayerMask m) => m.value;
    public static implicit operator LayerMask(int v) => new(v);

    /// <summary>The layer's number, or -1 when no layer has that name.</summary>
    public static int NameToLayer(string name)
    {
        if (string.IsNullOrEmpty(name)) return -1;
        return Array.IndexOf(names, name);
    }

    public static string LayerToName(int layer) => (uint)layer < 32u ? names[layer] : "";

    public static int GetMask(params string[] layerNames)
    {
        int mask = 0;
        foreach (var n in layerNames) { int l = NameToLayer(n); if (l >= 0) mask |= 1 << l; }
        return mask;
    }
}
