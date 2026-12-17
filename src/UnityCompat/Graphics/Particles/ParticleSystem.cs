using UnityEngine;
using System;
using System.Collections.Generic;
using Kettle;
using Kettle.Compat;
using UnityEngine.Rendering;

namespace UnityEngine
{
    /// <summary>A CPU particle system covering the modules Bards uses (main, emission + bursts, shape, velocity, limit/drag,
    /// colour/size/rotation over lifetime, noise, force). <see cref="Step"/> is driven once a frame by GraphicsSystems;
    /// the renderer asks the sibling <see cref="ParticleSystemRenderer"/> to BuildMesh per camera. Allocation-free once warm.</summary>
    [RequireComponent(typeof(ParticleSystemRenderer))]
    public sealed partial class ParticleSystem : Component
    {
        internal MainData mainData = new MainData();
        internal EmissionData emissionData = new EmissionData();
        internal ShapeData shapeData = new ShapeData();
        internal VelocityData velocityData = new VelocityData();
        internal LimitData limitData = new LimitData();
        internal ColorData colorData = new ColorData();
        internal SizeData sizeData = new SizeData();
        internal RotationData rotationData = new RotationData();
        internal NoiseData noiseData = new NoiseData();
        internal ForceData forceData = new ForceData();

        internal struct P
        {
            public Vector3 position, velocity;
            public float size, rotation /*deg*/, angularVelocity /*deg/s*/, lifetime, age;
            public Color color;
            public uint seed;
        }
        internal P[] parts = new P[16];
        internal int count;
        int worldIndex = -1;
        bool playing, emitting, paused, startedOnce;
        float systemTime, emitAccumulator, delayLeft, distanceAccumulator;
        int[] burstCycles = new int[0];
        Vector3 lastEmitterPos; bool hasLastPos;
        uint seedCounter = 0x9E3779B9u;
        /// <summary>World bounds of the live particles (updated each Step).</summary>
        public Bounds WorldBounds;
        /// <summary>Bumped each Step that changed the particles.</summary>
        public int version;
        public static readonly Vector3 Gravity = new Vector3(0f, -9.81f, 0f);

        public MainModule main => new MainModule(this);
        public EmissionModule emission => new EmissionModule(this);
        public ShapeModule shape => new ShapeModule(this);
        public VelocityOverLifetimeModule velocityOverLifetime => new VelocityOverLifetimeModule(this);
        public LimitVelocityOverLifetimeModule limitVelocityOverLifetime => new LimitVelocityOverLifetimeModule(this);
        public ColorOverLifetimeModule colorOverLifetime => new ColorOverLifetimeModule(this);
        public SizeOverLifetimeModule sizeOverLifetime => new SizeOverLifetimeModule(this);
        public RotationOverLifetimeModule rotationOverLifetime => new RotationOverLifetimeModule(this);
        public NoiseModule noise => new NoiseModule(this);
        public ForceOverLifetimeModule forceOverLifetime => new ForceOverLifetimeModule(this);
        public InheritVelocityModule inheritVelocity => default;
        public TextureSheetAnimationModule textureSheetAnimation => default;
        public TrailModule trails => default;
        public CollisionModule collision => default;
        public SubEmittersModule subEmitters => default;
        public ExternalForcesModule externalForces => default;
        public LightsModule lights => default;
        public ColorBySpeedModule colorBySpeed => default;
        public SizeBySpeedModule sizeBySpeed => default;
        public RotationBySpeedModule rotationBySpeed => default;
        public CustomDataModule customData => default;
        public TriggerModule trigger => default;

        public bool isPlaying => playing && !paused;
        public bool isEmitting => playing && emitting && !paused;
        public bool isStopped => !playing && count == 0;
        public bool isPaused => paused;
        public int particleCount => count;
        public float time { get => systemTime; set => systemTime = Math.Max(0f, value); }
        public float totalTime => systemTime;
        public uint randomSeed { get; set; }
        public bool useAutoRandomSeed { get; set; } = true;
        public bool proceduralSimulationSupported => true;
        public bool has3DParticleRotations => false;
        public bool hasDistanceEmission => emissionData.enabled && emissionData.rateOverDistance.MaxValue() > 0;

