using UnityEngine;
using System;
using Kettle;
using Kettle.Compat;

namespace UnityEngine
{
    public sealed partial class ParticleSystem
    {
        /// <summary>A float that is a constant, a curve, or a random pick between two constants or two curves.
        /// `lerp` picks between min and max (a per-particle random in the simulation).</summary>
        [Serializable]
        public struct MinMaxCurve
        {
            ParticleSystemCurveMode m_Mode;
            float m_CurveMultiplier, m_ConstantMin, m_ConstantMax;
            AnimationCurve m_CurveMin, m_CurveMax;

            public MinMaxCurve(float constant) : this() { m_Mode = ParticleSystemCurveMode.Constant; m_ConstantMax = constant; m_CurveMultiplier = 1f; }
            public MinMaxCurve(float multiplier, AnimationCurve curve) : this() { m_Mode = ParticleSystemCurveMode.Curve; m_CurveMultiplier = multiplier; m_CurveMax = curve; }
            public MinMaxCurve(float multiplier, AnimationCurve min, AnimationCurve max) : this() { m_Mode = ParticleSystemCurveMode.TwoCurves; m_CurveMultiplier = multiplier; m_CurveMin = min; m_CurveMax = max; }
            public MinMaxCurve(float min, float max) : this() { m_Mode = ParticleSystemCurveMode.TwoConstants; m_ConstantMin = min; m_ConstantMax = max; m_CurveMultiplier = 1f; }

            public ParticleSystemCurveMode mode { get => m_Mode; set => m_Mode = value; }
            public float curveMultiplier { get => m_CurveMultiplier; set => m_CurveMultiplier = value; }
            public float curveScalar { get => m_CurveMultiplier; set => m_CurveMultiplier = value; }
            public AnimationCurve curveMax { get => m_CurveMax; set => m_CurveMax = value; }
            public AnimationCurve curveMin { get => m_CurveMin; set => m_CurveMin = value; }
            public float constantMax { get => m_ConstantMax; set => m_ConstantMax = value; }
            public float constantMin { get => m_ConstantMin; set => m_ConstantMin = value; }
            public float constant { get => m_ConstantMax; set => m_ConstantMax = value; }
            public AnimationCurve curve { get => m_CurveMax; set => m_CurveMax = value; }

            public float Evaluate(float time) => Evaluate(time, 1f);
            public float Evaluate(float time, float lerpFactor)
            {
                switch (m_Mode)
                {
                    case ParticleSystemCurveMode.Constant: return m_ConstantMax;
                    case ParticleSystemCurveMode.TwoConstants: return m_ConstantMin + (m_ConstantMax - m_ConstantMin) * lerpFactor;
                    case ParticleSystemCurveMode.Curve: return (m_CurveMax != null ? m_CurveMax.Evaluate(time) : 0f) * m_CurveMultiplier;
                    default:
                        float a = m_CurveMin != null ? m_CurveMin.Evaluate(time) : 0f;
                        float b = m_CurveMax != null ? m_CurveMax.Evaluate(time) : 0f;
                        return (a + (b - a) * lerpFactor) * m_CurveMultiplier;
                }
            }
            /// <summary>True for the constant modes (cheap to evaluate, no time dependence).</summary>
            internal bool IsConstant => m_Mode == ParticleSystemCurveMode.Constant || m_Mode == ParticleSystemCurveMode.TwoConstants;
            /// <summary>The largest value it can take (for bounds).</summary>
            internal float MaxValue()
            {
                switch (m_Mode)
                {
                    case ParticleSystemCurveMode.Constant: return m_ConstantMax;
                    case ParticleSystemCurveMode.TwoConstants: return Math.Max(m_ConstantMin, m_ConstantMax);
                    default:
                        float m = 0f;
                        if (m_CurveMax != null) for (int i = 0; i < m_CurveMax.length; i++) m = Math.Max(m, m_CurveMax[i].value);
                        if (m_CurveMin != null) for (int i = 0; i < m_CurveMin.length; i++) m = Math.Max(m, m_CurveMin[i].value);
                        return m * m_CurveMultiplier;
                }
            }
            public static implicit operator MinMaxCurve(float constant) => new MinMaxCurve(constant);
        }

        /// <summary>A colour that is a constant, a gradient, or a random pick between two of either.</summary>
        [Serializable]
        public struct MinMaxGradient
        {
            ParticleSystemGradientMode m_Mode;
            Gradient m_GradientMin, m_GradientMax;
            Color m_ColorMin, m_ColorMax;

