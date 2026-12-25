using System.Numerics;

namespace Kettle.Render;

public enum ParticleSystemSimulationSpace { Local, World, Custom }
public enum ParticleSystemScalingMode { Hierarchy, Local, Shape }
public enum ParticleSystemStopBehavior { StopEmittingAndClear, StopEmitting }
public enum ParticleSystemCurveMode { Constant, Curve, TwoCurves, TwoConstants }
public enum ParticleSystemGradientMode { Color, Gradient, TwoColors, TwoGradients, RandomColor }
public enum ParticleSystemShapeType
{
    Sphere = 0, SphereShell = 1, Hemisphere = 2, HemisphereShell = 3, Cone = 4, Box = 5, Mesh = 6, ConeShell = 7,
    ConeVolume = 8, ConeVolumeShell = 9, Circle = 10, CircleEdge = 11, SingleSidedEdge = 12, MeshRenderer = 13,
    SkinnedMeshRenderer = 14, BoxShell = 15, BoxEdge = 16, Donut = 17, Rectangle = 18, Sprite = 19, SpriteRenderer = 20,
}
public enum ParticleSystemRenderMode { Billboard, Stretch, HorizontalBillboard, VerticalBillboard, Mesh, None }
public enum ParticleSystemRenderSpace { View, World, Local, Facing, Velocity }
public enum ParticleSystemSortMode { None, Distance, OldestInFront, YoungestInFront, Depth }
public enum ParticleSystemNoiseQuality { Low, Medium, High }
public enum LightProbeUsage { Off, BlendProbes, UseProxyVolume, CustomProvided }

/// <summary>
/// Unity's ParticleSystem, as far as Bards uses it: the main settings, emission over time, a shape (sphere,
/// hemisphere, cone, box, circle), velocity, size, colour and rotation over each particle's life, a little noise and
/// drag, and particles emitted by script (<see cref="Emit(EmitParams, int)"/>). Its <see cref="ParticleSystemRenderer"/>
/// (added with it) draws them as camera-facing squares. Modules are structs that read and write the system, as in
/// Unity. Random numbers come from the scene's seeded generator, so a recorded run plays the same; nothing allocates a
/// frame once <see cref="MainModule.maxParticles"/> is set.
/// </summary>
[PlayOnly]   // waits for Play: stopped, the editor shows it but it doesn't act
public sealed class ParticleSystem : Behaviour
{
    // ---- settings (what the modules show) ----
    internal float duration = 5, simulationSpeed = 1, gravityModifier;
    internal bool loop = true, playOnAwake = true;
    internal ParticleSystemSimulationSpace simulationSpace = ParticleSystemSimulationSpace.Local;
    internal ParticleSystemScalingMode scalingMode = ParticleSystemScalingMode.Local;
    internal int maxParticles = 1000;
    internal MinMaxCurve startLifetime = 5, startSpeed = 5, startSize = 1, startRotation = 0;
    internal MinMaxGradient startColor = Color.white;
    internal bool emissionEnabled = true;
    internal MinMaxCurve rateOverTime = 10;
    internal bool shapeEnabled = true;
    internal ParticleSystemShapeType shapeType = ParticleSystemShapeType.Cone;
    internal float shapeRadius = 1, shapeAngle = 25, radiusThickness = 1;
    internal Vector3 shapePosition, shapeRotation, shapeScale = Vector3.One;
    internal Texture2D shapeTexture;
    internal bool velocityEnabled;
    internal ParticleSystemSimulationSpace velocitySpace = ParticleSystemSimulationSpace.Local;
    internal MinMaxCurve velocityX = 0, velocityY = 0, velocityZ = 0;
    internal bool sizeEnabled;
    internal MinMaxCurve sizeOverLife = 1;
    internal bool colorEnabled;
    internal MinMaxGradient colorOverLife = Color.white;
    internal bool rotationEnabled;
    internal MinMaxCurve rotationOverLife = 45 * MathF.PI / 180;
    internal bool noiseEnabled, noiseDamping = true;
    internal float noiseStrength = 1, noiseFrequency = 0.5f, noiseScroll;
    internal ParticleSystemNoiseQuality noiseQuality = ParticleSystemNoiseQuality.High;
    internal bool limitEnabled, dragBySize = true, dragByVelocity = true;
    internal float drag;