        // ---- lifecycle ----

        internal override void OnEngineEnable()
        {
            if (worldIndex < 0) { worldIndex = RenderWorld.ParticleSystems.Count; RenderWorld.ParticleSystems.Add(this); }
            if (!startedOnce) { startedOnce = true; if (mainData.playOnAwake) Play(false); }
            else if (mainData.playOnAwake) Play(false);
        }
        internal override void OnEngineDisable()
        {
            var list = RenderWorld.ParticleSystems;
            int i = worldIndex;
            if (i < 0 || i >= list.Count || list[i] != (object)this) i = list.IndexOf(this);
            if (i >= 0)
            {
                int last = list.Count - 1;
                if (i != last) { list[i] = list[last]; list[i].worldIndex = i; }
                list.RemoveAt(last);
            }
            worldIndex = -1;
            StopSelf(ParticleSystemStopBehavior.StopEmittingAndClear);
        }
        internal override void CopyTo(Component target, Cloner.Map map)
        {
            base.CopyTo(target, map);
            var t = (ParticleSystem)target;
            t.mainData = mainData.Clone(); t.emissionData = emissionData.Clone(); t.shapeData = shapeData.Clone();
            t.velocityData = velocityData.Clone(); t.limitData = limitData.Clone(); t.colorData = colorData.Clone();
            t.sizeData = sizeData.Clone(); t.rotationData = rotationData.Clone(); t.noiseData = noiseData.Clone(); t.forceData = forceData.Clone();
            t.parts = new P[Math.Max(16, count)]; t.count = 0; t.worldIndex = -1; t.startedOnce = false; t.playing = false;
            t.burstCycles = new int[0]; t.hasLastPos = false;
        }

        // ---- control ----

        static readonly List<ParticleSystem> scratch = new List<ParticleSystem>();
        void ForEach(bool withChildren, Action<ParticleSystem> a)
        {
            if (!withChildren) { a(this); return; }
            var l = new List<ParticleSystem>();
            GetComponentsInChildren(true, l);
            foreach (var ps in l) a(ps);
        }

        public void Play() => Play(true);
        public void Play(bool withChildren) => ForEach(withChildren, ps => ps.PlaySelf());
        void PlaySelf()
        {
            if (paused) { paused = false; if (playing) return; }
            if (playing && emitting) return;
            playing = true; emitting = true; paused = false;
            systemTime = 0f; emitAccumulator = 0f; distanceAccumulator = 0f; hasLastPos = false;
            delayLeft = mainData.startDelay.Evaluate(0f, Rand01());
            if (burstCycles.Length < emissionData.burstCount) burstCycles = new int[emissionData.burstCount];
            Array.Clear(burstCycles, 0, burstCycles.Length);
            if (mainData.prewarm && mainData.loop) { float d = mainData.duration; for (float t = 0; t < d; t += 0.05f) Step(0.05f); }
        }
        public void Stop() => Stop(true, ParticleSystemStopBehavior.StopEmitting);
        public void Stop(bool withChildren) => Stop(withChildren, ParticleSystemStopBehavior.StopEmitting);
        public void Stop(bool withChildren, ParticleSystemStopBehavior stopBehavior) => ForEach(withChildren, ps => ps.StopSelf(stopBehavior));
        void StopSelf(ParticleSystemStopBehavior b)
        {
            emitting = false; paused = false;
            if (b == ParticleSystemStopBehavior.StopEmittingAndClear) { count = 0; playing = false; version++; WorldBounds = default; }
        }
        public void Pause() => Pause(true);
        public void Pause(bool withChildren) => ForEach(withChildren, ps => ps.paused = true);
        public void Clear() => Clear(true);
        public void Clear(bool withChildren) => ForEach(withChildren, ps => { ps.count = 0; ps.version++; });
        public bool IsAlive() => IsAlive(true);
        public bool IsAlive(bool withChildren)
        {
            if (count > 0 || (playing && emitting)) return true;
            if (!withChildren) return false;
            var l = new List<ParticleSystem>(); GetComponentsInChildren(true, l);
            foreach (var ps in l) if (ps != this && (ps.count > 0 || (ps.playing && ps.emitting))) return true;
            return false;
        }
        /// <summary>Unity's Simulate: fast-forward by t seconds, then pause.</summary>
        public void Simulate(float t) => Simulate(t, true, true, true);
        public void Simulate(float t, bool withChildren) => Simulate(t, withChildren, true, true);
        public void Simulate(float t, bool withChildren, bool restart) => Simulate(t, withChildren, restart, true);
        public void Simulate(float t, bool withChildren, bool restart, bool fixedTimeStep)
        {
            ForEach(withChildren, ps =>
            {
                if (restart) { ps.count = 0; ps.playing = false; ps.emitting = false; ps.PlaySelf(); }
                ps.paused = false;
                float step = fixedTimeStep ? Math.Max(0.005f, Time.fixedDeltaTime) : t;
                for (float done = 0; done < t; done += step) ps.Step(Math.Min(step, t - done));
                ps.paused = true;
            });
        }
        public void TriggerSubEmitter(int subEmitterIndex) => Kettle.Log.NotYet("ParticleSystem.TriggerSubEmitter");
        public void AllocateAxisOfRotationAttribute() { }
        public void AllocateMeshIndexAttribute() { }
        public void AllocateCustomDataAttribute(ParticleSystemCustomData stream) { }

