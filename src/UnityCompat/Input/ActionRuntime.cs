using System;
using System.Collections.Generic;
using System.Globalization;
using UnityEngine.InputSystem.Controls;

namespace UnityEngine.InputSystem
{
    // The action runtime: binding resolution, composites, processors and the per-frame phase machine.
    //
    // Per frame (InputSystem.KettleUpdate → InputActionState.UpdateAll) each enabled action reads every bound
    // control (already sampled for the frame), picks the most actuated one (composites count as one source),
    // and runs its phase machine:
    //   Button      Waiting →(actuated) Started →(≥ press point) Performed →(< release point) Canceled → Waiting
    //   Value       Waiting →(actuated) Started + Performed, Performed again on every change, Canceled at rest
    //   PassThrough Performed on every change, never Started/Canceled (except when disabled)
    // WasPressedThisFrame / WasReleasedThisFrame / IsPressed follow the actuation crossing the press point
    // (InputSettings.defaultButtonPressPoint) with release at press point × buttonReleaseThreshold, for every
    // action type. A Button action enabled while its control is already held doesn't fire until it's pressed again.
    public sealed partial class InputAction
    {
        internal bool m_Enabled;
        internal InputActionPhase m_Phase = InputActionPhase.Disabled;
        internal Vector2 m_Value;
        internal bool m_ValueIsVector;
        internal float m_Actuation;
        internal InputControl m_ActiveControl;
        internal bool m_Pressed, m_IgnoreHeld;
        internal int m_PressedFrame = -1, m_ReleasedFrame = -1, m_PerformedFrame = -1;
        internal double m_StartTime;
        internal ActionResolution m_Resolution;
        int m_ResolvedDeviceVersion = -1, m_ResolvedBindingsVersion = -1;
        Processor[] m_ActionProcessors;

        internal void EnableInternal(bool raiseMapChange)
        {
            if (m_Enabled) return;
            EnsureResolved();
            if (!string.IsNullOrEmpty(m_Interactions)) Kettle.Log.NotYet("InputAction interactions (" + m_Interactions + "): treated as the default");
            m_Enabled = true;
            m_Phase = InputActionPhase.Waiting;
            m_Pressed = false;
            m_IgnoreHeld = m_Type != InputActionType.Value && !m_InitialStateCheck;
            m_ActiveControl = null;
            m_Value = default; m_Actuation = 0;
            InputActionState.Add(this);
            InputSystem.RaiseActionChange(this, InputActionChange.ActionEnabled);
        }

        internal void DisableInternal(bool raiseMapChange)
        {
            if (!m_Enabled) return;
            if (m_Phase == InputActionPhase.Started || m_Phase == InputActionPhase.Performed)
            {
                m_Value = default; m_Actuation = 0;
                Fire(InputActionPhase.Canceled, m_ActiveControl);
            }
            m_Enabled = false;
            m_Phase = InputActionPhase.Disabled;
            m_ActiveControl = null;
            m_Pressed = false;
            m_Value = default; m_Actuation = 0;
            InputActionState.Remove(this);
            InputSystem.RaiseActionChange(this, InputActionChange.ActionDisabled);
        }

        /// <summary>Re-resolves the bindings when devices or bindings changed. Returns true if it did.</summary>
        internal bool EnsureResolved()
        {
            InputSystem.EnsureInitialized();
            if (m_Resolution != null && m_ResolvedDeviceVersion == InputSystem.s_DeviceVersion && m_ResolvedBindingsVersion == m_BindingsVersion)
                return false;
            m_ResolvedDeviceVersion = InputSystem.s_DeviceVersion;
            m_ResolvedBindingsVersion = m_BindingsVersion;
            m_Resolution = ActionResolution.Resolve(this);
            m_ActionProcessors = Processor.Parse(m_Processors);
            if (m_ActiveControl != null && Array.IndexOf(m_Resolution.controls, m_ActiveControl) < 0) m_ActiveControl = null;
            return true;
        }