            public MinMaxGradient(Color color) : this() { m_Mode = ParticleSystemGradientMode.Color; m_ColorMax = color; }
            public MinMaxGradient(Gradient gradient) : this() { m_Mode = ParticleSystemGradientMode.Gradient; m_GradientMax = gradient; }
            public MinMaxGradient(Color min, Color max) : this() { m_Mode = ParticleSystemGradientMode.TwoColors; m_ColorMin = min; m_ColorMax = max; }
            public MinMaxGradient(Gradient min, Gradient max) : this() { m_Mode = ParticleSystemGradientMode.TwoGradients; m_GradientMin = min; m_GradientMax = max; }

            public ParticleSystemGradientMode mode { get => m_Mode; set => m_Mode = value; }
            public Gradient gradientMax { get => m_GradientMax; set => m_GradientMax = value; }
            public Gradient gradientMin { get => m_GradientMin; set => m_GradientMin = value; }
            public Color colorMax { get => m_ColorMax; set => m_ColorMax = value; }
            public Color colorMin { get => m_ColorMin; set => m_ColorMin = value; }
            public Color color { get => m_ColorMax; set => m_ColorMax = value; }
            public Gradient gradient { get => m_GradientMax; set => m_GradientMax = value; }

            public Color Evaluate(float time) => Evaluate(time, 1f);
            public Color Evaluate(float time, float lerpFactor)
            {
                switch (m_Mode)
                {
                    case ParticleSystemGradientMode.Color: return m_ColorMax;
                    case ParticleSystemGradientMode.TwoColors: return Color.Lerp(m_ColorMin, m_ColorMax, lerpFactor);
                    case ParticleSystemGradientMode.Gradient: return m_GradientMax != null ? m_GradientMax.Evaluate(time) : Color.white;
                    case ParticleSystemGradientMode.RandomColor: return m_GradientMax != null ? m_GradientMax.Evaluate(lerpFactor) : Color.white;
                    default:
                        var a = m_GradientMin != null ? m_GradientMin.Evaluate(time) : Color.white;
                        var b = m_GradientMax != null ? m_GradientMax.Evaluate(time) : Color.white;
                        return Color.Lerp(a, b, lerpFactor);
                }
            }
            public static implicit operator MinMaxGradient(Color color) => new MinMaxGradient(color);
            public static implicit operator MinMaxGradient(Gradient gradient) => new MinMaxGradient(gradient);
        }

        [Serializable]
        public struct Burst
        {
            float m_Time, m_RepeatInterval, m_Probability;
            MinMaxCurve m_Count;
            int m_CycleCount;
            public Burst(float time, short count) : this(time, new MinMaxCurve(count)) { }
            public Burst(float time, short minCount, short maxCount) : this(time, new MinMaxCurve(minCount, maxCount)) { }
            public Burst(float time, short minCount, short maxCount, int cycleCount, float repeatInterval) : this(time, new MinMaxCurve(minCount, maxCount), cycleCount, repeatInterval) { }
            public Burst(float time, MinMaxCurve count) { m_Time = time; m_Count = count; m_RepeatInterval = 0.01f; m_CycleCount = 1; m_Probability = 1f; }
            public Burst(float time, MinMaxCurve count, int cycleCount, float repeatInterval) { m_Time = time; m_Count = count; m_RepeatInterval = repeatInterval; m_CycleCount = cycleCount; m_Probability = 1f; }
            public float time { get => m_Time; set => m_Time = value; }
            public MinMaxCurve count { get => m_Count; set => m_Count = value; }
            public short minCount { get => (short)m_Count.constantMin; set => m_Count.constantMin = value; }
            public short maxCount { get => (short)m_Count.constantMax; set => m_Count.constantMax = value; }
            public int cycleCount { get => m_CycleCount; set => m_CycleCount = value; }
            public float repeatInterval { get => m_RepeatInterval; set => m_RepeatInterval = Math.Max(0.0001f, value); }
            public float probability { get => m_Probability; set => m_Probability = Mathf.Clamp01(value); }
        }

        /// <summary>One particle, as GetParticles/SetParticles see it. Rotation is in degrees, like Unity's.</summary>
        public struct Particle
        {
            public Vector3 position { get; set; }
            public Vector3 velocity { get; set; }
            public Vector3 animatedVelocity => Vector3.zero;
            public Vector3 totalVelocity => velocity;
            public float remainingLifetime { get; set; }
            public float startLifetime { get; set; }
            public Color32 startColor { get; set; }
            public uint randomSeed { get; set; }
            public Vector3 axisOfRotation { get; set; }
            public float startSize { get; set; }
            public Vector3 startSize3D { get; set; }
            public float rotation { get; set; }
            public Vector3 rotation3D { get; set; }
            public float angularVelocity { get; set; }
            public Vector3 angularVelocity3D { get; set; }
            [Obsolete] public float lifetime { get => remainingLifetime; set => remainingLifetime = value; }
            public float GetCurrentSize(ParticleSystem system) => system != null ? system.CurrentSize(this) : startSize;
            public Vector3 GetCurrentSize3D(ParticleSystem system) { float s = GetCurrentSize(system); return new Vector3(s, s, s); }
            public Color32 GetCurrentColor(ParticleSystem system) => system != null ? (Color32)system.CurrentColor(this) : startColor;
            public int GetMeshIndex(ParticleSystem system) => 0;
            public void SetMeshIndex(int index) { }
        }