        // ---- emission ----

        public void Emit(int count)
        {
            for (int i = 0; i < count; i++) EmitOne(default, false);
        }
        public void Emit(EmitParams emitParams, int count)
        {
            for (int i = 0; i < count; i++) EmitOne(emitParams, true);
        }

        uint NextSeed() { seedCounter = seedCounter * 1664525u + 1013904223u; return seedCounter ^ (seedCounter >> 16); }
        float Rand01() => (NextSeed() & 0xFFFFFF) / 16777216f;
        static float Hash01(uint seed, uint salt)
        {
            uint h = seed ^ (salt * 0x27d4eb2du);
            h ^= h >> 15; h *= 0x2c1b3c6du; h ^= h >> 12; h *= 0x297a2d39u; h ^= h >> 15;
            return (h & 0xFFFFFF) / 16777216f;
        }

        /// <summary>Scale applied to emission (shape) positions, per scaling mode.</summary>
        Vector3 ShapeScale()
        {
            var t = transform;
            switch (mainData.scalingMode)
            {
                case ParticleSystemScalingMode.Local: return t.localScale;
                default: return t.lossyScale;
            }
        }
        /// <summary>Scale applied to particle sizes and speeds, per scaling mode (Shape: none).</summary>
        internal float ParticleScale()
        {
            if (mainData.scalingMode == ParticleSystemScalingMode.Shape) return 1f;
            var s = ShapeScale();
            return (Math.Abs(s.x) + Math.Abs(s.y) + Math.Abs(s.z)) / 3f;
        }
        bool World => mainData.simulationSpace != ParticleSystemSimulationSpace.Local;