        internal int BindingIndexOf(InputControl control)
        {
            if (control == null) return -1;
            EnsureResolved();
            int i = Array.IndexOf(m_Resolution.controls, control);
            return i >= 0 ? m_Resolution.controlBinding[i] : -1;
        }

        // ---------------------------------------------------------------- the frame

        internal void Evaluate()
        {
            EnsureResolved();
            var r = m_Resolution;
            float bestMag = 0;
            Vector2 bestValue = default;
            bool bestIsVector = false;
            InputControl bestControl = null;
            bool activeStillActuated = false;
            float activeMag = 0; Vector2 activeValue = default; bool activeIsVector = false;
            bool passThrough = m_Type == InputActionType.PassThrough;
            InputControl changedControl = null; Vector2 changedValue = default; bool changedIsVector = false;

            var singles = r.singles;
            for (int i = 0; i < singles.Length; i++)
            {
                ref var s = ref singles[i];
                float mag = Read(s.control, s.processors, out Vector2 v, out bool isVec);
                if (passThrough && s.control.IsLeafOrChanged()) { if (changedControl == null) { changedControl = s.control; changedValue = v; changedIsVector = isVec; } }
                Consider(s.control, mag, v, isVec);
            }
            var composites = r.composites;
            for (int i = 0; i < composites.Length; i++)
            {
                var c = composites[i];
                float mag = c.Evaluate(out Vector2 v, out bool isVec, out InputControl driver);
                if (driver == null) continue;
                if (passThrough && c.changed && changedControl == null) { changedControl = driver; changedValue = v; changedIsVector = isVec; }
                Consider(driver, mag, v, isVec);
            }

            void Consider(InputControl control, float mag, Vector2 v, bool isVec)
            {
                if (control == m_ActiveControl && mag > 0) { activeStillActuated = true; activeMag = mag; activeValue = v; activeIsVector = isVec; }
                if (mag > bestMag) { bestMag = mag; bestValue = v; bestIsVector = isVec; bestControl = control; }
            }

            // keep the current driver on ties
            if (activeStillActuated && activeMag >= bestMag) { bestMag = activeMag; bestValue = activeValue; bestIsVector = activeIsVector; bestControl = m_ActiveControl; }

            if (passThrough)
            {
                if (changedControl == null) { bestControl = m_ActiveControl; bestValue = m_Value; bestIsVector = m_ValueIsVector; }
                else { bestControl = changedControl; bestValue = changedValue; bestIsVector = changedIsVector; }
                bestMag = bestIsVector ? bestValue.magnitude : Math.Abs(bestValue.x);
            }

            if (m_ActionProcessors.Length > 0)
            {
                if (bestIsVector) Processor.Apply(m_ActionProcessors, ref bestValue);
                else Processor.Apply(m_ActionProcessors, ref bestValue.x);
            }

            var settings = InputSystem.settings;
            float pressPoint = settings.defaultButtonPressPoint;
            float releasePoint = pressPoint * settings.buttonReleaseThreshold;
            int frame = InputSystem.s_UpdateCount;
            bool valueChanged = bestValue != m_Value || bestIsVector != m_ValueIsVector;
            m_Actuation = bestMag;
            m_Value = bestValue;
            m_ValueIsVector = bestIsVector;

            // a Button action enabled while held waits for the control to be let go (or pressed anew)
            if (m_IgnoreHeld)
            {
                bool freshPress = bestControl is ButtonControl bc && bc.wasPressedThisFrame;
                if (bestMag >= pressPoint && !freshPress) { m_Pressed = true; m_Value = default; m_Actuation = 0; return; }
                m_IgnoreHeld = false;
                if (m_Pressed && !freshPress) { m_Pressed = false; return; }
                m_Pressed = false;
            }

            // press / release (all action types)
            if (!m_Pressed && bestMag >= pressPoint) { m_Pressed = true; m_PressedFrame = frame; }
            else if (m_Pressed && bestMag < releasePoint) { m_Pressed = false; m_ReleasedFrame = frame; }

            switch (m_Type)
            {
                case InputActionType.Button:
                    if (m_Phase == InputActionPhase.Waiting && bestMag > 0)
                    {
                        m_ActiveControl = bestControl;
                        m_StartTime = InputSystem.s_UpdateTime;
                        Fire(InputActionPhase.Started, bestControl);
                        if (!m_Enabled) return;
                    }
                    if (m_Phase == InputActionPhase.Started && m_Pressed && m_PressedFrame == frame)
                    {
                        m_ActiveControl = bestControl;
                        m_PerformedFrame = frame;
                        Fire(InputActionPhase.Performed, bestControl);
                        if (!m_Enabled) return;
                    }
                    if ((m_Phase == InputActionPhase.Performed && !m_Pressed) || (m_Phase == InputActionPhase.Started && bestMag <= 0))
                    {
                        var c = m_ActiveControl;
                        Fire(InputActionPhase.Canceled, c);
                        if (!m_Enabled) return;
                        m_Phase = InputActionPhase.Waiting;
                        m_ActiveControl = null;
                    }
                    else if (bestControl != null && bestMag > 0) m_ActiveControl = bestControl;
                    break;

                case InputActionType.Value:
                    if (bestMag > 0)
                    {
                        if (m_Phase == InputActionPhase.Waiting)
                        {
                            m_ActiveControl = bestControl;
                            m_StartTime = InputSystem.s_UpdateTime;
                            Fire(InputActionPhase.Started, bestControl);
                            if (!m_Enabled) return;
                            m_PerformedFrame = frame;
                            Fire(InputActionPhase.Performed, bestControl);
                        }
                        else if (valueChanged || bestControl != m_ActiveControl)
                        {
                            m_ActiveControl = bestControl;
                            m_PerformedFrame = frame;
                            Fire(InputActionPhase.Performed, bestControl);
                        }
                    }
                    else if (m_Phase == InputActionPhase.Started || m_Phase == InputActionPhase.Performed)
                    {
                        Fire(InputActionPhase.Canceled, m_ActiveControl);
                        if (!m_Enabled) return;
                        m_Phase = InputActionPhase.Waiting;
                        m_ActiveControl = null;
                    }
                    break;

                case InputActionType.PassThrough:
                    if (bestControl != null && (valueChanged || bestControl != m_ActiveControl))
                    {
                        m_ActiveControl = bestControl;
                        m_PerformedFrame = frame;
                        Fire(InputActionPhase.Performed, bestControl);
                    }
                    break;
            }
        }