        /// <summary>Overrides for <see cref="Emit(EmitParams, int)"/>: only the fields that were set replace the system's own values.</summary>
        public struct EmitParams
        {
            internal Particle m_Particle;
            internal bool m_PositionSet, m_VelocitySet, m_AxisOfRotationSet, m_RotationSet, m_AngularVelocitySet, m_StartSizeSet, m_StartColorSet,
                m_RandomSeedSet, m_StartLifetimeSet, m_MeshIndexSet, m_ApplyShapeToPosition;
            public Particle particle
            {
                get => m_Particle;
                set { m_Particle = value; m_PositionSet = m_VelocitySet = m_AxisOfRotationSet = m_RotationSet = m_AngularVelocitySet = m_StartSizeSet = m_StartColorSet = m_RandomSeedSet = m_StartLifetimeSet = true; }
            }
            public Vector3 position { get => m_Particle.position; set { m_Particle.position = value; m_PositionSet = true; } }
            public bool applyShapeToPosition { get => m_ApplyShapeToPosition; set => m_ApplyShapeToPosition = value; }
            public Vector3 velocity { get => m_Particle.velocity; set { m_Particle.velocity = value; m_VelocitySet = true; } }
            public float startLifetime { get => m_Particle.startLifetime; set { m_Particle.startLifetime = value; m_StartLifetimeSet = true; } }
            public float startSize { get => m_Particle.startSize; set { m_Particle.startSize = value; m_StartSizeSet = true; } }
            public Vector3 startSize3D { get => m_Particle.startSize3D; set { m_Particle.startSize3D = value; m_Particle.startSize = value.x; m_StartSizeSet = true; } }
            public Vector3 axisOfRotation { get => m_Particle.axisOfRotation; set { m_Particle.axisOfRotation = value; m_AxisOfRotationSet = true; } }
            public float rotation { get => m_Particle.rotation; set { m_Particle.rotation = value; m_RotationSet = true; } }
            public Vector3 rotation3D { get => m_Particle.rotation3D; set { m_Particle.rotation3D = value; m_Particle.rotation = value.z; m_RotationSet = true; } }
            public float angularVelocity { get => m_Particle.angularVelocity; set { m_Particle.angularVelocity = value; m_AngularVelocitySet = true; } }
            public Vector3 angularVelocity3D { get => m_Particle.angularVelocity3D; set { m_Particle.angularVelocity3D = value; m_Particle.angularVelocity = value.z; m_AngularVelocitySet = true; } }
            public Color32 startColor { get => m_Particle.startColor; set { m_Particle.startColor = value; m_StartColorSet = true; } }
            public uint randomSeed { get => m_Particle.randomSeed; set { m_Particle.randomSeed = value; m_RandomSeedSet = true; } }
            public int meshIndex { set => m_MeshIndexSet = true; }
            public void ResetPosition() => m_PositionSet = false;
            public void ResetVelocity() => m_VelocitySet = false;
            public void ResetAxisOfRotation() => m_AxisOfRotationSet = false;
            public void ResetRotation() => m_RotationSet = false;
            public void ResetAngularVelocity() => m_AngularVelocitySet = false;
            public void ResetStartSize() => m_StartSizeSet = false;
            public void ResetStartColor() => m_StartColorSet = false;
            public void ResetRandomSeed() => m_RandomSeedSet = false;
            public void ResetStartLifetime() => m_StartLifetimeSet = false;
            public void ResetMeshIndex() => m_MeshIndexSet = false;
        }

        // ---- module data (classes, shared by the module structs so `var m = ps.main; m.x = ...` writes through) ----