        void EmitOne(in EmitParams ep, bool hasParams)
        {
            int max = mainData.maxParticles;
            if (count >= max) return;
            if (count == parts.Length) Array.Resize(ref parts, Math.Min(Math.Max(parts.Length * 2, 16), Math.Max(max, 16)));
            if (count >= parts.Length) return;
            float normT = mainData.duration > 0 ? Mathf.Clamp01(systemTime / mainData.duration) : 0f;
            uint seed = hasParams && ep.m_RandomSeedSet ? ep.m_Particle.randomSeed : NextSeed();
            var p = new P { seed = seed, age = 0f };

            // shape: local-space position and direction
            Vector3 lp = Vector3.zero, dir = Vector3.forward;
            bool useShape = shapeData.enabled && (!hasParams || !ep.m_PositionSet || ep.m_ApplyShapeToPosition);
            if (useShape) SampleShape(seed, out lp, out dir);
            else if (!shapeData.enabled) dir = Vector3.forward;

            float speed = mainData.startSpeed.Evaluate(normT, Hash01(seed, 1));
            float pscale = ParticleScale();
            var t = transform;
            // to simulation space
            Vector3 pos, vel;
            if (World)
            {
                var m = Matrix4x4.TRS(t.position, t.rotation, mainData.scalingMode == ParticleSystemScalingMode.Shape || mainData.scalingMode == ParticleSystemScalingMode.Hierarchy ? ShapeScale() : t.localScale);
                pos = m.MultiplyPoint3x4(lp);
                vel = t.rotation * dir * speed * pscale;
            }
            else
            {
                // Local space: the render matrix applies the transform; shape-mode scaling must apply only to the shape
                pos = lp;
                if (mainData.scalingMode == ParticleSystemScalingMode.Shape) { var s = ShapeScale(); pos = Vector3.Scale(lp, s); }
                vel = dir * speed;
            }
            if (hasParams && ep.m_PositionSet) pos = ep.m_ApplyShapeToPosition ? ep.m_Particle.position + (pos - (World ? t.position : Vector3.zero)) : ep.m_Particle.position;
            if (hasParams && ep.m_VelocitySet) vel = ep.m_Particle.velocity;
            p.position = pos; p.velocity = vel;
            p.lifetime = hasParams && ep.m_StartLifetimeSet ? ep.m_Particle.startLifetime : mainData.startLifetime.Evaluate(normT, Hash01(seed, 2));
            p.lifetime = Math.Max(1e-4f, p.lifetime);
            p.size = hasParams && ep.m_StartSizeSet ? ep.m_Particle.startSize : mainData.startSize.Evaluate(normT, Hash01(seed, 3)) * (World ? pscale : 1f);
            p.rotation = hasParams && ep.m_RotationSet ? ep.m_Particle.rotation : mainData.startRotation.Evaluate(normT, Hash01(seed, 4)) * Mathf.Rad2Deg;
            if (mainData.flipRotation > 0 && Hash01(seed, 5) < mainData.flipRotation) p.rotation = -p.rotation;
            p.angularVelocity = hasParams && ep.m_AngularVelocitySet ? ep.m_Particle.angularVelocity : 0f;
            p.color = hasParams && ep.m_StartColorSet ? (Color)ep.m_Particle.startColor : mainData.startColor.Evaluate(normT, Hash01(seed, 6));
            parts[count++] = p;
            if (!playing) { playing = true; emitting = false; }
            version++;
        }