        static float Read(InputControl control, Processor[] processors, out Vector2 v, out bool isVector)
        {
            v = default; isVector = false;
            float mag;
            if (control is InputControl<Vector2> v2)
            {
                v = v2.ReadValue(); isVector = true;
                if (processors.Length > 0) Processor.Apply(processors, ref v);
                mag = processors.Length > 0 ? v.magnitude : control.EvaluateMagnitude();
                if (mag < 0) mag = v.magnitude;
            }
            else if (control is InputControl<float> f)
            {
                v.x = f.ReadValue();
                if (processors.Length > 0) Processor.Apply(processors, ref v.x);
                mag = processors.Length > 0 || control.EvaluateMagnitude() < 0 ? Math.Abs(v.x) : control.EvaluateMagnitude();
            }
            else if (control is InputControl<int> n)
            {
                v.x = n.ReadValue();
                mag = Math.Abs(v.x);
            }
            else mag = 0;
            return mag;
        }

        void Fire(InputActionPhase phase, InputControl control)
        {
            m_Phase = phase;
            var ctx = new CallbackContext { m_Action = this, m_Control = control, m_Phase = phase, m_Time = InputSystem.s_UpdateTime, m_StartTime = m_StartTime };
            Action<CallbackContext> h = phase switch
            {
                InputActionPhase.Started => started,
                InputActionPhase.Performed => performed,
                InputActionPhase.Canceled => canceled,
                _ => null,
            };
            if (h != null)
            {
                try { h(ctx); } catch (Exception e) { Kettle.Log.Exception(e, $"InputAction '{m_Name}' {phase}"); }
            }
            m_ActionMap?.RaiseTriggered(ctx);
            if (InputSystem.HasActionChangeListeners)
                InputSystem.RaiseActionChange(this, phase == InputActionPhase.Started ? InputActionChange.ActionStarted
                    : phase == InputActionPhase.Performed ? InputActionChange.ActionPerformed : InputActionChange.ActionCanceled);
            if (phase == InputActionPhase.Canceled && m_Enabled) m_Phase = InputActionPhase.Canceled;
        }
    }

