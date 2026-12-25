using System.Numerics;

namespace Kettle;

/// <summary>
/// The base of every component. Public fields are authorable: a saved field with the same name sets them when the
/// object is built, and a command that changes it sets them while the game runs (then <see cref="OnFieldChanged"/>).
/// Phases use Unity's names and order: Awake, OnEnable, Start, FixedUpdate, Update, LateUpdate, OnDisable, OnDestroy.
/// A phase that throws is reported once and the behaviour is switched off; the game keeps running.
/// </summary>
public abstract partial class Behaviour : Object
{
    public Entity entity { get; internal set; }
    public Transform transform => entity.transform;
    public LiveScene scene => entity.scene;
    /// <summary>Its object's name (setting it renames the object, as in Unity).</summary>
    public override string name { get => entity?.name ?? ""; set { if (entity != null) entity.name = value; } }
    internal override bool gone => destroyed;
    /// <summary>The saved component this was built from (or a new ID for one a script added).</summary>
    public ObjectId componentId { get; internal set; }
    /// <summary>The component's name, when several of one type share an object.</summary>
    public string componentName { get; internal set; }

    internal ComponentType type;
    internal int order;             // [Order], then creation order
    internal long seq;
    internal bool started, awake, faulted, destroyed, destroying, enabledInHierarchy, validated;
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
    // a type that doesn't override one of these isn't called for that phase (ComponentType.phaseUse)
    protected internal virtual void FixedUpdate() { }
    protected internal virtual void Update() { }
    protected internal virtual void LateUpdate() { }
    protected internal virtual void OnDisable() { }
    protected internal virtual void OnDestroy() { }
    /// <summary>Instantiate copied this from <paramref name="source"/> (its serialised fields, and a Kettle component's
    /// public settable properties); copy here what else a copy should have. <paramref name="copies"/> gives the copy of
    /// an object or behaviour inside the copied tree. Runs before Awake.</summary>
    protected internal virtual void CopiedFrom(Behaviour source, IReadOnlyDictionary<Object, Object> copies) { }
    /// <summary>A command changed a saved field of this component; the live field already has the new value.</summary>
    protected internal virtual void OnFieldChanged(string field) { }
    /// <summary>Unity's OnValidate: called before Awake and after every change to a saved field (after
    /// <see cref="OnFieldChanged"/>), so a component can keep its fields in range.</summary>
    protected internal virtual void OnValidate() { }
    /// <summary>Code was hot-reloaded; live fields were carried over (milestone 7).</summary>
    protected internal virtual void OnReloaded() { }

    public T GetComponent<T>() where T : Behaviour => entity.GetComponent<T>();
    public bool TryGetComponent<T>(out T component) where T : Behaviour => entity.TryGetComponent(out component);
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
/// <summary>Where an object is (Unity's Transform). The UI's RectTransform derives from it.</summary>
public class Transform : Behaviour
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
    /// <summary>Unity's <c>foreach (Transform child in transform)</c>: the direct children, in order (no allocation).</summary>
    public Children GetEnumerator() => new(entity.children);