        internal sealed class MainData
        {
            public float duration = 5f;
            public bool loop = true, prewarm, playOnAwake = true, useUnscaledTime, flipRotationSet, startSize3D, startRotation3D;
            public MinMaxCurve startDelay = 0f, startLifetime = 5f, startSpeed = 5f, startSize = 1f, startSizeX = 1f, startSizeY = 1f, startSizeZ = 1f;
            public MinMaxCurve startRotation = 0f, startRotationX = 0f, startRotationY = 0f, startRotationZ = 0f, gravityModifier = 0f;
            public float flipRotation, simulationSpeed = 1f, gravityModifierMultiplier = 1f;
            public MinMaxGradient startColor = Color.white;
            public ParticleSystemSimulationSpace simulationSpace = ParticleSystemSimulationSpace.Local;
            public Transform customSimulationSpace;
            public ParticleSystemScalingMode scalingMode = ParticleSystemScalingMode.Local;
            public int maxParticles = 1000;
            public ParticleSystemEmitterVelocityMode emitterVelocityMode = ParticleSystemEmitterVelocityMode.Transform;
            public Vector3 emitterVelocity;
            public ParticleSystemStopAction stopAction;
            public ParticleSystemCullingMode cullingMode;
            public ParticleSystemRingBufferMode ringBufferMode;
            public Vector2 ringBufferLoopRange = new Vector2(0, 1);
            public MainData Clone() => (MainData)MemberwiseClone();
        }
        internal sealed class EmissionData
        {
            public bool enabled = true;
            public MinMaxCurve rateOverTime = 10f, rateOverDistance = 0f;
            public float rateOverTimeMultiplier = 1f, rateOverDistanceMultiplier = 1f;
            public Burst[] bursts = new Burst[0];
            public int burstCount;
            public EmissionData Clone() { var c = (EmissionData)MemberwiseClone(); c.bursts = (Burst[])bursts.Clone(); return c; }
        }
        internal sealed class ShapeData
        {
            public bool enabled = true, alignToDirection;
            public ParticleSystemShapeType shapeType = ParticleSystemShapeType.Cone;
            public float angle = 25f, radius = 1f, radiusThickness = 1f, arc = 360f, length = 5f, randomDirectionAmount, sphericalDirectionAmount, randomPositionAmount, donutRadius = 0.2f;
            public ParticleSystemShapeMultiModeValue arcMode, radiusMode;
            public float arcSpread, radiusSpread;
            public Vector3 position, rotation, scale = Vector3.one, boxThickness;
            public Mesh mesh; public MeshRenderer meshRenderer; public SkinnedMeshRenderer skinnedMeshRenderer; public Sprite sprite; public SpriteRenderer spriteRenderer;
            public Texture2D texture;
            public ParticleSystemMeshShapeType meshShapeType;
            public ShapeData Clone() => (ShapeData)MemberwiseClone();
        }
        internal sealed class VelocityData
        {
            public bool enabled;
            public MinMaxCurve x = 0f, y = 0f, z = 0f, orbitalX = 0f, orbitalY = 0f, orbitalZ = 0f, orbitalOffsetX = 0f, orbitalOffsetY = 0f, orbitalOffsetZ = 0f, radial = 0f, speedModifier = 1f;
            public ParticleSystemSimulationSpace space = ParticleSystemSimulationSpace.Local;
            public VelocityData Clone() => (VelocityData)MemberwiseClone();
        }
        internal sealed class LimitData
        {
            public bool enabled, separateAxes, multiplyDragByParticleSize = true, multiplyDragByParticleVelocity = true;
            public MinMaxCurve limit = 1f, limitX = 1f, limitY = 1f, limitZ = 1f, drag = 0f;
            public float dampen;
            public ParticleSystemSimulationSpace space = ParticleSystemSimulationSpace.Local;
            public LimitData Clone() => (LimitData)MemberwiseClone();
        }
        internal sealed class ColorData { public bool enabled; public MinMaxGradient color = Color.white; public ColorData Clone() => (ColorData)MemberwiseClone(); }
        internal sealed class SizeData
        {
            public bool enabled, separateAxes;
            public MinMaxCurve size = new MinMaxCurve(1f, new AnimationCurve(new Keyframe(0f, 0f), new Keyframe(1f, 1f))), x = 1f, y = 1f, z = 1f;
            public SizeData Clone() => (SizeData)MemberwiseClone();
        }
        internal sealed class RotationData
        {
            public bool enabled, separateAxes;
            public MinMaxCurve x = 0f, y = 0f, z = Mathf.PI / 4f;
            public RotationData Clone() => (RotationData)MemberwiseClone();
        }
        internal sealed class NoiseData
        {
            public bool enabled, separateAxes, damping = true, remapEnabled;
            public MinMaxCurve strength = 1f, strengthX = 1f, strengthY = 1f, strengthZ = 1f, scrollSpeed = 0f, positionAmount = 1f, rotationAmount = 0f, sizeAmount = 0f, remap = 0f;
            public float frequency = 0.5f, octaveMultiplier = 0.5f, octaveScale = 2f;
            public int octaveCount = 1;
            public ParticleSystemNoiseQuality quality = ParticleSystemNoiseQuality.High;
            public NoiseData Clone() => (NoiseData)MemberwiseClone();
        }
        internal sealed class ForceData
        {
            public bool enabled, randomized;
            public MinMaxCurve x = 0f, y = 0f, z = 0f;
            public ParticleSystemSimulationSpace space = ParticleSystemSimulationSpace.Local;
            public ForceData Clone() => (ForceData)MemberwiseClone();
        }

        // ---- module structs (the API) ----