    public MainModule main => new(this);
    public EmissionModule emission => new(this);
    public ShapeModule shape => new(this);
    public VelocityOverLifetimeModule velocityOverLifetime => new(this);
    public SizeOverLifetimeModule sizeOverLifetime => new(this);
    public ColorOverLifetimeModule colorOverLifetime => new(this);
    public RotationOverLifetimeModule rotationOverLifetime => new(this);
    public NoiseModule noise => new(this);
    public LimitVelocityOverLifetimeModule limitVelocityOverLifetime => new(this);

    // ---- the particles (in simulation space) ----
    internal Vector3[] position = [], velocity = [];
    internal float[] age = [], lifetime = [], size = [], rotation = [], spin = [], seed = [];
    internal Color[] color = [];
    internal int count;
    bool playing, emitting, paused;
    float elapsed, owed;
    ulong rng;

    public int particleCount => count;
    public bool isPlaying => playing && !paused;
    public bool isEmitting => playing && emitting;
    public bool isStopped => !playing && count == 0;
    public bool isPaused => paused;
    /// <summary>Seconds into the current loop.</summary>
    public float time { get => elapsed; set => elapsed = Math.Clamp(value, 0, duration); }

    protected override void Awake()
    {
        rng = scene.random.Next() | 1;
        if (GetComponent<ParticleSystemRenderer>() == null) entity.AddComponent<ParticleSystemRenderer>();
    }

    protected override void OnEnable() { if (playOnAwake) Play(); }

    /// <summary>Instantiate: the copy has the same settings and no particles (as Unity's).</summary>
    protected override void CopiedFrom(Behaviour source, IReadOnlyDictionary<Object, Object> copies)
    {
        var s = (ParticleSystem)source;
        duration = s.duration; simulationSpeed = s.simulationSpeed; gravityModifier = s.gravityModifier;
        loop = s.loop; playOnAwake = s.playOnAwake; simulationSpace = s.simulationSpace; scalingMode = s.scalingMode;
        maxParticles = s.maxParticles; startLifetime = s.startLifetime; startSpeed = s.startSpeed; startSize = s.startSize;
        startRotation = s.startRotation; startColor = s.startColor;
        emissionEnabled = s.emissionEnabled; rateOverTime = s.rateOverTime;
        shapeEnabled = s.shapeEnabled; shapeType = s.shapeType; shapeRadius = s.shapeRadius; shapeAngle = s.shapeAngle;
        radiusThickness = s.radiusThickness; shapePosition = s.shapePosition; shapeRotation = s.shapeRotation;
        shapeScale = s.shapeScale; shapeTexture = s.shapeTexture;
        velocityEnabled = s.velocityEnabled; velocitySpace = s.velocitySpace; velocityX = s.velocityX; velocityY = s.velocityY; velocityZ = s.velocityZ;
        sizeEnabled = s.sizeEnabled; sizeOverLife = s.sizeOverLife;
        colorEnabled = s.colorEnabled; colorOverLife = s.colorOverLife;
        rotationEnabled = s.rotationEnabled; rotationOverLife = s.rotationOverLife;
        noiseEnabled = s.noiseEnabled; noiseDamping = s.noiseDamping; noiseStrength = s.noiseStrength;
        noiseFrequency = s.noiseFrequency; noiseScroll = s.noiseScroll; noiseQuality = s.noiseQuality;
        limitEnabled = s.limitEnabled; dragBySize = s.dragBySize; dragByVelocity = s.dragByVelocity; drag = s.drag;
    }

    public void Play(bool withChildren = true) { playing = true; emitting = true; paused = false; }
    public void Pause(bool withChildren = true) => paused = true;
    public void Stop(bool withChildren = true, ParticleSystemStopBehavior stopBehavior = ParticleSystemStopBehavior.StopEmitting)
    {
        emitting = false;
        elapsed = 0; owed = 0;
        if (stopBehavior == ParticleSystemStopBehavior.StopEmittingAndClear) { count = 0; playing = false; }
    }
    public void Clear(bool withChildren = true) => count = 0;
    public bool IsAlive(bool withChildren = true) => playing || count > 0;