        void SampleShape(uint seed, out Vector3 pos, out Vector3 dir)
        {
            var s = shapeData;
            float r1 = Hash01(seed, 11), r2 = Hash01(seed, 12), r3 = Hash01(seed, 13);
            float thick = s.radiusThickness;
            switch (s.shapeType)
            {
                case ParticleSystemShapeType.Sphere:
                case ParticleSystemShapeType.SphereShell:
                case ParticleSystemShapeType.Hemisphere:
                case ParticleSystemShapeType.HemisphereShell:
                {
                    float z = 1f - 2f * r1;
                    float a = r2 * Mathf.PI * 2f * (s.arc / 360f);
                    float rr = Mathf.Sqrt(Math.Max(0, 1 - z * z));
                    dir = new Vector3(rr * Mathf.Cos(a), rr * Mathf.Sin(a), z);
                    if (s.shapeType == ParticleSystemShapeType.Hemisphere || s.shapeType == ParticleSystemShapeType.HemisphereShell) dir.z = Math.Abs(dir.z);
                    bool shell = s.shapeType == ParticleSystemShapeType.SphereShell || s.shapeType == ParticleSystemShapeType.HemisphereShell;
                    float inner = shell ? 1f : 1f - thick;
                    float rad = s.radius * Mathf.Pow(inner * inner * inner + (1 - inner * inner * inner) * r3, 1f / 3f);
                    pos = dir * rad;
                    break;
                }
                case ParticleSystemShapeType.Circle:
                case ParticleSystemShapeType.CircleEdge:
                {
                    float a = r1 * Mathf.PI * 2f * (s.arc / 360f);
                    float inner = s.shapeType == ParticleSystemShapeType.CircleEdge ? 1f : 1f - thick;
                    float rad = s.radius * Mathf.Sqrt(inner * inner + (1 - inner * inner) * r2);
                    dir = new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0f);
                    pos = dir * rad;
                    break;
                }
                case ParticleSystemShapeType.Box:
                case ParticleSystemShapeType.BoxShell:
                case ParticleSystemShapeType.BoxEdge:
                    pos = new Vector3(r1 - 0.5f, r2 - 0.5f, r3 - 0.5f);
                    dir = Vector3.forward;
                    break;
                case ParticleSystemShapeType.SingleSidedEdge:
                    pos = new Vector3((r1 - 0.5f) * 2f * s.radius, 0, 0);
                    dir = Vector3.up;
                    break;
                case ParticleSystemShapeType.Rectangle:
                    pos = new Vector3(r1 - 0.5f, r2 - 0.5f, 0);
                    dir = Vector3.forward;
                    break;
                default: // Cone family: base disc in XY, opening along +Z
                {
                    float a = r1 * Mathf.PI * 2f * (s.arc / 360f);
                    float inner = 1f - thick;
                    float f = Mathf.Sqrt(inner * inner + (1 - inner * inner) * r2);
                    var radial = new Vector3(Mathf.Cos(a), Mathf.Sin(a), 0f);
                    pos = radial * (s.radius * f);
                    float ang = s.angle * Mathf.Deg2Rad * f;
                    dir = new Vector3(radial.x * Mathf.Sin(ang), radial.y * Mathf.Sin(ang), Mathf.Cos(ang));
                    if (s.shapeType == ParticleSystemShapeType.ConeVolume || s.shapeType == ParticleSystemShapeType.ConeVolumeShell)
                        pos += dir * (s.length * r3);
                    break;
                }
            }
            if (s.randomDirectionAmount > 0f)
            {
                var rd = new Vector3(Hash01(seed, 21) * 2 - 1, Hash01(seed, 22) * 2 - 1, Hash01(seed, 23) * 2 - 1);
                if (rd.sqrMagnitude > 1e-6f) dir = Vector3.Slerp(dir, rd.normalized, s.randomDirectionAmount);
            }
            if (s.sphericalDirectionAmount > 0f && pos.sqrMagnitude > 1e-8f) dir = Vector3.Slerp(dir, pos.normalized, s.sphericalDirectionAmount);
            // shape transform
            if (s.position != Vector3.zero || s.rotation != Vector3.zero || s.scale != Vector3.one)
            {
                var q = Quaternion.Euler(s.rotation);
                pos = q * Vector3.Scale(pos, s.scale) + s.position;
                dir = q * dir;
            }
        }

        // ---- simulation ----