        public struct MainModule
        {
            internal ParticleSystem ps; internal MainData d;
            internal MainModule(ParticleSystem ps) { this.ps = ps; d = ps.mainData; }
            public float duration { get => d.duration; set => d.duration = Math.Max(0.05f, value); }
            public bool loop { get => d.loop; set => d.loop = value; }
            public bool prewarm { get => d.prewarm; set => d.prewarm = value; }
            public MinMaxCurve startDelay { get => d.startDelay; set => d.startDelay = value; }
            public float startDelayMultiplier { get => d.startDelay.constantMax; set { var c = d.startDelay; c.constantMax = value; d.startDelay = c; } }
            public MinMaxCurve startLifetime { get => d.startLifetime; set => d.startLifetime = value; }
            public float startLifetimeMultiplier { get => d.startLifetime.constantMax; set { var c = d.startLifetime; c.constantMax = value; d.startLifetime = c; } }
            public MinMaxCurve startSpeed { get => d.startSpeed; set => d.startSpeed = value; }
            public float startSpeedMultiplier { get => d.startSpeed.constantMax; set { var c = d.startSpeed; c.constantMax = value; d.startSpeed = c; } }
            public bool startSize3D { get => d.startSize3D; set => d.startSize3D = value; }
            public MinMaxCurve startSize { get => d.startSize; set => d.startSize = value; }
            public float startSizeMultiplier { get => d.startSize.constantMax; set { var c = d.startSize; c.constantMax = value; d.startSize = c; } }
            public MinMaxCurve startSizeX { get => d.startSizeX; set => d.startSizeX = value; }
            public MinMaxCurve startSizeY { get => d.startSizeY; set => d.startSizeY = value; }
            public MinMaxCurve startSizeZ { get => d.startSizeZ; set => d.startSizeZ = value; }
            public bool startRotation3D { get => d.startRotation3D; set => d.startRotation3D = value; }
            public MinMaxCurve startRotation { get => d.startRotation; set => d.startRotation = value; }
            public float startRotationMultiplier { get => d.startRotation.constantMax; set { var c = d.startRotation; c.constantMax = value; d.startRotation = c; } }
            public MinMaxCurve startRotationX { get => d.startRotationX; set => d.startRotationX = value; }
            public MinMaxCurve startRotationY { get => d.startRotationY; set => d.startRotationY = value; }
            public MinMaxCurve startRotationZ { get => d.startRotationZ; set => d.startRotationZ = value; }
            public float flipRotation { get => d.flipRotation; set => d.flipRotation = value; }
            public MinMaxGradient startColor { get => d.startColor; set => d.startColor = value; }
            public MinMaxCurve gravityModifier { get => d.gravityModifier; set => d.gravityModifier = value; }
            public float gravityModifierMultiplier { get => d.gravityModifierMultiplier; set => d.gravityModifierMultiplier = value; }
            public ParticleSystemSimulationSpace simulationSpace { get => d.simulationSpace; set => d.simulationSpace = value; }
            public Transform customSimulationSpace { get => d.customSimulationSpace; set => d.customSimulationSpace = value; }
            public float simulationSpeed { get => d.simulationSpeed; set => d.simulationSpeed = value; }
            public bool useUnscaledTime { get => d.useUnscaledTime; set => d.useUnscaledTime = value; }
            public ParticleSystemScalingMode scalingMode { get => d.scalingMode; set => d.scalingMode = value; }
            public bool playOnAwake { get => d.playOnAwake; set => d.playOnAwake = value; }
            public int maxParticles { get => d.maxParticles; set => d.maxParticles = Math.Max(0, value); }
            public ParticleSystemEmitterVelocityMode emitterVelocityMode { get => d.emitterVelocityMode; set => d.emitterVelocityMode = value; }
            public Vector3 emitterVelocity { get => d.emitterVelocity; set => d.emitterVelocity = value; }
            public ParticleSystemStopAction stopAction { get => d.stopAction; set => d.stopAction = value; }
            public ParticleSystemRingBufferMode ringBufferMode { get => d.ringBufferMode; set => d.ringBufferMode = value; }
            public Vector2 ringBufferLoopRange { get => d.ringBufferLoopRange; set => d.ringBufferLoopRange = value; }
            public ParticleSystemCullingMode cullingMode { get => d.cullingMode; set => d.cullingMode = value; }
        }

