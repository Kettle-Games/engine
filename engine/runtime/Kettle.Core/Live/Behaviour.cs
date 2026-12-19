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

    internal void SetEnabledQuietly(bool on) => _enabled = on;

    /// <summary>Enabled, awake and not destroyed: getting its phases.</summary>
    public bool isActiveAndEnabled => _enabled && awake && !destroyed && !faulted && entity is { hierarchyActive: true };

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
    /// <summary>Unity's OnValidate: called before Awake and after every change to a saved field (after
    /// <see cref="OnFieldChanged"/>), so a component can keep its fields in range.</summary>
    protected internal virtual void OnValidate() { }
    /// <summary>Code was hot-reloaded; live fields were carried over (milestone 7).</summary>
    protected internal virtual void OnReloaded() { }

    public T GetComponent<T>() where T : Behaviour => entity.GetComponent<T>();
    public T GetComponentInParent<T>() where T : Behaviour => entity.GetComponentInParent<T>();
    public T GetComponentInChildren<T>() where T : Behaviour => entity.GetComponentInChildren<T>();
    public T GetComponentInChildren<T>(bool includeInactive) where T : Behaviour => entity.GetComponentInChildren<T>();
    public T GetComponentInParent<T>(bool includeInactive) where T : Behaviour => entity.GetComponentInParent<T>();
    public T[] GetComponentsInChildren<T>(bool includeInactive) where T : Behaviour => entity.GetComponentsInChildren<T>();
    public void GetComponentsInChildren<T>(bool includeInactive, List<T> into) where T : Behaviour => entity.GetComponentsInChildren(into);
    public void GetComponents<T>(List<T> into) where T : Behaviour => entity.GetComponents(into);
    public void GetComponentsInChildren<T>(List<T> into) where T : Behaviour => entity.GetComponentsInChildren(into);
    public void GetComponentsInParent<T>(List<T> into) where T : Behaviour => entity.GetComponentsInParent(into);
    public T[] GetComponents<T>() where T : Behaviour => entity.GetComponents<T>();
    public T[] GetComponentsInChildren<T>() where T : Behaviour => entity.GetComponentsInChildren<T>();
    public T[] GetComponentsInParent<T>() where T : Behaviour => entity.GetComponentsInParent<T>();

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

/// <summary>Where an object is, with Unity's meanings: <c>localPosition</c>, <c>localRotation</c> and
/// <c>localScale</c> are relative to the parent and are what's saved (rotation as Euler degrees, Unity's Z-X-Y
/// order); <c>position</c>, <c>rotation</c> and <c>lossyScale</c> are in world space, worked out from the parents.</summary>
public sealed class Transform : Behaviour
{
    public Vector3 localPosition;
    public Quaternion localRotation = Quaternion.Identity;
    public Vector3 localScale = Vector3.One;

    /// <summary>Setting it keeps the world position, rotation and scale, as Unity's does.</summary>
    public Transform parent { get => entity.parent?.transform; set => SetParent(value, true); }
    /// <summary>The topmost transform above this one (itself at the top).</summary>
    public Transform root { get { var t = this; while (t.parent != null) t = t.parent; return t; } }
    public int childCount => entity.children.Count;
    public Transform GetChild(int index) => entity.children[index].transform;
    /// <summary>A child by name, or a descendant by a path of names ("Arm/Hand"); null if there's none.</summary>
    public Transform Find(string path)
    {
        var e = entity;
        foreach (var part in path.Split('/'))
        {
            Entity next = null;
            foreach (var c in e.children) if (c.name == part) { next = c; break; }
            if (next == null) return null;
            e = next;
        }
        return e.transform;
    }

    /// <summary>Moves this object under <paramref name="newParent"/> (null: to the top). With
    /// <paramref name="worldPositionStays"/> it keeps its place in the world, otherwise its local values.</summary>
    public void SetParent(Transform newParent, bool worldPositionStays = true)
    {
        if (newParent == parent) return;
        Vector3 p = position, s = lossyScale;
        Quaternion r = rotation;
        scene.Reparent(entity, newParent?.entity);
        if (!worldPositionStays) return;
        position = p;
        rotation = r;
        var ps = newParent?.lossyScale ?? Vector3.One;
        localScale = new Vector3(ps.X != 0 ? s.X / ps.X : s.X, ps.Y != 0 ? s.Y / ps.Y : s.Y, ps.Z != 0 ? s.Z / ps.Z : s.Z);
    }

    /// <summary>Local to parent space.</summary>
    public Matrix4x4 localMatrix => Matrix4x4.CreateScale(localScale) * Matrix4x4.CreateFromQuaternion(localRotation) * Matrix4x4.CreateTranslation(localPosition);

