using System.Numerics;

namespace Kettle;

/// <summary>
/// The base of every component. Public fields are authorable: a saved field with the same name sets them when the
/// object is built, and a command that changes it sets them while the game runs (then <see cref="OnFieldChanged"/>).
/// Phases use Unity's names and order: Awake, OnEnable, Start, FixedUpdate, Update, LateUpdate, OnDisable, OnDestroy.
/// A phase that throws is reported once and the behaviour is switched off; the game keeps running.
/// </summary>
public abstract class Behaviour
{
    public Entity entity { get; internal set; }
    public Transform transform => entity.transform;
    public LiveScene scene => entity.scene;
    public string name => entity.name;
    /// <summary>The saved component this was built from (or a new ID for one a script added).</summary>
    public ObjectId componentId { get; internal set; }
    /// <summary>The component's name, when several of one type share an object.</summary>
    public string componentName { get; internal set; }

    internal ComponentType type;
    internal int order;             // [Order], then creation order
    internal long seq;
    internal bool started, awake, faulted, destroyed, enabledInHierarchy;
    bool _enabled = true;

    public ComponentType componentType => type;
    public bool isDestroyed => destroyed;
    public string TypeName => this is DataComponent d ? d.typeName : type?.Name ?? GetType().Name;

    /// <summary>Unity's switch: a disabled behaviour gets no phases. Changing it runs OnEnable/OnDisable.</summary>
    public bool enabled
    {
        get => _enabled;
        set
        {
            if (_enabled == value) return;
            _enabled = value;
            entity?.scene?.EnabledChanged(this);
        }
    }

    protected internal virtual void Awake() { }
    protected internal virtual void OnEnable() { }
    protected internal virtual void Start() { }
    protected internal virtual void FixedUpdate() { }
    protected internal virtual void Update() { }
    protected internal virtual void LateUpdate() { }
    protected internal virtual void OnDisable() { }
    protected internal virtual void OnDestroy() { }
    /// <summary>A command changed a saved field of this component; the live field already has the new value.</summary>
    protected internal virtual void OnFieldChanged(string field) { }
    /// <summary>Code was hot-reloaded; live fields were carried over (milestone 7).</summary>
    protected internal virtual void OnReloaded() { }

    public T GetComponent<T>() where T : Behaviour => entity.GetComponent<T>();

    public override string ToString() => $"{entity?.name}.{TypeName}";
}

/// <summary>Runs this behaviour's phases before (lower) or after (higher) others; default 0, then scene order.</summary>
[AttributeUsage(AttributeTargets.Class)]
public sealed class OrderAttribute : Attribute
{
    public readonly int Order;
    public OrderAttribute(int order) { Order = order; }
}

/// <summary>A field only read at startup (in Awake or Start): a live change needs `reset` on the object to show.</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class StartupOnlyAttribute : Attribute { }

/// <summary>A public field that isn't authorable (live only, never saved or set by commands).</summary>
[AttributeUsage(AttributeTargets.Field)]
public sealed class LiveOnlyAttribute : Attribute { }

/// <summary>Position, rotation and scale, relative to the parent. Saved as <c>position</c>, <c>rotation</c> (Euler
/// degrees, Unity's Z-X-Y order) and <c>scale</c>.</summary>
public sealed class Transform : Behaviour
{
    public Vector3 position;
    public Quaternion rotation = Quaternion.Identity;
    public Vector3 scale = Vector3.One;

    public Transform parent => entity.parent?.transform;

    public Matrix4x4 localMatrix => Matrix4x4.CreateScale(scale) * Matrix4x4.CreateFromQuaternion(rotation) * Matrix4x4.CreateTranslation(position);

    public Matrix4x4 worldMatrix
    {
        get
        {
            var m = localMatrix;
            for (var p = entity.parent; p != null; p = p.parent) m *= p.transform.localMatrix;
            return m;
        }
    }

    public Vector3 worldPosition => worldMatrix.Translation;

    public Vector3 eulerAngles
    {
        get => Euler.FromQuaternion(rotation);
        set => rotation = Euler.ToQuaternion(value);
    }

