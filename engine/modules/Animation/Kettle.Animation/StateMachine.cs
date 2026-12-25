using System;
using System.Collections.Generic;
using System.Numerics;

namespace Kettle.Animation
{
    /// <summary>How a transition condition tests its parameter.</summary>
    public enum ConditionOp
    {
        /// <summary>Float parameter greater than the threshold.</summary>
        Greater,
        /// <summary>Float parameter less than the threshold.</summary>
        Less,
        /// <summary>Bool (or trigger) parameter is set.</summary>
        IsTrue,
        /// <summary>Bool (or trigger) parameter is not set.</summary>
        IsFalse,
        /// <summary>Trigger parameter is set; the transition that uses it clears it.</summary>
        Trigger,
    }

    /// <summary>One test a transition needs to pass. All of a transition's conditions must pass.</summary>
    public struct Condition
    {
        public string Parameter;
        public ConditionOp Op;
        public float Threshold;

        public Condition(string parameter, ConditionOp op, float threshold = 0f) { Parameter = parameter; Op = op; Threshold = threshold; }

        public static Condition Greater(string parameter, float threshold) => new Condition(parameter, ConditionOp.Greater, threshold);
        public static Condition Less(string parameter, float threshold) => new Condition(parameter, ConditionOp.Less, threshold);
        public static Condition IsTrue(string parameter) => new Condition(parameter, ConditionOp.IsTrue);
        public static Condition IsFalse(string parameter) => new Condition(parameter, ConditionOp.IsFalse);
        public static Condition Trigger(string parameter) => new Condition(parameter, ConditionOp.Trigger);
    }

    /// <summary>
    /// Plays clips on one skeleton through states and crossfading transitions driven by parameters.
    /// Set everything up first (parameters, states, transitions); after that <see cref="Update"/> does not allocate.
    /// </summary>
    /// <remarks>
    /// Each update: time advances in the current state (and, during a crossfade, in the state being faded out),
    /// events crossed are raised, root motion is gathered, then transitions are checked (any-state ones first),
    /// and finally the pose is sampled. A transition that starts this update shows its first blended frame on the
    /// next update. While a crossfade runs only any-state transitions can interrupt it; the interrupted blend is
    /// frozen and faded out. Transitions to the state already playing are ignored.
    /// </remarks>
    public sealed class StateMachine
    {
        enum ParamKind : byte { Float, Bool, Trigger }

        struct Param { public string Name; public ParamKind Kind; public float F; public bool B; }

        sealed class State
        {
            public string Name;
            public Clip Clip;            // single-clip state
            public Clip[] Children;      // 1D blend state
            public float[] Thresholds;
            public int BlendParam = -1;
            public float Speed = 1f;
            public readonly List<Transition> Transitions = new List<Transition>();
            public float N, PrevN;       // normalized time (unwrapped) now and before the last advance
            public bool Fresh;
        }

        sealed class Transition
        {
            public int To;
            public float Duration;
            public bool HasExit;
            public float ExitTime;
            public int[] Params;
            public ConditionOp[] Ops;
            public float[] Thresholds;
        }

        /// <summary>The skeleton this machine animates.</summary>
        public readonly Skeleton Skeleton;
        /// <summary>Bone whose translation is extracted as root motion; -1 for none.</summary>
        public int RootBone = -1;
        /// <summary>When true (and <see cref="RootBone"/> is set) the root's movement goes to <see cref="RootDelta"/> instead of the pose.</summary>
        public bool RootMotion;
        /// <summary>
        /// How far the root bone's translation moved during the last <see cref="Update"/>, in the root bone's parent
        /// space (loop wraps included). Zero when root motion is off.
        /// </summary>
        public Vector3 RootDelta { get; private set; }
        /// <summary>Raised with the event's name each time playback crosses a clip event (once per crossing, every loop).</summary>
        public event Action<string> Event;

        Param[] _params = new Param[8];
        int _paramCount;
        readonly Dictionary<string, int> _paramIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        readonly List<State> _states = new List<State>();
        readonly Dictionary<string, int> _stateIndex = new Dictionary<string, int>(StringComparer.Ordinal);
        readonly List<Transition> _any = new List<Transition>();
        int _default = -1, _cur = -1, _from = -1;
        bool _fading;
        float _fadeT, _fadeDur;
        Vector3 _rootDelta;
        readonly Pose _src, _dst, _childA, _childB, _frozen;