    internal static class InputControlActionExtensions
    {
        internal static bool IsLeafOrChanged(this InputControl c)
        {
            if (c.IsLeaf) return c.Changed;
            if (c is Vector2Control v) return v.ReadValue() != v.ReadValueFromPreviousFrame();
            return false;
        }
    }

    // ------------------------------------------------------------------ the enabled set

    internal static class InputActionState
    {
        internal static readonly List<InputAction> s_Enabled = new List<InputAction>();
        static InputAction[] s_Buffer = new InputAction[64];

        internal static void Add(InputAction a) { if (!s_Enabled.Contains(a)) s_Enabled.Add(a); }
        internal static void Remove(InputAction a) => s_Enabled.Remove(a);

        internal static void UpdateAll()
        {
            int n = s_Enabled.Count;
            if (s_Buffer.Length < n) s_Buffer = new InputAction[Math.Max(n, s_Buffer.Length * 2)];
            s_Enabled.CopyTo(s_Buffer);
            for (int i = 0; i < n; i++)
            {
                var a = s_Buffer[i];
                s_Buffer[i] = null;
                if (a.m_Enabled) a.Evaluate();
            }
        }

        /// <summary>Devices came or went: re-resolve enabled actions and tell listeners their controls changed.</summary>
        internal static void DevicesChanged()
        {
            var notified = new HashSet<object>();
            foreach (var a in s_Enabled.ToArray())
            {
                if (!a.EnsureResolved()) continue;
                object owner = (object)a.actionMap?.asset ?? (object)a.actionMap ?? a;
                if (notified.Add(owner)) InputSystem.RaiseActionChange(owner, InputActionChange.BoundControlsChanged);
            }
        }
    }

    public static partial class InputSystem
    {
        internal static bool HasActionChangeListeners => onActionChange != null;
    }

    // ------------------------------------------------------------------ resolution

    internal sealed class ActionResolution
    {
        internal struct Single
        {
            public InputControl control;
            public int binding;
            public Processor[] processors;
        }

        public InputControl[] controls = Array.Empty<InputControl>();
        public int[] controlBinding = Array.Empty<int>();
        public Single[] singles = Array.Empty<Single>();
        public CompositeSource[] composites = Array.Empty<CompositeSource>();

        static readonly List<InputControl> s_Scratch = new List<InputControl>();

        internal static ActionResolution Resolve(InputAction action)
        {
            var res = new ActionResolution();
            var controls = new List<InputControl>();
            var controlBinding = new List<int>();
            var singles = new List<Single>();
            var composites = new List<CompositeSource>();
            var bindings = action.m_Bindings;
            CompositeSource current = null;
            for (int i = 0; i < bindings.Count; i++)
            {
                var b = bindings[i];
                if (b.m_IsComposite)
                {
                    current = CompositeSource.Create(b.effectivePath, i, Processor.Parse(b.effectiveProcessors));
                    if (current != null) composites.Add(current);
                    continue;
                }
                s_Scratch.Clear();
                InputControlPath.Resolve(b.effectivePath, s_Scratch);
                var procs = Processor.Parse(b.effectiveProcessors);
                if (b.m_IsPartOfComposite)
                {
                    if (current == null) continue;
                    foreach (var c in s_Scratch)
                    {
                        current.AddPart(b.m_Name, c, i, procs);
                        controls.Add(c); controlBinding.Add(i);
                    }
                    continue;
                }
                current = null;
                foreach (var c in s_Scratch)
                {
                    singles.Add(new Single { control = c, binding = i, processors = procs });
                    controls.Add(c); controlBinding.Add(i);
                }
            }
            foreach (var c in composites) c.Finish();
            res.controls = controls.ToArray();
            res.controlBinding = controlBinding.ToArray();
            res.singles = singles.ToArray();
            res.composites = composites.ToArray();
            return res;
        }
    }