    public struct Children
    {
        readonly List<Entity> list;
        int index;
        internal Children(List<Entity> list) { this.list = list; index = -1; }
        public bool MoveNext() => ++index < list.Count;
        public readonly Transform Current => list[index].transform;
    }
    /// <summary>A child by name, or a descendant by a path of names ("Arm/Hand"); null if there's none.</summary>
    public Transform Find(string path)
    {
        // walked over the path's parts in place: no part is copied out (called every frame by some scripts)
        var e = entity;
        var rest = path.AsSpan();
        while (true)
        {
            int slash = rest.IndexOf('/');
            var part = slash < 0 ? rest : rest[..slash];
            Entity next = null;
            foreach (var c in e.children) if (part.SequenceEqual(c.name)) { next = c; break; }
            if (next == null) return null;
            e = next;
            if (slash < 0) return e.transform;
            rest = rest[(slash + 1)..];
        }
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

    List<Entity> Siblings => entity.parent == null ? scene.roots : entity.parent.children;
    /// <summary>Its place among its parent's children (or the scene's top objects); UI draws later siblings on top.</summary>
    public int GetSiblingIndex() => Siblings.IndexOf(entity);
    public void SetSiblingIndex(int index)
    {
        var list = Siblings;
        int at = list.IndexOf(entity);
        index = Math.Clamp(index, 0, list.Count - 1);
        if (at < 0 || at == index) return;
        list.RemoveAt(at);
        list.Insert(index, entity);
    }
    public void SetAsFirstSibling() => SetSiblingIndex(0);
    public void SetAsLastSibling() => SetSiblingIndex(int.MaxValue);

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

    /// <summary>Its +Z in world space; setting it turns the object to face that way (Unity's LookRotation with world up).</summary>
    public Vector3 forward { get => Vector3.Transform(Vector3.UnitZ, rotation); set => rotation = Quaternion.LookRotation(value); }
    /// <summary>Its +X in world space; setting it turns the shortest way to point +X there.</summary>
    public Vector3 right { get => Vector3.Transform(Vector3.UnitX, rotation); set => rotation = Quaternion.FromToRotation(Vector3.UnitX, value); }
    /// <summary>Its +Y in world space; setting it turns the shortest way to point +Y there.</summary>
    public Vector3 up { get => Vector3.Transform(Vector3.UnitY, rotation); set => rotation = Quaternion.FromToRotation(Vector3.UnitY, value); }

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
    /// <summary>Rotates about the object's own axes (Space.Self) or the world's (Space.World).</summary>
    public void Rotate(Vector3 eulerDegrees, Space relativeTo)
    {
        if (relativeTo == Space.Self) Rotate(eulerDegrees);
        else rotation = Quaternion.Normalize(Euler.ToQuaternion(eulerDegrees) * rotation);
    }
    public void Rotate(float x, float y, float z, Space relativeTo) => Rotate(new Vector3(x, y, z), relativeTo);
    /// <summary>Turns <paramref name="degrees"/> about <paramref name="axis"/>, an axis of the object's own (Space.Self,
    /// the default) or of the world's.</summary>
    public void Rotate(Vector3 axis, float degrees, Space relativeTo = Space.Self)
    {
        var turn = VectorMath.AngleAxis(degrees, axis);
        if (relativeTo == Space.Self) localRotation = Quaternion.Normalize(localRotation * turn);
        else rotation = Quaternion.Normalize(turn * rotation);
    }
    public void Translate(float x, float y, float z) => Translate(new Vector3(x, y, z));
    /// <summary>Moves along the object's own axes (Space.Self) or the world's (Space.World).</summary>
    public void Translate(Vector3 by, Space relativeTo)
    {
        if (relativeTo == Space.Self) Translate(by);
        else position += by;
    }
    public void Translate(float x, float y, float z, Space relativeTo) => Translate(new Vector3(x, y, z), relativeTo);
    /// <summary>Transforms in this one's hierarchy: its root's, with the root and every descendant.</summary>
    public int hierarchyCount => Count(root.entity);
    static int Count(Entity e)
    {
        int n = 1;
        foreach (var c in e.children) n += Count(c);
        return n;
    }
}

/// <summary>The axes a move or turn is measured along: the object's own, or the world's.</summary>
public enum Space { World, Self }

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

/// <summary>An RGBA colour, saved as <c>"#RRGGBB"</c> or <c>"#RRGGBBAA"</c>. Unity's names and meanings: settable
/// channels, the named colours, Lerp, and arithmetic channel by channel.</summary>
public record struct Color(float r, float g, float b, float a = 1f)
{
    public static readonly Color white = new(1, 1, 1), black = new(0, 0, 0), clear = new(0, 0, 0, 0),
        red = new(1, 0, 0), green = new(0, 1, 0), blue = new(0, 0, 1), yellow = new(1, 0.92156863f, 0.015686275f),
        cyan = new(0, 1, 1), magenta = new(1, 0, 1), gray = new(0.5f, 0.5f, 0.5f), grey = new(0.5f, 0.5f, 0.5f);

    public static Color Lerp(Color a, Color b, float t) => LerpUnclamped(a, b, Math.Clamp(t, 0f, 1f));
    public static Color LerpUnclamped(Color a, Color b, float t) => new(a.r + (b.r - a.r) * t, a.g + (b.g - a.g) * t, a.b + (b.b - a.b) * t, a.a + (b.a - a.a) * t);
    public static Color operator +(Color x, Color y) => new(x.r + y.r, x.g + y.g, x.b + y.b, x.a + y.a);
    public static Color operator -(Color x, Color y) => new(x.r - y.r, x.g - y.g, x.b - y.b, x.a - y.a);
    public static Color operator *(Color x, Color y) => new(x.r * y.r, x.g * y.g, x.b * y.b, x.a * y.a);
    public static Color operator *(Color x, float k) => new(x.r * k, x.g * k, x.b * k, x.a * k);
    public static Color operator *(float k, Color x) => x * k;
    public static Color operator /(Color x, float k) => new(x.r / k, x.g / k, x.b / k, x.a / k);
    public static implicit operator System.Numerics.Vector4(Color c) => new(c.r, c.g, c.b, c.a);
    public static implicit operator Color(System.Numerics.Vector4 v) => new(v.X, v.Y, v.Z, v.W);