        public StateMachine(Skeleton skeleton)
        {
            Skeleton = skeleton ?? throw new ArgumentNullException(nameof(skeleton));
            int n = skeleton.Count;
            _src = new Pose(n); _dst = new Pose(n); _childA = new Pose(n); _childB = new Pose(n); _frozen = new Pose(n);
        }

        // ---------------------------------------------------------------- parameters

        public void AddFloat(string name, float value = 0f) => AddParam(name, ParamKind.Float).F = value;
        public void AddBool(string name, bool value = false) => AddParam(name, ParamKind.Bool).B = value;
        public void AddTrigger(string name) => AddParam(name, ParamKind.Trigger);

        ref Param AddParam(string name, ParamKind kind)
        {
            if (name == null) throw new ArgumentNullException(nameof(name));
            if (_paramIndex.ContainsKey(name)) throw new ArgumentException($"Parameter '{name}' already exists.");
            if (_paramCount == _params.Length) Array.Resize(ref _params, _params.Length * 2);
            _paramIndex[name] = _paramCount;
            ref Param p = ref _params[_paramCount++];
            p.Name = name; p.Kind = kind;
            return ref p;
        }

        int ParamIndex(string name)
        {
            if (name != null && _paramIndex.TryGetValue(name, out int i)) return i;
            throw new KeyNotFoundException($"Animation parameter '{name}' does not exist.");
        }

        /// <summary>True if a parameter with this name exists.</summary>
        public bool HasParameter(string name) => name != null && _paramIndex.ContainsKey(name);
        public bool HasState(string name) => name != null && _stateIndex.ContainsKey(name);
        public void SetFloat(string name, float value) => _params[ParamIndex(name)].F = value;
        public float GetFloat(string name) => _params[ParamIndex(name)].F;
        public void SetBool(string name, bool value) => _params[ParamIndex(name)].B = value;
        /// <summary>For a trigger, true while it is set and not yet consumed.</summary>
        public bool GetBool(string name) => _params[ParamIndex(name)].B;
        /// <summary>Sets a trigger; it stays set until a transition that tests it fires.</summary>
        public void SetTrigger(string name) => _params[ParamIndex(name)].B = true;
        public void ResetTrigger(string name) => _params[ParamIndex(name)].B = false;

        // ---------------------------------------------------------------- states and transitions

        /// <summary>Adds a state that plays one clip. The first state added is the default.</summary>
        public int AddState(string name, Clip clip, float speed = 1f)
        {
            if (clip == null) throw new ArgumentNullException(nameof(clip));
            clip.SortEvents();
            return AddStateCore(new State { Name = name, Clip = clip, Speed = speed });
        }

        /// <summary>
        /// Adds a 1D blend state: the float <paramref name="parameter"/> picks the two children whose thresholds
        /// surround it and blends them. Children play in step (sharing normalized time); the state's length is the
        /// blend of their lengths. Events come from the child with the larger weight.
        /// </summary>
        public int AddBlendState(string name, string parameter, params (float threshold, Clip clip)[] children)
        {
            if (children == null || children.Length == 0) throw new ArgumentException("A blend state needs at least one child.");
            int p = ParamIndex(parameter);
            if (_params[p].Kind != ParamKind.Float) throw new ArgumentException($"Blend parameter '{parameter}' must be a float.");
            var th = new float[children.Length];
            var clips = new Clip[children.Length];
            for (int i = 0; i < children.Length; i++)
            {
                th[i] = children[i].threshold;
                clips[i] = children[i].clip ?? throw new ArgumentException("A blend child has no clip.");
                clips[i].SortEvents();
            }
            Array.Sort(th, clips);
            return AddStateCore(new State { Name = name, Children = clips, Thresholds = th, BlendParam = p });
        }

        int AddStateCore(State s)
        {
            if (s.Name == null) throw new ArgumentNullException("name");
            if (_stateIndex.ContainsKey(s.Name)) throw new ArgumentException($"State '{s.Name}' already exists.");
            _stateIndex[s.Name] = _states.Count;
            _states.Add(s);
            if (_default < 0) _default = _states.Count - 1;
            return _states.Count - 1;
        }