    /// <summary>Emits <paramref name="n"/> particles now, from the shape, with the main settings.</summary>
    public void Emit(int n) { for (int i = 0; i < n; i++) Spawn(null); }

    /// <summary>Emits <paramref name="n"/> particles with what <paramref name="p"/> sets in place of the main settings
    /// (its position is in simulation space; with <see cref="EmitParams.applyShapeToPosition"/> the shape is added).</summary>
    public void Emit(EmitParams p, int n) { for (int i = 0; i < n; i++) Spawn(p); }

    float Random() => (float)((rng = rng * 6364136223846793005UL + 1442695040888963407UL) >> 40) / (1 << 24);

    void Ensure()
    {
        int n = Math.Max(1, maxParticles);
        if (position.Length == n) return;
        Array.Resize(ref position, n); Array.Resize(ref velocity, n); Array.Resize(ref age, n); Array.Resize(ref lifetime, n);
        Array.Resize(ref size, n); Array.Resize(ref rotation, n); Array.Resize(ref spin, n); Array.Resize(ref seed, n);
        Array.Resize(ref color, n);
        count = Math.Min(count, n);
    }

    void Spawn(EmitParams? given)
    {
        Ensure();
        if (count >= maxParticles) return;
        float t = duration > 0 ? elapsed / duration : 0;
        var (localPos, dir) = shapeEnabled ? ShapeSample() : (Vector3.Zero, Vector3.UnitZ);
        var p = localPos;
        var v = dir * startSpeed.Evaluate(t, Random());
        if (simulationSpace == ParticleSystemSimulationSpace.World)
        {
            p = transform.TransformPoint(p);
            v = transform.TransformDirection(v);
        }
        int i = count++;
        position[i] = p;
        velocity[i] = v;
        age[i] = 0;
        lifetime[i] = Math.Max(1e-3f, startLifetime.Evaluate(t, Random()));
        size[i] = startSize.Evaluate(t, Random());
        rotation[i] = startRotation.Evaluate(t, Random());
        color[i] = startColor.Evaluate(t, Random());
        seed[i] = Random();
        spin[i] = rotationEnabled ? rotationOverLife.Evaluate(0, seed[i]) : 0;
        if (given is not { } e) return;
        if (e.positionSet) position[i] = e.applyShapeToPosition ? e.position + p : e.position;
        if (e.velocitySet) velocity[i] = e.velocity;
        if (e.startLifetimeSet) lifetime[i] = Math.Max(1e-3f, e.startLifetime);
        if (e.startSizeSet) size[i] = e.startSize;
        if (e.rotationSet) rotation[i] = e.rotation * MathF.PI / 180;
        if (e.startColorSet) color[i] = e.startColor;
    }