    /// <summary>Local to world space.</summary>
    public Matrix4x4 localToWorldMatrix
    {
        get
        {
            var m = localMatrix;
            for (var p = entity.parent; p != null; p = p.parent) m *= p.transform.localMatrix;
            return m;
        }
    }

    public Matrix4x4 worldToLocalMatrix { get { Matrix4x4.Invert(localToWorldMatrix, out var inv); return inv; } }

    /// <summary>World-space position.</summary>
    public Vector3 position
    {
        get => entity.parent == null ? localPosition : localToWorldMatrix.Translation;
        set
        {
            if (entity.parent == null) { localPosition = value; return; }
            Matrix4x4.Invert(entity.parent.transform.localToWorldMatrix, out var inv);
            localPosition = Vector3.Transform(value, inv);
        }
    }

    /// <summary>World-space rotation.</summary>
    public Quaternion rotation
    {
        get
        {
            var q = localRotation;
            for (var p = entity.parent; p != null; p = p.parent) q = p.transform.localRotation * q;
            return q;
        }
        set => localRotation = entity.parent == null ? value : Quaternion.Normalize(Quaternion.Inverse(entity.parent.transform.rotation) * value);
    }

    /// <summary>World-space scale (approximate under rotated, non-uniform parents, as in Unity).</summary>
    public Vector3 lossyScale
    {
        get
        {
            var m = localToWorldMatrix;
            return new Vector3(new Vector3(m.M11, m.M12, m.M13).Length(), new Vector3(m.M21, m.M22, m.M23).Length(), new Vector3(m.M31, m.M32, m.M33).Length());
        }
    }

    public Vector3 eulerAngles { get => Euler.FromQuaternion(rotation); set => rotation = Euler.ToQuaternion(value); }
    public Vector3 localEulerAngles { get => Euler.FromQuaternion(localRotation); set => localRotation = Euler.ToQuaternion(value); }

    public Vector3 forward => Vector3.Transform(Vector3.UnitZ, rotation);
    public Vector3 right => Vector3.Transform(Vector3.UnitX, rotation);
    public Vector3 up => Vector3.Transform(Vector3.UnitY, rotation);

    /// <summary>Moves along the object's own axes (Unity's default, Space.Self).</summary>
    public void Translate(Vector3 by) => position += Vector3.Transform(by, rotation);
    /// <summary>A point from this transform's local space to world space (Unity's meaning; scale included).</summary>
    public Vector3 TransformPoint(Vector3 point) => Vector3.Transform(point, localToWorldMatrix);
    public Vector3 InverseTransformPoint(Vector3 point) => Vector3.Transform(point, worldToLocalMatrix);
    /// <summary>A direction from local to world space: rotation only, length kept.</summary>
    public Vector3 TransformDirection(Vector3 direction) => Vector3.Transform(direction, rotation);
    public Vector3 InverseTransformDirection(Vector3 direction) => Vector3.Transform(direction, Quaternion.Inverse(rotation));
    /// <summary>A vector from local to world space: rotation and scale, no position.</summary>
    public Vector3 TransformVector(Vector3 vector) => Vector3.TransformNormal(vector, localToWorldMatrix);
    public Vector3 InverseTransformVector(Vector3 vector) => Vector3.TransformNormal(vector, worldToLocalMatrix);
    public void SetPositionAndRotation(Vector3 position, Quaternion rotation) { this.position = position; this.rotation = rotation; }
    public void SetLocalPositionAndRotation(Vector3 localPosition, Quaternion localRotation) { this.localPosition = localPosition; this.localRotation = localRotation; }
    /// <summary>Whether this transform is <paramref name="parent"/> or below it.</summary>
    public bool IsChildOf(Transform parent)
    {
        for (var t = this; t != null; t = t.parent) if (t == parent) return true;
        return false;
    }
    /// <summary>Turns so forward points at <paramref name="worldPosition"/>.</summary>
    public void LookAt(Vector3 worldPosition, Vector3 worldUp) => rotation = VectorMath.LookRotation(worldPosition - position, worldUp);
    public void LookAt(Vector3 worldPosition) => LookAt(worldPosition, Vector3.UnitY);
    public void LookAt(Transform target) => LookAt(target.position, Vector3.UnitY);
    /// <summary>Rotates about the object's own axes (Unity's default, Space.Self).</summary>
    public void Rotate(Vector3 eulerDegrees) => localRotation = Quaternion.Normalize(localRotation * Euler.ToQuaternion(eulerDegrees));
    public void Rotate(float x, float y, float z) => Rotate(new Vector3(x, y, z));
    public void Translate(float x, float y, float z) => Translate(new Vector3(x, y, z));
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
    /// <summary>Seconds since the game started, not slowed by <see cref="timeScale"/> or pause.</summary>
    public static double unscaledTime { get; internal set; }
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