        public struct EmissionModule
        {
            internal EmissionData d;
            internal EmissionModule(ParticleSystem ps) { d = ps.emissionData; }
            public bool enabled { get => d.enabled; set => d.enabled = value; }
            public MinMaxCurve rateOverTime { get => d.rateOverTime; set => d.rateOverTime = value; }
            public float rateOverTimeMultiplier { get => d.rateOverTime.constantMax; set { var c = d.rateOverTime; c.constantMax = value; d.rateOverTime = c; } }
            public MinMaxCurve rateOverDistance { get => d.rateOverDistance; set => d.rateOverDistance = value; }
            public float rateOverDistanceMultiplier { get => d.rateOverDistance.constantMax; set { var c = d.rateOverDistance; c.constantMax = value; d.rateOverDistance = c; } }
            public int burstCount { get => d.burstCount; set { if (value > d.bursts.Length) Array.Resize(ref d.bursts, value); d.burstCount = Math.Max(0, value); } }
            public void SetBursts(Burst[] bursts) => SetBursts(bursts, bursts?.Length ?? 0);
            public void SetBursts(Burst[] bursts, int size)
            {
                size = Math.Min(size, bursts?.Length ?? 0);
                if (d.bursts.Length < size) d.bursts = new Burst[size];
                if (size > 0) Array.Copy(bursts, d.bursts, size);
                d.burstCount = size;
            }
            public int GetBursts(Burst[] bursts) { int n = Math.Min(bursts.Length, d.burstCount); Array.Copy(d.bursts, bursts, n); return n; }
            public void SetBurst(int index, Burst burst) { if ((uint)index < (uint)d.burstCount) d.bursts[index] = burst; }
            public Burst GetBurst(int index) => (uint)index < (uint)d.burstCount ? d.bursts[index] : default;
        }

        public struct ShapeModule
        {
            internal ShapeData d;
            internal ShapeModule(ParticleSystem ps) { d = ps.shapeData; }
            public bool enabled { get => d.enabled; set => d.enabled = value; }
            public ParticleSystemShapeType shapeType { get => d.shapeType; set => d.shapeType = value; }
            public float randomDirectionAmount { get => d.randomDirectionAmount; set => d.randomDirectionAmount = value; }
            public float sphericalDirectionAmount { get => d.sphericalDirectionAmount; set => d.sphericalDirectionAmount = value; }
            public float randomPositionAmount { get => d.randomPositionAmount; set => d.randomPositionAmount = value; }
            public bool alignToDirection { get => d.alignToDirection; set => d.alignToDirection = value; }
            public float radius { get => d.radius; set => d.radius = Math.Max(0f, value); }
            public ParticleSystemShapeMultiModeValue radiusMode { get => d.radiusMode; set => d.radiusMode = value; }
            public float radiusSpread { get => d.radiusSpread; set => d.radiusSpread = value; }
            public float radiusThickness { get => d.radiusThickness; set => d.radiusThickness = Mathf.Clamp01(value); }
            public float angle { get => d.angle; set => d.angle = Mathf.Clamp(value, 0f, 90f); }
            public float length { get => d.length; set => d.length = value; }
            public Vector3 boxThickness { get => d.boxThickness; set => d.boxThickness = value; }
            public ParticleSystemMeshShapeType meshShapeType { get => d.meshShapeType; set => d.meshShapeType = value; }
            public Mesh mesh { get => d.mesh; set => d.mesh = value; }
            public MeshRenderer meshRenderer { get => d.meshRenderer; set => d.meshRenderer = value; }
            public SkinnedMeshRenderer skinnedMeshRenderer { get => d.skinnedMeshRenderer; set => d.skinnedMeshRenderer = value; }
            public Sprite sprite { get => d.sprite; set => d.sprite = value; }
            public SpriteRenderer spriteRenderer { get => d.spriteRenderer; set => d.spriteRenderer = value; }
            public Texture2D texture { get => d.texture; set => d.texture = value; }
            public float arc { get => d.arc; set => d.arc = Mathf.Clamp(value, 0f, 360f); }
            public ParticleSystemShapeMultiModeValue arcMode { get => d.arcMode; set => d.arcMode = value; }
            public float arcSpread { get => d.arcSpread; set => d.arcSpread = value; }
            public float donutRadius { get => d.donutRadius; set => d.donutRadius = value; }
            public Vector3 position { get => d.position; set => d.position = value; }
            public Vector3 rotation { get => d.rotation; set => d.rotation = value; }
            public Vector3 scale { get => d.scale; set => d.scale = value; }
        }