    internal sealed class CompositeSource
    {
        enum Kind { Axis1D, Vector2D, ButtonWithOneModifier, OneModifier }

        struct Part
        {
            public int role;          // Axis1D: 0 negative, 1 positive; Vector2D: 0 up 1 down 2 left 3 right; modifiers: 0 modifier, 1 button/binding
            public InputControl control;
            public Processor[] processors;
        }

        Kind kind;
        public int binding;
        Processor[] processors;
        readonly List<Part> partList = new List<Part>();
        Part[] parts;
        int mode;                 // Vector2D: 0 DigitalNormalized, 1 Digital, 2 Analog
        int whichSideWins;        // Axis1D: 0 Neither, 1 Positive, 2 Negative
        float minValue = -1, maxValue = 1;
        Vector2 lastValue;
        public bool changed;

        internal static CompositeSource Create(string path, int binding, Processor[] processors)
        {
            string name = path ?? "";
            string args = null;
            int paren = name.IndexOf('(');
            if (paren >= 0) { args = name.Substring(paren + 1).TrimEnd(')'); name = name.Substring(0, paren); }
            var c = new CompositeSource { binding = binding, processors = processors };
            switch (name.Trim().ToLowerInvariant())
            {
                case "1daxis": case "axis": c.kind = Kind.Axis1D; break;
                case "2dvector": case "dpad": case "vector2": c.kind = Kind.Vector2D; break;
                case "buttonwithonemodifier": c.kind = Kind.ButtonWithOneModifier; break;
                case "onemodifier": c.kind = Kind.OneModifier; break;
                default: Kettle.Log.NotYet("input composite '" + name + "'"); return null;
            }
            if (args != null)
                foreach (var kv in args.Split(','))
                {
                    var p = kv.Split('=');
                    if (p.Length != 2) continue;
                    string key = p[0].Trim(), val = p[1].Trim();
                    float.TryParse(val, NumberStyles.Float, CultureInfo.InvariantCulture, out float f);
                    switch (key.ToLowerInvariant())
                    {
                        case "mode": c.mode = (int)f; break;
                        case "whichsidewins": c.whichSideWins = (int)f; break;
                        case "minvalue": c.minValue = f; break;
                        case "maxvalue": c.maxValue = f; break;
                    }
                }
            return c;
        }

        internal void AddPart(string partName, InputControl control, int bindingIndex, Processor[] procs)
        {
            int role = -1;
            string n = (partName ?? "").ToLowerInvariant();
            switch (kind)
            {
                case Kind.Axis1D: role = n == "negative" ? 0 : n == "positive" ? 1 : -1; break;
                case Kind.Vector2D: role = n == "up" ? 0 : n == "down" ? 1 : n == "left" ? 2 : n == "right" ? 3 : -1; break;
                default: role = n == "modifier" ? 0 : n == "button" || n == "binding" ? 1 : -1; break;
            }
            if (role < 0) { Kettle.Log.NotYet($"input composite part '{partName}'"); return; }
            partList.Add(new Part { role = role, control = control, processors = procs });
        }

        internal void Finish() => parts = partList.ToArray();