    public Vector3 forward => Vector3.Transform(Vector3.UnitZ, rotation);
    public Vector3 right => Vector3.Transform(Vector3.UnitX, rotation);
    public Vector3 up => Vector3.Transform(Vector3.UnitY, rotation);

    public void Translate(Vector3 by) => position += by;
    public void Rotate(Vector3 eulerDegrees) => rotation = Quaternion.Normalize(rotation * Euler.ToQuaternion(eulerDegrees));
}

/// <summary>Euler degrees ↔ quaternion in Unity's order (Z, then X, then Y).</summary>
public static class Euler
{
    const float Deg = MathF.PI / 180f;

    public static Quaternion ToQuaternion(Vector3 degrees)
        => Quaternion.CreateFromYawPitchRoll(degrees.Y * Deg, degrees.X * Deg, degrees.Z * Deg);

    public static Vector3 FromQuaternion(Quaternion q)
    {
        // q = qY * qX * qZ; recover pitch (X) first
        float sinX = 2f * (q.W * q.X - q.Y * q.Z);
        float x, y, z;
        if (MathF.Abs(sinX) >= 0.99999f)
        {
            x = MathF.CopySign(MathF.PI / 2, sinX);
            y = 2f * MathF.Atan2(q.Y, q.W);
            z = 0;
        }
        else
        {
            x = MathF.Asin(sinX);
            y = MathF.Atan2(2f * (q.W * q.Y + q.X * q.Z), 1f - 2f * (q.X * q.X + q.Y * q.Y));
            z = MathF.Atan2(2f * (q.W * q.Z + q.X * q.Y), 1f - 2f * (q.X * q.X + q.Z * q.Z));
        }
        return new Vector3(Tidy(x / Deg), Tidy(y / Deg), Tidy(z / Deg));
    }

    /// <summary>Rounds away float noise so 49.99999 reads back as 50.</summary>
    static float Tidy(float d)
    {
        float r = MathF.Round(d * 1000f) / 1000f;
        return r == 0 ? 0 : r;   // no -0
    }
}

/// <summary>An RGBA colour, saved as <c>"#RRGGBB"</c> or <c>"#RRGGBBAA"</c>.</summary>
public readonly record struct Color(float r, float g, float b, float a = 1f)
{
    public static readonly Color white = new(1, 1, 1), black = new(0, 0, 0), clear = new(0, 0, 0, 0);

    public static bool TryParse(string s, out Color c)
    {
        c = default;
        if (s == null || s.Length is not (7 or 9) || s[0] != '#') return false;
        if (!uint.TryParse(s.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out uint v)) return false;
        if (s.Length == 7) v = (v << 8) | 0xFF;
        c = new Color(((v >> 24) & 0xFF) / 255f, ((v >> 16) & 0xFF) / 255f, ((v >> 8) & 0xFF) / 255f, (v & 0xFF) / 255f);
        return true;
    }

    public override string ToString()
    {
        static int B(float f) => (int)MathF.Round(Math.Clamp(f, 0, 1) * 255);
        return a >= 1f ? $"#{B(r):X2}{B(g):X2}{B(b):X2}" : $"#{B(r):X2}{B(g):X2}{B(b):X2}{B(a):X2}";
    }
}

/// <summary>Time, as Unity names it. Set by the <see cref="Runtime"/> each frame.</summary>
public static class Time
{
    public static float deltaTime { get; internal set; }
    public static float unscaledDeltaTime { get; internal set; }
    public static float fixedDeltaTime { get; internal set; } = 1f / 50f;
    public static double time { get; internal set; }
    public static long frameCount { get; internal set; }
    public static float timeScale { get; internal set; } = 1f;
    /// <summary>True inside FixedUpdate.</summary>
    public static bool inFixedTimeStep { get; internal set; }
}

/// <summary>Optional game-wide hooks, named in the project's <c>game</c> field.</summary>
public abstract class Game
{
    public Runtime runtime { get; internal set; }
    /// <summary>Once when the game starts (and again on `restart game`), before the first scene loads.</summary>
    public virtual void Boot() { }
    public virtual void OnSceneLoaded(LiveScene scene) { }
    public virtual void OnReloaded() { }
}