        public struct VelocityOverLifetimeModule
        {
            internal VelocityData d;
            internal VelocityOverLifetimeModule(ParticleSystem ps) { d = ps.velocityData; }
            public bool enabled { get => d.enabled; set => d.enabled = value; }
            public MinMaxCurve x { get => d.x; set => d.x = value; }
            public MinMaxCurve y { get => d.y; set => d.y = value; }
            public MinMaxCurve z { get => d.z; set => d.z = value; }
            public float xMultiplier { get => d.x.constantMax; set { var c = d.x; c.constantMax = value; d.x = c; } }
            public float yMultiplier { get => d.y.constantMax; set { var c = d.y; c.constantMax = value; d.y = c; } }
            public float zMultiplier { get => d.z.constantMax; set { var c = d.z; c.constantMax = value; d.z = c; } }
            public MinMaxCurve orbitalX { get => d.orbitalX; set => d.orbitalX = value; }
            public MinMaxCurve orbitalY { get => d.orbitalY; set => d.orbitalY = value; }
            public MinMaxCurve orbitalZ { get => d.orbitalZ; set => d.orbitalZ = value; }
            public MinMaxCurve orbitalOffsetX { get => d.orbitalOffsetX; set => d.orbitalOffsetX = value; }
            public MinMaxCurve orbitalOffsetY { get => d.orbitalOffsetY; set => d.orbitalOffsetY = value; }
            public MinMaxCurve orbitalOffsetZ { get => d.orbitalOffsetZ; set => d.orbitalOffsetZ = value; }
            public MinMaxCurve radial { get => d.radial; set => d.radial = value; }
            public MinMaxCurve speedModifier { get => d.speedModifier; set => d.speedModifier = value; }
            public float speedModifierMultiplier { get => d.speedModifier.constantMax; set { var c = d.speedModifier; c.constantMax = value; d.speedModifier = c; } }
            public ParticleSystemSimulationSpace space { get => d.space; set => d.space = value; }
        }

        public struct LimitVelocityOverLifetimeModule
        {
            internal LimitData d;
            internal LimitVelocityOverLifetimeModule(ParticleSystem ps) { d = ps.limitData; }
            public bool enabled { get => d.enabled; set => d.enabled = value; }
            public MinMaxCurve limit { get => d.limit; set => d.limit = value; }
            public float limitMultiplier { get => d.limit.constantMax; set { var c = d.limit; c.constantMax = value; d.limit = c; } }
            public MinMaxCurve limitX { get => d.limitX; set => d.limitX = value; }
            public MinMaxCurve limitY { get => d.limitY; set => d.limitY = value; }
            public MinMaxCurve limitZ { get => d.limitZ; set => d.limitZ = value; }
            public float dampen { get => d.dampen; set => d.dampen = Mathf.Clamp01(value); }
            public bool separateAxes { get => d.separateAxes; set => d.separateAxes = value; }
            public ParticleSystemSimulationSpace space { get => d.space; set => d.space = value; }
            public MinMaxCurve drag { get => d.drag; set => d.drag = value; }
            public float dragMultiplier { get => d.drag.constantMax; set { var c = d.drag; c.constantMax = value; d.drag = c; } }
            public bool multiplyDragByParticleSize { get => d.multiplyDragByParticleSize; set => d.multiplyDragByParticleSize = value; }
            public bool multiplyDragByParticleVelocity { get => d.multiplyDragByParticleVelocity; set => d.multiplyDragByParticleVelocity = value; }
        }

        public struct ColorOverLifetimeModule
        {
            internal ColorData d;
            internal ColorOverLifetimeModule(ParticleSystem ps) { d = ps.colorData; }
            public bool enabled { get => d.enabled; set => d.enabled = value; }
            public MinMaxGradient color { get => d.color; set => d.color = value; }
        }

        public struct SizeOverLifetimeModule
        {
            internal SizeData d;
            internal SizeOverLifetimeModule(ParticleSystem ps) { d = ps.sizeData; }
            public bool enabled { get => d.enabled; set => d.enabled = value; }
            public MinMaxCurve size { get => d.size; set => d.size = value; }
            public float sizeMultiplier { get => d.size.curveMultiplier; set { var c = d.size; c.curveMultiplier = value; d.size = c; } }
            public MinMaxCurve x { get => d.x; set => d.x = value; }
            public MinMaxCurve y { get => d.y; set => d.y = value; }
            public MinMaxCurve z { get => d.z; set => d.z = value; }
            public bool separateAxes { get => d.separateAxes; set => d.separateAxes = value; }
        }

        public struct RotationOverLifetimeModule
        {
            internal RotationData d;
            internal RotationOverLifetimeModule(ParticleSystem ps) { d = ps.rotationData; }
            public bool enabled { get => d.enabled; set => d.enabled = value; }
            public MinMaxCurve x { get => d.x; set => d.x = value; }
            public MinMaxCurve y { get => d.y; set => d.y = value; }
            public MinMaxCurve z { get => d.z; set => d.z = value; }
            public float zMultiplier { get => d.z.constantMax; set { var c = d.z; c.constantMax = value; d.z = c; } }
            public bool separateAxes { get => d.separateAxes; set => d.separateAxes = value; }
        }