    /// <summary>A point and a direction from the shape, in the system's own space.</summary>
    (Vector3, Vector3) ShapeSample()
    {
        Vector3 p, d;
        float r = shapeRadius;
        switch (shapeType)
        {
            case ParticleSystemShapeType.Sphere or ParticleSystemShapeType.SphereShell or ParticleSystemShapeType.Hemisphere or ParticleSystemShapeType.HemisphereShell:
            {
                d = OnSphere();
                if (shapeType is ParticleSystemShapeType.Hemisphere or ParticleSystemShapeType.HemisphereShell) d.Z = MathF.Abs(d.Z);
                float thick = shapeType is ParticleSystemShapeType.SphereShell or ParticleSystemShapeType.HemisphereShell ? 0 : radiusThickness;
                p = d * r * MathF.Cbrt(1 - thick * Random());
                break;
            }
            case ParticleSystemShapeType.Box or ParticleSystemShapeType.BoxShell or ParticleSystemShapeType.BoxEdge:
                p = new Vector3(Random() - 0.5f, Random() - 0.5f, Random() - 0.5f);
                d = Vector3.UnitZ;
                break;
            case ParticleSystemShapeType.Circle or ParticleSystemShapeType.CircleEdge:
            {
                float a = Random() * MathF.Tau, k = shapeType == ParticleSystemShapeType.CircleEdge ? 1 : MathF.Sqrt(1 - radiusThickness * Random());
                d = new Vector3(MathF.Cos(a), MathF.Sin(a), 0);
                p = d * r * k;
                break;
            }
            case ParticleSystemShapeType.SingleSidedEdge:
                p = new Vector3((Random() * 2 - 1) * r, 0, 0);
                d = Vector3.UnitY;
                break;
            default:   // a cone (and what isn't here yet): from a disc, spreading by its angle, along +Z
            {
                float a = Random() * MathF.Tau, k = MathF.Sqrt(1 - radiusThickness * Random());
                var across = new Vector3(MathF.Cos(a) * k, MathF.Sin(a) * k, 0);
                p = across * r;
                d = Vector3.Normalize(Vector3.UnitZ + across * MathF.Tan(Math.Clamp(shapeAngle, 0, 89.9f) * MathF.PI / 180));
                break;
            }
        }
        if (shapeRotation != Vector3.Zero)
        {
            var q = Euler.ToQuaternion(shapeRotation);
            p = Vector3.Transform(p, q); d = Vector3.Transform(d, q);
        }
        return (p * shapeScale + shapePosition, d);
    }

    Vector3 OnSphere()
    {
        float z = Random() * 2 - 1, a = Random() * MathF.Tau, s = MathF.Sqrt(1 - z * z);
        return new Vector3(s * MathF.Cos(a), s * MathF.Sin(a), z);
    }

    protected override void Update()
    {
        if (paused || (!playing && count == 0)) return;   // particles from Emit move even when it isn't playing
        float dt = Time.deltaTime * simulationSpeed;
        if (dt <= 0) return;
        Ensure();
        if (playing && emitting)
        {
            float t = duration > 0 ? elapsed / duration : 0;
            if (emissionEnabled)
            {
                owed += rateOverTime.Evaluate(t, Random()) * dt;
                if (!float.IsFinite(owed)) owed = owed > 0 ? maxParticles : 0;
                // no more than it holds: a huge rate would count down for ever (past 2^24, less one is the same float)
                float whole = MathF.Floor(owed);
                owed -= whole;
                for (int n = (int)MathF.Min(whole, maxParticles - count); n > 0; n--) Spawn(null);
            }
            elapsed += dt;
            if (elapsed >= duration)
            {
                if (loop) elapsed -= duration;
                else { emitting = false; elapsed = duration; }
            }
        }
        Simulate(dt);
        if (!emitting && count == 0) playing = false;
    }

    void Simulate(float dt)
    {
        var gravity = new Vector3(0, -9.81f * gravityModifier, 0);
        bool world = simulationSpace == ParticleSystemSimulationSpace.World;
        if (!world && gravityModifier != 0) gravity = transform.InverseTransformDirection(gravity);
        float noiseTime = (float)Time.time * noiseScroll;
        for (int i = 0; i < count;)
        {
            age[i] += dt;
            if (age[i] >= lifetime[i])
            {
                int last = --count;
                position[i] = position[last]; velocity[i] = velocity[last]; age[i] = age[last]; lifetime[i] = lifetime[last];
                size[i] = size[last]; rotation[i] = rotation[last]; spin[i] = spin[last]; seed[i] = seed[last]; color[i] = color[last];
                continue;
            }
            float t = age[i] / lifetime[i];
            velocity[i] += gravity * dt;
            if (limitEnabled && drag > 0)
            {
                float k = drag;
                if (dragBySize) k *= Math.Max(size[i], 1e-3f);
                if (dragByVelocity) k *= velocity[i].LengthSquared();
                velocity[i] *= Math.Max(0, 1 - k * dt);
            }
            var move = velocity[i];
            if (velocityEnabled)
            {
                var extra = new Vector3(velocityX.Evaluate(t, seed[i]), velocityY.Evaluate(t, seed[i]), velocityZ.Evaluate(t, seed[i]));
                bool extraWorld = velocitySpace == ParticleSystemSimulationSpace.World;
                if (extraWorld != world) extra = extraWorld ? transform.InverseTransformDirection(extra) : transform.TransformDirection(extra);
                move += extra;
            }
            if (noiseEnabled && noiseStrength != 0)
            {
                var at = position[i] * noiseFrequency;
                float strength = noiseDamping ? noiseStrength / Math.Max(noiseFrequency, 1e-3f) * noiseFrequency : noiseStrength;
                move += new Vector3(Noise(at.X, at.Y + noiseTime, at.Z, 0), Noise(at.X, at.Y + noiseTime, at.Z, 1), Noise(at.X, at.Y + noiseTime, at.Z, 2)) * strength;
            }
            position[i] += move * dt;
            if (rotationEnabled) rotation[i] += rotationOverLife.Evaluate(t, seed[i]) * dt;
            i++;
        }
    }