        int StateIndex(string name)
        {
            if (name != null && _stateIndex.TryGetValue(name, out int i)) return i;
            throw new KeyNotFoundException($"Animation state '{name}' does not exist.");
        }

        /// <summary>Makes this state the one the machine starts in.</summary>
        public void SetDefault(string name) => _default = StateIndex(name);

        /// <summary>
        /// Adds a transition. It fires when every condition passes and, if <paramref name="exitTime"/> is given,
        /// when the source state's normalized time reaches it (below 1 on a looping state: checked each loop as
        /// playback crosses that fraction). <paramref name="duration"/> is the crossfade in seconds (0 = cut).
        /// </summary>
        public void AddTransition(string from, string to, float duration, float? exitTime = null, params Condition[] conditions)
            => _states[StateIndex(from)].Transitions.Add(MakeTransition(to, duration, exitTime, conditions));

        /// <summary>Adds a transition that can fire from any state (checked before the current state's own).</summary>
        public void AddAnyTransition(string to, float duration, float? exitTime = null, params Condition[] conditions)
            => _any.Add(MakeTransition(to, duration, exitTime, conditions));

        Transition MakeTransition(string to, float duration, float? exitTime, Condition[] conditions)
        {
            conditions ??= Array.Empty<Condition>();
            var t = new Transition
            {
                To = StateIndex(to),
                Duration = duration,
                HasExit = exitTime.HasValue,
                ExitTime = exitTime ?? 0f,
                Params = new int[conditions.Length],
                Ops = new ConditionOp[conditions.Length],
                Thresholds = new float[conditions.Length],
            };
            for (int i = 0; i < conditions.Length; i++)
            {
                t.Params[i] = ParamIndex(conditions[i].Parameter);
                t.Ops[i] = conditions[i].Op;
                t.Thresholds[i] = conditions[i].Threshold;
            }
            return t;
        }

        // ---------------------------------------------------------------- playback state

        /// <summary>Name of the state playing (the destination during a crossfade), or null before the first update.</summary>
        public string CurrentState => _cur >= 0 ? _states[_cur].Name : null;
        /// <summary>Current state's playback position in loops (0..1 over the first play; keeps growing).</summary>
        public float NormalizedTime => _cur >= 0 ? _states[_cur].N : 0f;
        /// <summary>True while a crossfade is running.</summary>
        public bool IsInTransition => _fading;

        /// <summary>Jumps straight to a state, at a normalized time, with no crossfade.</summary>
        public void Play(string state, float normalizedTime = 0f)
        {
            _fading = false; _from = -1;
            Enter(StateIndex(state));
            State s = _states[_cur];
            s.N = s.PrevN = float.IsFinite(normalizedTime) ? normalizedTime : 0f;
            s.Fresh = s.N <= 0f;
        }

        /// <summary>Crossfades to a state over <paramref name="duration"/> seconds, from whatever is playing now.</summary>
        public void CrossFade(string state, float duration)
        {
            int to = StateIndex(state);
            if (_cur < 0 || duration <= 0f) { _fading = false; _from = -1; Enter(to); return; }
            if (to == _cur) return;
            BeginFade(to, duration);
        }

        /// <summary>Back to the default state at time 0, nothing fading, triggers cleared.</summary>
        public void Reset()
        {
            _fading = false; _from = -1; _cur = -1;
            for (int i = 0; i < _paramCount; i++) if (_params[i].Kind == ParamKind.Trigger) _params[i].B = false;
        }

        void Enter(int index)
        {
            _cur = index;
            State s = _states[index];
            s.N = 0f; s.PrevN = 0f; s.Fresh = true;
        }

        // ---------------------------------------------------------------- update