        /// <summary>The composite's value and actuation; driver = its most actuated part (null if it has no parts).</summary>
        internal float Evaluate(out Vector2 value, out bool isVector, out InputControl driver)
        {
            driver = null; value = default; isVector = false;
            if (parts.Length == 0) return 0;
            float a0 = 0, a1 = 0, a2 = 0, a3 = 0, best = -1;
            for (int i = 0; i < parts.Length; i++)
            {
                ref var p = ref parts[i];
                float m = PartValue(ref p);
                switch (p.role) { case 0: a0 = Math.Max(a0, m); break; case 1: a1 = Math.Max(a1, m); break; case 2: a2 = Math.Max(a2, m); break; case 3: a3 = Math.Max(a3, m); break; }
                if (m > best) { best = m; driver = p.control; }
            }
            float mag;
            switch (kind)
            {
                case Kind.Axis1D:
                {
                    float pp = InputSystem.settings.defaultButtonPressPoint;
                    bool neg = a0 > 0, pos = a1 > 0;
                    float v;
                    if (neg && pos) v = whichSideWins == 1 ? maxValue * a1 : whichSideWins == 2 ? minValue * a0 : 0;
                    else if (neg) v = minValue * a0;
                    else if (pos) v = maxValue * a1;
                    else v = 0;
                    value.x = v;
                    if (processors.Length > 0) Processor.Apply(processors, ref value.x);
                    mag = Math.Abs(value.x);
                    break;
                }
                case Kind.Vector2D:
                {
                    isVector = true;
                    if (mode != 2)
                    {
                        float pp = InputSystem.settings.defaultButtonPressPoint;
                        a0 = a0 >= pp ? 1 : 0; a1 = a1 >= pp ? 1 : 0; a2 = a2 >= pp ? 1 : 0; a3 = a3 >= pp ? 1 : 0;
                    }
                    var v = new Vector2(a3 - a2, a0 - a1);
                    if (mode == 0 && v.sqrMagnitude > 0) v = v.normalized;
                    value = v;
                    if (processors.Length > 0) Processor.Apply(processors, ref value);
                    mag = value.magnitude;
                    break;
                }
                default:
                {
                    float pp = InputSystem.settings.defaultButtonPressPoint;
                    value.x = a0 >= pp ? a1 : 0;
                    if (processors.Length > 0) Processor.Apply(processors, ref value.x);
                    mag = Math.Abs(value.x);
                    break;
                }
            }
            changed = value != lastValue;
            lastValue = value;
            return mag;
        }

        static float PartValue(ref Part p)
        {
            float v;
            if (p.control is InputControl<float> f) v = f.ReadValue();
            else if (p.control is InputControl<Vector2> v2) v = v2.ReadValue().magnitude;
            else v = Math.Max(0, p.control.EvaluateMagnitude());
            if (p.processors.Length > 0) Processor.Apply(p.processors, ref v);
            return Math.Abs(v);
        }
    }

    // ------------------------------------------------------------------ processors

    internal struct Processor
    {
        enum Kind { Invert, InvertVector2, Scale, ScaleVector2, Normalize, NormalizeVector2, Clamp, AxisDeadzone, StickDeadzone }

        Kind kind;
        float a, b, c;
        bool x, y;

        static readonly Processor[] None = Array.Empty<Processor>();
        static readonly Dictionary<string, Processor[]> s_Cache = new Dictionary<string, Processor[]>();

        /// <summary>"invertVector2(invertY=false),scaleVector2(x=2,y=2)".</summary>
        internal static Processor[] Parse(string text)
        {
            if (string.IsNullOrWhiteSpace(text)) return None;
            if (s_Cache.TryGetValue(text, out var cached)) return cached;
            var list = new List<Processor>();
            int i = 0;
            while (i < text.Length)
            {
                int paren = text.IndexOf('(', i), comma = text.IndexOf(',', i);
                string name, args = null;
                if (paren >= 0 && (comma < 0 || paren < comma))
                {
                    int close = text.IndexOf(')', paren);
                    if (close < 0) close = text.Length;
                    name = text.Substring(i, paren - i);
                    args = text.Substring(paren + 1, close - paren - 1);
                    i = close + 1;
                    if (i < text.Length && text[i] == ',') i++;
                }
                else
                {
                    int end = comma < 0 ? text.Length : comma;
                    name = text.Substring(i, end - i);
                    i = end + 1;
                }
                name = name.Trim();
                if (name.Length == 0) continue;
                var p = Make(name, args);
                if (p.HasValue) list.Add(p.Value);
            }
            var arr = list.Count == 0 ? None : list.ToArray();
            s_Cache[text] = arr;
            return arr;
        }