        /// <summary>Advances the system by dt seconds (scaled time; GraphicsSystems passes Time.deltaTime, or unscaled when the
        /// main module asks). Emits, moves, ages and kills particles; updates <see cref="WorldBounds"/>.</summary>
        public void Step(float dt)
        {
            if (paused || dt <= 0f) return;
            if (!playing && count == 0) return;
            dt *= mainData.simulationSpeed;
            var t = transform;

            // emission
            if (playing && emitting)
            {
                if (delayLeft > 0f) { delayLeft -= dt; if (delayLeft > 0f) goto simulate; dt = -delayLeft; delayLeft = 0f; }
                float dur = Math.Max(0.05f, mainData.duration);
                float prev = systemTime;
                float now = prev + dt;
                float normT = Mathf.Clamp01(prev / dur);
                if (emissionData.enabled)
                {
                    float rate = emissionData.rateOverTime.Evaluate(normT, Rand01());
                    if (rate > 0f)
                    {
                        emitAccumulator += rate * dt;
                        int n = (int)emitAccumulator;
                        emitAccumulator -= n;
                        for (int i = 0; i < n; i++) EmitOne(default, false);
                    }
                    float drate = emissionData.rateOverDistance.Evaluate(normT, Rand01());
                    var wp = t.position;
                    if (drate > 0f && hasLastPos)
                    {
                        distanceAccumulator += (wp - lastEmitterPos).magnitude * drate;
                        int n = (int)distanceAccumulator; distanceAccumulator -= n;
                        for (int i = 0; i < n; i++) EmitOne(default, false);
                    }
                    lastEmitterPos = wp; hasLastPos = true;
                    // bursts (within the current cycle)
                    if (emissionData.burstCount > 0)
                    {
                        if (burstCycles.Length < emissionData.burstCount) Array.Resize(ref burstCycles, emissionData.burstCount);
                        float cyclePrev = prev % dur, cycleNow = cyclePrev + dt;
                        for (int b = 0; b < emissionData.burstCount; b++)
                        {
                            var burst = emissionData.bursts[b];
                            int cycles = burst.cycleCount <= 0 ? int.MaxValue : burst.cycleCount;
                            while (burstCycles[b] < cycles)
                            {
                                float at = burst.time + burstCycles[b] * burst.repeatInterval;
                                if (at >= cycleNow || at >= dur) break;
                                if (at >= cyclePrev || (prev == 0f && at <= 0f))
                                {
                                    if (Rand01() <= burst.probability)
                                    {
                                        int n = (int)Math.Round(burst.count.Evaluate(normT, Rand01()));
                                        for (int i = 0; i < n; i++) EmitOne(default, false);
                                    }
                                }
                                burstCycles[b]++;
                            }
                        }
                    }
                }
                systemTime = now;
                if (now >= dur)
                {
                    if (mainData.loop)
                    {
                        systemTime = now % dur;
                        Array.Clear(burstCycles, 0, burstCycles.Length);
                    }
                    else { systemTime = dur; emitting = false; }
                }
            }

        simulate:
            Simulate(dt, t);
            if (playing && !emitting && count == 0)
            {
                playing = false;
                switch (mainData.stopAction)
                {
                    case ParticleSystemStopAction.Destroy: Destroy(gameObject); break;
                    case ParticleSystemStopAction.Disable: gameObject.SetActive(false); break;
                    case ParticleSystemStopAction.Callback: gameObject.SendMessage("OnParticleSystemStopped", SendMessageOptions.DontRequireReceiver); break;
                }
            }
        }