        /// <summary>
        /// Advances by <paramref name="dt"/> seconds, raises events, fires transitions and writes the resulting pose
        /// (rest pose for bones no clip animates) into <paramref name="output"/>.
        /// </summary>
        public void Update(float dt, Pose output)
        {
            _rootDelta = Vector3.Zero;
            if (_states.Count == 0) { output.SetBind(Skeleton); RootDelta = _rootDelta; return; }
            if (_cur < 0) Enter(_default);
            if (!float.IsFinite(dt)) dt = 0f;   // (a NaN speed would leave the states' times NaN from then on)

            float w = 1f;
            if (_fading)
            {
                _fadeT += dt;
                w = _fadeDur > 0f ? Math.Min(1f, _fadeT / _fadeDur) : 1f;
                if (_from >= 0) Advance(_states[_from], dt, 1f - w);
                if (_cur < 0) Enter(_default);
            }
            Advance(_states[_cur], dt, w);
            if (_cur < 0) Enter(_default);   // an event's listener called Reset
            if (_fading && w >= 1f) { _fading = false; _from = -1; }

            CheckTransitions();

            if (_fading)
            {
                SampleSource(_src);
                SampleState(_states[_cur], _dst);
                Pose.Blend(_src, _dst, FadeWeight, output);
            }
            else SampleState(_states[_cur], output);
            RootDelta = _rootDelta;
        }

        float FadeWeight => _fadeDur > 0f ? Math.Min(1f, _fadeT / _fadeDur) : 1f;

        void CheckTransitions()
        {
            State cur = _states[_cur];
            for (int i = 0; i < _any.Count; i++)
            {
                Transition t = _any[i];
                if (t.To != _cur && Passes(t, cur)) { Fire(t); return; }
            }
            if (_fading) return;
            var list = cur.Transitions;
            for (int i = 0; i < list.Count; i++)
            {
                Transition t = list[i];
                if (t.To != _cur && Passes(t, cur)) { Fire(t); return; }
            }
        }

        bool Passes(Transition t, State s)
        {
            if (t.HasExit && !ExitReached(s, t.ExitTime)) return false;
            var ps = t.Params;
            for (int i = 0; i < ps.Length; i++)
            {
                ref Param p = ref _params[ps[i]];
                bool ok = t.Ops[i] switch
                {
                    ConditionOp.Greater => p.F > t.Thresholds[i],
                    ConditionOp.Less => p.F < t.Thresholds[i],
                    ConditionOp.IsFalse => !p.B,
                    _ => p.B, // IsTrue, Trigger
                };
                if (!ok) return false;
            }
            return true;
        }

        bool ExitReached(State s, float e)
        {
            if (Loops(s) && e < 1f)
            {
                if (s.N <= s.PrevN) return false;
                float k = MathF.Floor(s.N - e);        // latest loop whose exit point is at or before N
                return k >= 0f && k + e > s.PrevN;     // ...and it was crossed this update
            }
            return s.N >= e;
        }

        void Fire(Transition t)
        {
            var ps = t.Params;
            for (int i = 0; i < ps.Length; i++)
                if (_params[ps[i]].Kind == ParamKind.Trigger) _params[ps[i]].B = false;
            if (t.Duration <= 0f) { _fading = false; _from = -1; Enter(t.To); return; }
            BeginFade(t.To, t.Duration);
        }

        void BeginFade(int to, float duration)
        {
            if (_fading)
            {
                // Interrupted mid-fade: freeze the blend as it stands and fade out of that.
                SampleSource(_src);
                SampleState(_states[_cur], _dst);
                Pose.Blend(_src, _dst, FadeWeight, _frozen);
                _from = -1;
            }
            else _from = _cur;
            Enter(to);
            _fading = true; _fadeT = 0f; _fadeDur = duration;
        }

        // ---------------------------------------------------------------- time, events, root motion

        void Advance(State s, float dt, float weight)
        {
            float prev = s.Fresh ? -1e-6f : s.N;   // a fresh state also raises its events at time 0
            s.Fresh = false;
            s.PrevN = s.N;
            float len = Length(s);
            float n = s.N + dt * s.Speed / (len > 1e-6f ? len : 1f);
            if (MathF.Abs(n) < 1e9f) s.N = n;   // past counting (an endless speed) it stands still

            if (s.Clip != null) { Process(s.Clip, prev, s.N, weight, true); return; }
            BlendPair(s, out int i, out int j, out float bw);
            if (i == j) Process(s.Children[i], prev, s.N, weight, true);
            else
            {
                Process(s.Children[i], prev, s.N, weight * (1f - bw), bw < 0.5f);
                Process(s.Children[j], prev, s.N, weight * bw, bw >= 0.5f);
            }
        }