        static Processor? Make(string name, string args)
        {
            var d = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
            if (args != null)
                foreach (var kv in args.Split(','))
                {
                    var p = kv.Split('=');
                    if (p.Length == 2) d[p[0].Trim()] = p[1].Trim();
                }
            float F(string k, float def) => d.TryGetValue(k, out var s) && float.TryParse(s, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : def;
            bool B(string k, bool def) => d.TryGetValue(k, out var s) ? s.Equals("true", StringComparison.OrdinalIgnoreCase) || s == "1" : def;
            var st = InputSystem.settings;
            switch (name.ToLowerInvariant())
            {
                case "invert": return new Processor { kind = Kind.Invert };
                case "invertvector2": return new Processor { kind = Kind.InvertVector2, x = B("invertX", true), y = B("invertY", true) };
                case "scale": return new Processor { kind = Kind.Scale, a = F("factor", 1) };
                case "scalevector2": return new Processor { kind = Kind.ScaleVector2, a = F("x", 1), b = F("y", 1) };
                case "normalize": return new Processor { kind = Kind.Normalize, a = F("min", 0), b = F("max", 1), c = F("zero", 0) };
                case "normalizevector2": return new Processor { kind = Kind.NormalizeVector2 };
                case "clamp": return new Processor { kind = Kind.Clamp, a = F("min", 0), b = F("max", 1) };
                case "axisdeadzone": return new Processor { kind = Kind.AxisDeadzone, a = F("min", st.defaultDeadzoneMin), b = F("max", st.defaultDeadzoneMax) };
                case "stickdeadzone": return new Processor { kind = Kind.StickDeadzone, a = F("min", st.defaultDeadzoneMin), b = F("max", st.defaultDeadzoneMax) };
                default: Kettle.Log.NotYet("input processor '" + name + "'"); return null;
            }
        }

        internal static void Apply(Processor[] list, ref float v)
        {
            for (int i = 0; i < list.Length; i++)
            {
                var p = list[i];
                switch (p.kind)
                {
                    case Kind.Invert: v = -v; break;
                    case Kind.Scale: v *= p.a; break;
                    case Kind.Normalize:
                        if (p.b != p.a) v = p.c > p.a ? (v < p.c ? -(p.c - v) / (p.c - p.a) : (v - p.c) / (p.b - p.c)) : (v - p.a) / (p.b - p.a);
                        break;
                    case Kind.Clamp: v = Math.Clamp(v, p.a, p.b); break;
                    case Kind.AxisDeadzone: v = AxisControl.AxisDeadzone(v, p.a, p.b); break;
                }
            }
        }

        internal static void Apply(Processor[] list, ref Vector2 v)
        {
            for (int i = 0; i < list.Length; i++)
            {
                var p = list[i];
                switch (p.kind)
                {
                    case Kind.InvertVector2: if (p.x) v.x = -v.x; if (p.y) v.y = -v.y; break;
                    case Kind.ScaleVector2: v.x *= p.a; v.y *= p.b; break;
                    case Kind.NormalizeVector2: if (v.sqrMagnitude > 0) v = v.normalized; break;
                    case Kind.StickDeadzone: v = StickControl.StickDeadzone(v, p.a, p.b); break;
                    case Kind.Invert: v = -v; break;
                    case Kind.Scale: v *= p.a; break;
                }
            }
        }
    }
}