        void Simulate(float dt, Transform t)
        {
            if (count == 0) { WorldBounds = new Bounds(t.position, Vector3.zero); return; }
            bool world = World;
            Quaternion rot = t.rotation, invRot = Quaternion.Inverse(rot);
            float gravity = 0f;
            bool hasGravity = mainData.gravityModifier.MaxValue() != 0f || mainData.gravityModifier.mode == ParticleSystemCurveMode.TwoConstants;
            Vector3 gravityDir = world ? Gravity : invRot * Gravity;
            var vol = velocityData; var lim = limitData; var noi = noiseData; var frc = forceData; var rotm = rotationData;
            float scroll = noi.enabled ? noi.scrollSpeed.Evaluate(0f) * systemTime : 0f;
            int w = 0;
            Vector3 bmin = new Vector3(float.MaxValue, float.MaxValue, float.MaxValue), bmax = -bmin;
            float maxSize = 0f;
            for (int i = 0; i < count; i++)
            {
                var p = parts[i];
                p.age += dt;
                if (p.age >= p.lifetime) continue;
                float a = p.age / p.lifetime;
                if (hasGravity) { gravity = mainData.gravityModifier.Evaluate(a, Hash01(p.seed, 31)) * mainData.gravityModifierMultiplier; p.velocity += gravityDir * (gravity * dt); }
                if (frc.enabled)
                {
                    var f = new Vector3(frc.x.Evaluate(a, Hash01(p.seed, 41)), frc.y.Evaluate(a, Hash01(p.seed, 42)), frc.z.Evaluate(a, Hash01(p.seed, 43)));
                    p.velocity += ToSim(f, frc.space, world, rot, invRot) * dt;
                }
                if (lim.enabled)
                {
                    float drag = lim.drag.Evaluate(a, Hash01(p.seed, 51));
                    if (drag > 0f)
                    {
                        if (lim.multiplyDragByParticleSize) drag *= Math.Max(p.size, 1e-3f);
                        if (lim.multiplyDragByParticleVelocity) drag *= p.velocity.magnitude;
                        p.velocity *= Math.Max(0f, 1f - drag * dt);
                    }
                    if (lim.dampen > 0f)
                    {
                        float limit = lim.limit.Evaluate(a, Hash01(p.seed, 52));
                        float sp = p.velocity.magnitude;
                        if (sp > limit && sp > 1e-6f)
                        {
                            float target = Mathf.Lerp(sp, limit, 1f - Mathf.Pow(1f - lim.dampen, dt * 30f));
                            p.velocity *= target / sp;
                        }
                    }
                }
                var move = p.velocity;
                if (vol.enabled)
                {
                    var v = new Vector3(vol.x.Evaluate(a, Hash01(p.seed, 61)), vol.y.Evaluate(a, Hash01(p.seed, 62)), vol.z.Evaluate(a, Hash01(p.seed, 63)));
                    move += ToSim(v, vol.space, world, rot, invRot);
                    float sm = vol.speedModifier.Evaluate(a, Hash01(p.seed, 64));
                    if (sm != 1f) move *= sm;
                }
                if (noi.enabled)
                {
                    float str = noi.strength.Evaluate(a, Hash01(p.seed, 71));
                    var q = p.position * noi.frequency;
                    float sx = q.x + scroll, sy = q.y + scroll * 0.7f, sz = q.z + scroll * 1.3f;
                    var nv = new Vector3(ValueNoise(sx, sy, sz, 0), ValueNoise(sx, sy, sz, 1), ValueNoise(sx, sy, sz, 2));
                    if (noi.damping) str *= 1f; // strength already proportional to frequency in our model
                    move += nv * (str * noi.positionAmount.Evaluate(a));
                }
                p.position += move * dt;
                if (rotm.enabled) p.angularVelocity = rotm.z.Evaluate(a, Hash01(p.seed, 81)) * Mathf.Rad2Deg;
                p.rotation += p.angularVelocity * dt;
                parts[w++] = p;
                if (p.position.x < bmin.x) bmin.x = p.position.x; if (p.position.y < bmin.y) bmin.y = p.position.y; if (p.position.z < bmin.z) bmin.z = p.position.z;
                if (p.position.x > bmax.x) bmax.x = p.position.x; if (p.position.y > bmax.y) bmax.y = p.position.y; if (p.position.z > bmax.z) bmax.z = p.position.z;
                if (p.size > maxSize) maxSize = p.size;
            }
            count = w;
            version++;
            if (count == 0) { WorldBounds = new Bounds(t.position, Vector3.zero); return; }
            float sizeMul = sizeData.enabled ? Math.Max(1f, sizeData.size.MaxValue()) : 1f;
            var b = new Bounds((bmin + bmax) * 0.5f, bmax - bmin);
            if (!world)
            {
                // local → world (transform the 8 corners)
                b = Renderer.TransformBounds(b, t.localToWorldMatrix);
                maxSize *= ParticleScale();
            }
            b.Expand(maxSize * sizeMul);
            WorldBounds = b;
        }

        static Vector3 ToSim(Vector3 v, ParticleSystemSimulationSpace space, bool simWorld, Quaternion rot, Quaternion invRot)
        {
            bool vWorld = space != ParticleSystemSimulationSpace.Local;
            if (vWorld == simWorld) return v;
            return simWorld ? rot * v : invRot * v;
        }