    /// <summary>Smooth value noise in -1..1 (one of three channels).</summary>
    static float Noise(float x, float y, float z, int channel)
    {
        int xi = (int)MathF.Floor(x), yi = (int)MathF.Floor(y), zi = (int)MathF.Floor(z);
        float fx = x - xi, fy = y - yi, fz = z - zi;
        fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy); fz = fz * fz * (3 - 2 * fz);
        float H(int a, int b, int c)
        {
            uint h = (uint)(a * 73856093 ^ b * 19349663 ^ c * 83492791 ^ channel * 2654435761u);
            h ^= h >> 13; h *= 0x5bd1e995; h ^= h >> 15;
            return (h & 0xffff) / 32767.5f - 1;
        }
        float L(float a, float b, float t) => a + (b - a) * t;
        return L(L(L(H(xi, yi, zi), H(xi + 1, yi, zi), fx), L(H(xi, yi + 1, zi), H(xi + 1, yi + 1, zi), fx), fy),
                 L(L(H(xi, yi, zi + 1), H(xi + 1, yi, zi + 1), fx), L(H(xi, yi + 1, zi + 1), H(xi + 1, yi + 1, zi + 1), fx), fy), fz);
    }

    /// <summary>Particle <paramref name="i"/> as drawn, in simulation space: size and colour over its life applied.</summary>
    internal void Look(int i, out float drawSize, out Color drawColor)
    {
        float t = age[i] / lifetime[i];
        drawSize = size[i] * (sizeEnabled ? sizeOverLife.Evaluate(t, seed[i]) : 1);
        drawColor = color[i];
        if (colorEnabled)
        {
            var c = colorOverLife.Evaluate(t, seed[i]);
            drawColor = new Color(drawColor.r * c.r, drawColor.g * c.g, drawColor.b * c.b, drawColor.a * c.a);
        }
    }

    // ---- Unity's value types ----

    /// <summary>A number that is constant, random between two, or follows a curve over time (Unity's MinMaxCurve).</summary>
    public struct MinMaxCurve
    {
        public ParticleSystemCurveMode mode;
        public float constant, constantMin, constantMax, curveMultiplier;
        public AnimationCurve curve, curveMin, curveMax;

        public MinMaxCurve(float constant) : this() { mode = ParticleSystemCurveMode.Constant; this.constant = constantMax = constant; curveMultiplier = 1; }
        public MinMaxCurve(float min, float max) : this() { mode = ParticleSystemCurveMode.TwoConstants; constantMin = min; constantMax = max; constant = max; curveMultiplier = 1; }
        public MinMaxCurve(float multiplier, AnimationCurve curve) : this() { mode = ParticleSystemCurveMode.Curve; curveMultiplier = multiplier; this.curve = curveMax = curve; }
        public MinMaxCurve(float multiplier, AnimationCurve min, AnimationCurve max) : this() { mode = ParticleSystemCurveMode.TwoCurves; curveMultiplier = multiplier; curveMin = min; curveMax = curve = max; }
        public static implicit operator MinMaxCurve(float constant) => new(constant);

        /// <summary>The value at <paramref name="time"/> (0..1), <paramref name="lerp"/> picking between the two.</summary>
        public readonly float Evaluate(float time, float lerp = 0.5f) => mode switch
        {
            ParticleSystemCurveMode.TwoConstants => constantMin + (constantMax - constantMin) * lerp,
            ParticleSystemCurveMode.Curve => (curve?.Evaluate(time) ?? 1) * curveMultiplier,
            ParticleSystemCurveMode.TwoCurves => ((curveMin?.Evaluate(time) ?? 0) + ((curveMax?.Evaluate(time) ?? 0) - (curveMin?.Evaluate(time) ?? 0)) * lerp) * curveMultiplier,
            _ => constant,
        };
    }

    /// <summary>A colour that is fixed, random between two, or follows a gradient (Unity's MinMaxGradient).</summary>
    public struct MinMaxGradient
    {
        public ParticleSystemGradientMode mode;
        public Color color, colorMin, colorMax;
        public Gradient gradient, gradientMin, gradientMax;

        public MinMaxGradient(Color color) : this() { mode = ParticleSystemGradientMode.Color; this.color = colorMax = color; }
        public MinMaxGradient(Gradient gradient) : this() { mode = ParticleSystemGradientMode.Gradient; this.gradient = gradientMax = gradient; }
        public MinMaxGradient(Color min, Color max) : this() { mode = ParticleSystemGradientMode.TwoColors; colorMin = min; colorMax = color = max; }
        public MinMaxGradient(Gradient min, Gradient max) : this() { mode = ParticleSystemGradientMode.TwoGradients; gradientMin = min; gradientMax = gradient = max; }
        public static implicit operator MinMaxGradient(Color color) => new(color);
        public static implicit operator MinMaxGradient(Gradient gradient) => new(gradient);

        public readonly Color Evaluate(float time, float lerp = 0.5f) => mode switch
        {
            ParticleSystemGradientMode.Gradient => gradient?.Evaluate(time) ?? Color.white,
            ParticleSystemGradientMode.TwoColors => Color.Lerp(colorMin, colorMax, lerp),
            ParticleSystemGradientMode.TwoGradients => Color.Lerp(gradientMin?.Evaluate(time) ?? Color.white, gradientMax?.Evaluate(time) ?? Color.white, lerp),
            ParticleSystemGradientMode.RandomColor => gradient?.Evaluate(lerp) ?? Color.white,
            _ => color,
        };
    }

    /// <summary>What one <see cref="Emit(EmitParams, int)"/> sets in place of the main settings.</summary>
    public struct EmitParams
    {
        internal bool positionSet, velocitySet, startLifetimeSet, startSizeSet, rotationSet, startColorSet;
        Vector3 p, v;
        float life, sz, rot;
        Color32 col;
        public Vector3 position { readonly get => p; set { p = value; positionSet = true; } }
        public Vector3 velocity { readonly get => v; set { v = value; velocitySet = true; } }
        public float startLifetime { readonly get => life; set { life = value; startLifetimeSet = true; } }
        public float startSize { readonly get => sz; set { sz = value; startSizeSet = true; } }
        /// <summary>Degrees (as Unity's EmitParams).</summary>
        public float rotation { readonly get => rot; set { rot = value; rotationSet = true; } }
        public Color32 startColor { readonly get => col; set { col = value; startColorSet = true; } }
        public bool applyShapeToPosition { get; set; }
        public void ResetPosition() => positionSet = false;
        public void ResetVelocity() => velocitySet = false;
        public void ResetStartColor() => startColorSet = false;
        public void ResetStartSize() => startSizeSet = false;
        public void ResetStartLifetime() => startLifetimeSet = false;
    }

    // ---- the modules: windows onto the system's settings ----

    public readonly struct MainModule(ParticleSystem s)
    {
        public float duration { get => s.duration; set => s.duration = Math.Max(0.05f, value); }
        public bool loop { get => s.loop; set => s.loop = value; }
        public bool playOnAwake { get => s.playOnAwake; set => s.playOnAwake = value; }
        public ParticleSystemSimulationSpace simulationSpace { get => s.simulationSpace; set => s.simulationSpace = value; }
        public ParticleSystemScalingMode scalingMode { get => s.scalingMode; set => s.scalingMode = value; }
        public int maxParticles { get => s.maxParticles; set => s.maxParticles = Math.Max(0, value); }
        public MinMaxCurve startLifetime { get => s.startLifetime; set => s.startLifetime = value; }
        public MinMaxCurve startSpeed { get => s.startSpeed; set => s.startSpeed = value; }
        public MinMaxCurve startSize { get => s.startSize; set => s.startSize = value; }
        public MinMaxCurve startRotation { get => s.startRotation; set => s.startRotation = value; }
        public MinMaxGradient startColor { get => s.startColor; set => s.startColor = value; }
        public MinMaxCurve gravityModifier { get => s.gravityModifier; set => s.gravityModifier = value.constant; }
        public float simulationSpeed { get => s.simulationSpeed; set => s.simulationSpeed = value; }
    }

    public readonly struct EmissionModule(ParticleSystem s)
    {
        public bool enabled { get => s.emissionEnabled; set => s.emissionEnabled = value; }
        public MinMaxCurve rateOverTime { get => s.rateOverTime; set => s.rateOverTime = value; }
        public float rateOverTimeMultiplier { get => s.rateOverTime.constant; set => s.rateOverTime = value; }
    }

    public readonly struct ShapeModule(ParticleSystem s)
    {
        public bool enabled { get => s.shapeEnabled; set => s.shapeEnabled = value; }
        public ParticleSystemShapeType shapeType { get => s.shapeType; set => s.shapeType = value; }
        public float radius { get => s.shapeRadius; set => s.shapeRadius = value; }
        public float radiusThickness { get => s.radiusThickness; set => s.radiusThickness = Math.Clamp(value, 0, 1); }
        /// <summary>The cone's spread, degrees.</summary>
        public float angle { get => s.shapeAngle; set => s.shapeAngle = value; }
        public Vector3 position { get => s.shapePosition; set => s.shapePosition = value; }
        /// <summary>Euler degrees.</summary>
        public Vector3 rotation { get => s.shapeRotation; set => s.shapeRotation = value; }
        public Vector3 scale { get => s.shapeScale; set => s.shapeScale = value; }
        /// <summary>Kept: particles aren't coloured from it yet.</summary>
        public Texture2D texture { get => s.shapeTexture; set => s.shapeTexture = value; }
    }

    public readonly struct VelocityOverLifetimeModule(ParticleSystem s)
    {
        public bool enabled { get => s.velocityEnabled; set => s.velocityEnabled = value; }
        public ParticleSystemSimulationSpace space { get => s.velocitySpace; set => s.velocitySpace = value; }
        public MinMaxCurve x { get => s.velocityX; set => s.velocityX = value; }
        public MinMaxCurve y { get => s.velocityY; set => s.velocityY = value; }
        public MinMaxCurve z { get => s.velocityZ; set => s.velocityZ = value; }
    }

    public readonly struct SizeOverLifetimeModule(ParticleSystem s)
    {
        public bool enabled { get => s.sizeEnabled; set => s.sizeEnabled = value; }
        public MinMaxCurve size { get => s.sizeOverLife; set => s.sizeOverLife = value; }
        public float sizeMultiplier { get => s.sizeOverLife.curveMultiplier; set { var c = s.sizeOverLife; c.curveMultiplier = value; s.sizeOverLife = c; } }
    }

    public readonly struct ColorOverLifetimeModule(ParticleSystem s)
    {
        public bool enabled { get => s.colorEnabled; set => s.colorEnabled = value; }
        public MinMaxGradient color { get => s.colorOverLife; set => s.colorOverLife = value; }
    }

    public readonly struct RotationOverLifetimeModule(ParticleSystem s)
    {
        public bool enabled { get => s.rotationEnabled; set => s.rotationEnabled = value; }
        /// <summary>Radians a second.</summary>
        public MinMaxCurve z { get => s.rotationOverLife; set => s.rotationOverLife = value; }
    }

    public readonly struct NoiseModule(ParticleSystem s)
    {
        public bool enabled { get => s.noiseEnabled; set => s.noiseEnabled = value; }
        public MinMaxCurve strength { get => s.noiseStrength; set => s.noiseStrength = value.constant; }
        public float frequency { get => s.noiseFrequency; set => s.noiseFrequency = value; }
        public MinMaxCurve scrollSpeed { get => s.noiseScroll; set => s.noiseScroll = value.constant; }
        public bool damping { get => s.noiseDamping; set => s.noiseDamping = value; }
        public ParticleSystemNoiseQuality quality { get => s.noiseQuality; set => s.noiseQuality = value; }
    }

    public readonly struct LimitVelocityOverLifetimeModule(ParticleSystem s)
    {
        public bool enabled { get => s.limitEnabled; set => s.limitEnabled = value; }
        public MinMaxCurve drag { get => s.drag; set => s.drag = value.constant; }
        public bool multiplyDragByParticleSize { get => s.dragBySize; set => s.dragBySize = value; }
        public bool multiplyDragByParticleVelocity { get => s.dragByVelocity; set => s.dragByVelocity = value; }
    }
}