        /// <summary>Raises events and gathers root motion for a clip played from normalized time n0 to n1.</summary>
        void Process(Clip clip, float n0, float n1, float weight, bool events)
        {
            float len = clip.Length;
            if (len <= 0f || n1 <= n0) return;
            float t0 = n0 * len, t1 = n1 * len;
            bool loop = clip.Loop;
            if (!loop) { if (t0 > len) t0 = len; if (t1 > len) t1 = len; }

            if (events && Event != null && clip.Events.Count > 0)
            {
                var evs = clip.Events;
                int k0 = loop ? Math.Max(0, (int)MathF.Floor(t0 / len)) : 0;
                int k1 = loop ? (int)MathF.Floor(t1 / len) : 0;
                if (k1 - k0 > 1000) k0 = k1 - 1000; // a huge dt must not hang the frame
                for (int k = k0; k <= k1; k++)
                {
                    float off = k * len;
                    for (int e = 0; e < evs.Count; e++)
                    {
                        float et = evs[e].Time + off;
                        if (et > t0 && et <= t1) Event?.Invoke(evs[e].Name);
                    }
                }
            }

            if (RootMotion && RootBone >= 0 && weight > 0f)
            {
                Vector3 fb = Skeleton.Bind[RootBone].T;
                if (t0 < 0f) t0 = 0f;
                Vector3 d;
                if (loop)
                {
                    float kp = MathF.Floor(t0 / len), kc = MathF.Floor(t1 / len);
                    d = clip.SampleTranslation(RootBone, t1 - kc * len, fb) - clip.SampleTranslation(RootBone, t0 - kp * len, fb);
                    if (kc > kp) d += (kc - kp) * (clip.SampleTranslation(RootBone, len, fb) - clip.SampleTranslation(RootBone, 0f, fb));
                }
                else d = clip.SampleTranslation(RootBone, t1, fb) - clip.SampleTranslation(RootBone, t0, fb);
                _rootDelta += d * weight;
            }
        }

        /// <summary>A state's length in seconds; for a blend state, the weighted blend of its children's lengths.</summary>
        float Length(State s)
        {
            if (s.Clip != null) return s.Clip.Length;
            BlendPair(s, out int i, out int j, out float w);
            return s.Children[i].Length * (1f - w) + s.Children[j].Length * w;
        }

        static bool Loops(State s) => s.Clip != null ? s.Clip.Loop : s.Children[0].Loop;

        void BlendPair(State s, out int i, out int j, out float w)
        {
            float v = _params[s.BlendParam].F;
            float[] th = s.Thresholds;
            int n = th.Length;
            if (v <= th[0]) { i = j = 0; w = 0f; return; }
            if (v >= th[n - 1]) { i = j = n - 1; w = 0f; return; }
            for (int k = 0; k < n - 1; k++)
            {
                if (v < th[k + 1])
                {
                    i = k; j = k + 1;
                    float span = th[k + 1] - th[k];
                    w = span > 0f ? (v - th[k]) / span : 1f;
                    return;
                }
            }
            i = j = n - 1; w = 0f;
        }

        // ---------------------------------------------------------------- sampling

        void SampleSource(Pose into)
        {
            if (_from >= 0) SampleState(_states[_from], into);
            else into.CopyFrom(_frozen);
        }

        void SampleState(State s, Pose into)
        {
            if (s.Clip != null) { SampleClip(s.Clip, s.N, into); return; }
            BlendPair(s, out int i, out int j, out float w);
            if (i == j || w <= 0f) { SampleClip(s.Children[i], s.N, into); return; }
            if (w >= 1f) { SampleClip(s.Children[j], s.N, into); return; }
            SampleClip(s.Children[i], s.N, _childA);
            SampleClip(s.Children[j], s.N, _childB);
            Pose.Blend(_childA, _childB, w, into);
        }

        void SampleClip(Clip clip, float n, Pose into)
        {
            into.SetBind(Skeleton);
            clip.Sample(clip.WrapTime(n * clip.Length), into);
            if (RootMotion && (uint)RootBone < (uint)Skeleton.Count)
                into.Local[RootBone].T = clip.SampleTranslation(RootBone, 0f, Skeleton.Bind[RootBone].T);
        }
    }
}