        static float ValueNoise(float x, float y, float z, int ch)
        {
            int xi = (int)Math.Floor(x), yi = (int)Math.Floor(y), zi = (int)Math.Floor(z);
            float fx = x - xi, fy = y - yi, fz = z - zi;
            fx = fx * fx * (3 - 2 * fx); fy = fy * fy * (3 - 2 * fy); fz = fz * fz * (3 - 2 * fz);
            float L(int a, int b, int c) => Hash01((uint)(a * 73856093 ^ b * 19349663 ^ c * 83492791), (uint)(ch + 101)) * 2f - 1f;
            float x00 = L(xi, yi, zi) + (L(xi + 1, yi, zi) - L(xi, yi, zi)) * fx;
            float x10 = L(xi, yi + 1, zi) + (L(xi + 1, yi + 1, zi) - L(xi, yi + 1, zi)) * fx;
            float x01 = L(xi, yi, zi + 1) + (L(xi + 1, yi, zi + 1) - L(xi, yi, zi + 1)) * fx;
            float x11 = L(xi, yi + 1, zi + 1) + (L(xi + 1, yi + 1, zi + 1) - L(xi, yi + 1, zi + 1)) * fx;
            float y0 = x00 + (x10 - x00) * fy, y1 = x01 + (x11 - x01) * fy;
            return y0 + (y1 - y0) * fz;
        }

        // ---- per-particle appearance ----

        internal float SizeOf(in P p)
        {
            float s = p.size;
            if (sizeData.enabled) s *= sizeData.size.Evaluate(p.age / p.lifetime, Hash01(p.seed, 91));
            return s;
        }
        internal Color ColorOf(in P p)
        {
            var c = p.color;
            if (colorData.enabled) c *= colorData.color.Evaluate(p.age / p.lifetime, Hash01(p.seed, 92));
            return c;
        }
        internal float CurrentSize(in Particle p)
        {
            float s = p.startSize;
            if (sizeData.enabled && p.startLifetime > 0) s *= sizeData.size.Evaluate(1f - p.remainingLifetime / p.startLifetime, Hash01(p.randomSeed, 91));
            return s;
        }
        internal Color CurrentColor(in Particle p)
        {
            Color c = p.startColor;
            if (colorData.enabled && p.startLifetime > 0) c *= colorData.color.Evaluate(1f - p.remainingLifetime / p.startLifetime, Hash01(p.randomSeed, 92));
            return c;
        }
        /// <summary>The live particles in simulation space (Local: relative to the transform). For the renderer.</summary>
        internal ReadOnlySpan<P> Live => new ReadOnlySpan<P>(parts, 0, count);
        internal bool SimulatesInWorld => World;

        public int GetParticles(Particle[] particles) => GetParticles(particles, particles?.Length ?? 0, 0);
        public int GetParticles(Particle[] particles, int size) => GetParticles(particles, size, 0);
        public int GetParticles(Particle[] particles, int size, int offset)
        {
            if (particles == null) return 0;
            int n = Math.Min(Math.Min(size, particles.Length), Math.Max(0, count - offset));
            for (int i = 0; i < n; i++)
            {
                var p = parts[offset + i];
                particles[i] = new Particle
                {
                    position = p.position, velocity = p.velocity, remainingLifetime = p.lifetime - p.age, startLifetime = p.lifetime,
                    startColor = p.color, randomSeed = p.seed, startSize = p.size, startSize3D = new Vector3(p.size, p.size, p.size),
                    rotation = p.rotation, rotation3D = new Vector3(0, 0, p.rotation), angularVelocity = p.angularVelocity,
                };
            }
            return n;
        }
        public void SetParticles(Particle[] particles) => SetParticles(particles, particles?.Length ?? 0, 0);
        public void SetParticles(Particle[] particles, int size) => SetParticles(particles, size, 0);
        public void SetParticles(Particle[] particles, int size, int offset)
        {
            if (particles == null) return;
            size = Math.Min(size, particles.Length);
            int total = Math.Min(offset + size, mainData.maxParticles);
            if (parts.Length < total) Array.Resize(ref parts, total);
            for (int i = 0; offset + i < total; i++)
            {
                var s = particles[i];
                parts[offset + i] = new P
                {
                    position = s.position, velocity = s.velocity, lifetime = Math.Max(1e-4f, s.startLifetime), age = s.startLifetime - s.remainingLifetime,
                    color = s.startColor, seed = s.randomSeed, size = s.startSize, rotation = s.rotation, angularVelocity = s.angularVelocity,
                };
            }
            count = total;
            version++;
        }
    }
}