/// <summary>Draws its object's <see cref="ParticleSystem"/> as squares facing the camera (Unity's
/// ParticleSystemRenderer), with its material's main texture and colour, unlit and see-through.</summary>
public sealed class ParticleSystemRenderer : Renderer, IFacesView
{
    internal override bool CastsShadows { get; set; }
    public ParticleSystemRenderMode renderMode = ParticleSystemRenderMode.Billboard;
    public ParticleSystemRenderSpace alignment = ParticleSystemRenderSpace.View;
    public ParticleSystemSortMode sortMode = ParticleSystemSortMode.None;
    /// <summary>Kept: sizes aren't limited on screen yet.</summary>
    public float maxParticleSize = 0.5f, minParticleSize;
    public float sortingFudge;

    ParticleSystem system;
    Billboard[] drawn = [];
    float[] keys = [];

    void IFacesView.Draw(SceneRenderer renderer, in Matrix4x4 world, Vector3 eye)
    {
        if (renderMode == ParticleSystemRenderMode.None) return;
        if (system == null || system.isDestroyed || system.entity != entity) system = GetComponent<ParticleSystem>();
        if (system == null || system.count == 0) return;
        int n = system.count;
        if (drawn.Length < system.position.Length) { drawn = new Billboard[system.position.Length]; keys = new float[drawn.Length]; }
        bool local = system.simulationSpace != ParticleSystemSimulationSpace.World;
        float scale = 1;
        if (local && system.scalingMode != ParticleSystemScalingMode.Shape)
        {
            var s = transform.lossyScale;
            scale = MathF.Max(MathF.Abs(s.X), MathF.Max(MathF.Abs(s.Y), MathF.Abs(s.Z)));
        }
        Color tint = Color.white;
        Texture2D texture = null;
        if (HasInputs)
        {
            Color emissive = Color.black; float metallic = 0, roughness = 0;
            Inputs(0, ref tint, ref emissive, ref metallic, ref roughness);
            texture = sharedMaterial?.mainTexture as Texture2D;
        }
        for (int i = 0; i < n; i++)
        {
            system.Look(i, out float size, out var color);
            var p = system.position[i];
            if (local) p = Vector3.Transform(p, world);
            drawn[i] = new Billboard
            {
                position = p, size = size * scale, rotation = system.rotation[i],
                color = new Color(color.r * tint.r, color.g * tint.g, color.b * tint.b, color.a * tint.a),
            };
            keys[i] = -Vector3.DistanceSquared(p, eye);   // far first
        }
        if (sortMode == ParticleSystemSortMode.Distance) Array.Sort(keys, drawn, 0, n);
        renderer.DrawBillboards(drawn.AsSpan(0, n), texture, renderMode == ParticleSystemRenderMode.HorizontalBillboard, sortingOrder);
    }
}