    public readonly float maxColorComponent => MathF.Max(r, MathF.Max(g, b));
    public readonly float grayscale => 0.299f * r + 0.587f * g + 0.114f * b;
    /// <summary>The colour in linear space (taken as sRGB).</summary>
    public readonly Color linear => new(ToLinear(r), ToLinear(g), ToLinear(b), a);
    /// <summary>The colour in sRGB (taken as linear).</summary>
    public readonly Color gamma => new(ToGamma(r), ToGamma(g), ToGamma(b), a);
    static float ToLinear(float c) => c <= 0.04045f ? c / 12.92f : MathF.Pow((c + 0.055f) / 1.055f, 2.4f);
    static float ToGamma(float c) => c <= 0.0031308f ? c * 12.92f : 1.055f * MathF.Pow(c, 1 / 2.4f) - 0.055f;

    /// <summary>Hue, saturation and value in 0–1 to a colour.</summary>
    public static Color HSVToRGB(float h, float s, float v)
    {
        h = (h - MathF.Floor(h)) * 6f;
        int i = (int)h % 6;
        float f = h - MathF.Floor(h), p = v * (1 - s), q = v * (1 - s * f), t = v * (1 - s * (1 - f));
        return i switch { 0 => new(v, t, p), 1 => new(q, v, p), 2 => new(p, v, t), 3 => new(p, q, v), 4 => new(t, p, v), _ => new(v, p, q) };
    }

    public static void RGBToHSV(Color c, out float h, out float s, out float v)
    {
        float max = MathF.Max(c.r, MathF.Max(c.g, c.b)), min = MathF.Min(c.r, MathF.Min(c.g, c.b)), d = max - min;
        v = max;
        s = max > 0 ? d / max : 0;
        if (d <= 0) { h = 0; return; }
        if (max == c.r) h = (c.g - c.b) / d / 6f;
        else if (max == c.g) h = (2 + (c.b - c.r) / d) / 6f;
        else h = (4 + (c.r - c.g) / d) / 6f;
        if (h < 0) h += 1;
    }

    public static bool TryParse(string s, out Color c)
    {
        c = default;
        if (s == null || s.Length is not (7 or 9) || s[0] != '#') return false;
        if (!uint.TryParse(s.AsSpan(1), System.Globalization.NumberStyles.HexNumber, null, out uint v)) return false;
        if (s.Length == 7) v = (v << 8) | 0xFF;
        c = new Color(((v >> 24) & 0xFF) / 255f, ((v >> 16) & 0xFF) / 255f, ((v >> 8) & 0xFF) / 255f, (v & 0xFF) / 255f);
        return true;
    }

    public override readonly string ToString()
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
    /// <summary>The fixed step's length. Setting it changes the running game's step (<see cref="Runtime.FixedStep"/>).</summary>
    public static float fixedDeltaTime
    {
        get => fixedStep;
        set { if (!(value > 0)) return; fixedStep = value; if (Runtime.Current is { } r) r.FixedStep = value; }
    }
    static float fixedStep = 1f / 50f;
    internal static void SetFixedStep(float step) => fixedStep = step;
    /// <summary>Game time at the start of the latest fixed step (what <see cref="time"/> reads inside FixedUpdate).</summary>
    public static float fixedTime => (float)fixedTimeAsDouble;
    public static double fixedTimeAsDouble { get; internal set; }
    /// <summary>Real seconds since the process started, whatever the game's speed, pause or deterministic mode.</summary>
    public static float realtimeSinceStartup => (float)realtimeSinceStartupAsDouble;
    public static double realtimeSinceStartupAsDouble => System.Diagnostics.Stopwatch.GetElapsedTime(started).TotalSeconds;
    static readonly long started = System.Diagnostics.Stopwatch.GetTimestamp();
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