        public struct NoiseModule
        {
            internal NoiseData d;
            internal NoiseModule(ParticleSystem ps) { d = ps.noiseData; }
            public bool enabled { get => d.enabled; set => d.enabled = value; }
            public bool separateAxes { get => d.separateAxes; set => d.separateAxes = value; }
            public MinMaxCurve strength { get => d.strength; set => d.strength = value; }
            public float strengthMultiplier { get => d.strength.constantMax; set { var c = d.strength; c.constantMax = value; d.strength = c; } }
            public MinMaxCurve strengthX { get => d.strengthX; set => d.strengthX = value; }
            public MinMaxCurve strengthY { get => d.strengthY; set => d.strengthY = value; }
            public MinMaxCurve strengthZ { get => d.strengthZ; set => d.strengthZ = value; }
            public float frequency { get => d.frequency; set => d.frequency = Math.Max(0.0001f, value); }
            public bool damping { get => d.damping; set => d.damping = value; }
            public int octaveCount { get => d.octaveCount; set => d.octaveCount = Mathf.Clamp(value, 1, 4); }
            public float octaveMultiplier { get => d.octaveMultiplier; set => d.octaveMultiplier = value; }
            public float octaveScale { get => d.octaveScale; set => d.octaveScale = value; }
            public ParticleSystemNoiseQuality quality { get => d.quality; set => d.quality = value; }
            public MinMaxCurve scrollSpeed { get => d.scrollSpeed; set => d.scrollSpeed = value; }
            public float scrollSpeedMultiplier { get => d.scrollSpeed.constantMax; set { var c = d.scrollSpeed; c.constantMax = value; d.scrollSpeed = c; } }
            public bool remapEnabled { get => d.remapEnabled; set => d.remapEnabled = value; }
            public MinMaxCurve remap { get => d.remap; set => d.remap = value; }
            public MinMaxCurve positionAmount { get => d.positionAmount; set => d.positionAmount = value; }
            public MinMaxCurve rotationAmount { get => d.rotationAmount; set => d.rotationAmount = value; }
            public MinMaxCurve sizeAmount { get => d.sizeAmount; set => d.sizeAmount = value; }
        }

        public struct ForceOverLifetimeModule
        {
            internal ForceData d;
            internal ForceOverLifetimeModule(ParticleSystem ps) { d = ps.forceData; }
            public bool enabled { get => d.enabled; set => d.enabled = value; }
            public MinMaxCurve x { get => d.x; set => d.x = value; }
            public MinMaxCurve y { get => d.y; set => d.y = value; }
            public MinMaxCurve z { get => d.z; set => d.z = value; }
            public ParticleSystemSimulationSpace space { get => d.space; set => d.space = value; }
            public bool randomized { get => d.randomized; set => d.randomized = value; }
        }

        /// <summary>Modules Bards doesn't use: settable, ignored by the simulation.</summary>
        public struct InheritVelocityModule { public bool enabled { get; set; } public ParticleSystemInheritVelocityMode mode { get; set; } public MinMaxCurve curve { get; set; } }
        public struct TextureSheetAnimationModule { public bool enabled { get; set; } public int numTilesX { get; set; } public int numTilesY { get; set; } public MinMaxCurve frameOverTime { get; set; } public MinMaxCurve startFrame { get; set; } public int cycleCount { get; set; } }
        public struct TrailModule { public bool enabled { get; set; } public float ratio { get; set; } public MinMaxCurve lifetime { get; set; } public float minVertexDistance { get; set; } public bool worldSpace { get; set; } public bool dieWithParticles { get; set; } public MinMaxCurve widthOverTrail { get; set; } public MinMaxGradient colorOverTrail { get; set; } public MinMaxGradient colorOverLifetime { get; set; } }
        public struct CollisionModule { public bool enabled { get; set; } public ParticleSystemCollisionType type { get; set; } public ParticleSystemCollisionMode mode { get; set; } public MinMaxCurve dampen { get; set; } public MinMaxCurve bounce { get; set; } public MinMaxCurve lifetimeLoss { get; set; } public LayerMask collidesWith { get; set; } public bool sendCollisionMessages { get; set; } }
        public struct SubEmittersModule { public bool enabled { get; set; } public int subEmittersCount => 0; }
        public struct ExternalForcesModule { public bool enabled { get; set; } public float multiplier { get; set; } }
        public struct LightsModule { public bool enabled { get; set; } public Light light { get; set; } public float ratio { get; set; } public int maxLights { get; set; } }
        public struct ColorBySpeedModule { public bool enabled { get; set; } public MinMaxGradient color { get; set; } public Vector2 range { get; set; } }
        public struct SizeBySpeedModule { public bool enabled { get; set; } public MinMaxCurve size { get; set; } public Vector2 range { get; set; } }
        public struct RotationBySpeedModule { public bool enabled { get; set; } public MinMaxCurve z { get; set; } public Vector2 range { get; set; } }
        public struct CustomDataModule { public bool enabled { get; set; } }
        public struct TriggerModule { public bool enabled { get; set; } }
    }
    public enum ParticleSystemCollisionType { Planes = 0, World = 1 }
    public enum ParticleSystemCollisionMode { Collision3D = 0, Collision2D = 1 }
}
