using System;
using System.Collections.Generic;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.Utilities;

namespace UnityEngine.InputSystem
{
    /// <summary>A control on a device (a key, a stick, a stick's x axis) or the device itself. Leaf controls
    /// (axes, buttons) sample their value once per frame in InputSystem.KettleUpdate; composite controls
    /// (Vector2, sticks, d-pads) read their children. Reading never allocates.</summary>
    public abstract class InputControl
    {
        internal string m_Name, m_DisplayName, m_ShortDisplayName, m_Layout, m_Path;
        internal InputDevice m_Device;
        internal InputControl m_Parent;
        internal InputControl[] m_Children = Array.Empty<InputControl>();
        internal string[] m_Usages = Array.Empty<string>();
        internal string[] m_Aliases = Array.Empty<string>();
        internal bool m_Noisy, m_Synthetic;

        public string name => m_Name;
        public string displayName => m_DisplayName ?? m_Name;
        public string shortDisplayName => m_ShortDisplayName;
        public string path => m_Path ??= (m_Parent == null ? "/" + m_Name : m_Parent.path + "/" + m_Name);
        public string layout => m_Layout;
        public string variants => null;
        public InputDevice device => m_Device;
        public InputControl parent => m_Parent;
        public ReadOnlyArray<InputControl> children => new ReadOnlyArray<InputControl>(m_Children);
        public ReadOnlyArray<InternedString> usages
        {
            get
            {
                var a = new InternedString[m_Usages.Length];
                for (int i = 0; i < a.Length; i++) a[i] = new InternedString(m_Usages[i]);
                return a;
            }
        }
        public ReadOnlyArray<InternedString> aliases
        {
            get
            {
                var a = new InternedString[m_Aliases.Length];
                for (int i = 0; i < a.Length; i++) a[i] = new InternedString(m_Aliases[i]);
                return a;
            }
        }
        public bool noisy => m_Noisy;
        public bool synthetic => m_Synthetic;
        public abstract Type valueType { get; }
        public abstract int valueSizeInBytes { get; }
        public float magnitude => EvaluateMagnitude();

        /// <summary>How far the control is actuated (0..1 for buttons and normalized axes); -1 if it has no notion of it.</summary>
        public virtual float EvaluateMagnitude() => -1f;
        public bool IsActuated(float threshold = 0)
        {
            float m = EvaluateMagnitude();
            if (m < 0) return false;
            return threshold <= 0 ? m > 0 : m >= threshold;
        }

        public abstract object ReadValueAsObject();
        public virtual object ReadDefaultValueAsObject() => null;

        public InputControl this[string path]
        {
            get
            {
                var c = InputControlPath.TryFindChild(this, path);
                if (c == null) throw new KeyNotFoundException($"Cannot find control '{path}' as child of '{this}'");
                return c;
            }
        }

        public InputControl TryGetChildControl(string path) => InputControlPath.TryFindChild(this, path);
        public TControl TryGetChildControl<TControl>(string path) where TControl : InputControl => InputControlPath.TryFindChild(this, path) as TControl;
        public TControl GetChildControl<TControl>(string path) where TControl : InputControl => (TControl)this[path];
        public InputControl GetChildControl(string path) => this[path];

        public override string ToString() => $"{layout}:{path}";

        // ---- Kettle internals
        internal bool HasUsage(string usage)
        {
            for (int i = 0; i < m_Usages.Length; i++) if (string.Equals(m_Usages[i], usage, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        internal bool HasNameOrAlias(string n)
        {
            if (string.Equals(m_Name, n, StringComparison.OrdinalIgnoreCase)) return true;
            for (int i = 0; i < m_Aliases.Length; i++) if (string.Equals(m_Aliases[i], n, StringComparison.OrdinalIgnoreCase)) return true;
            return false;
        }

        /// <summary>Leaf controls sample their source here, once per frame.</summary>
        internal virtual void Sample() { }
        /// <summary>A leaf whose value differs from the previous frame's.</summary>
        internal virtual bool Changed => false;
        internal bool IsLeaf => m_Children.Length == 0;

        internal T Child<T>(T control, string name, string display, string layout) where T : InputControl
        {
            control.m_Name = name; control.m_DisplayName = display; control.m_Layout = layout;
            control.m_Parent = this;
            return control;
        }
    }

    public abstract class InputControl<TValue> : InputControl where TValue : struct
    {
        public override Type valueType => typeof(TValue);
        public override int valueSizeInBytes => System.Runtime.CompilerServices.Unsafe.SizeOf<TValue>();
        public TValue value => ReadValue();
        public abstract TValue ReadValue();
        public abstract TValue ReadValueFromPreviousFrame();
        public TValue ReadDefaultValue() => default;
        public TValue ReadUnprocessedValue() => ReadValue();
        public override object ReadValueAsObject() => ReadValue();
        public override object ReadDefaultValueAsObject() => default(TValue);
        public bool CompareValue(TValue a, TValue b) => EqualityComparer<TValue>.Default.Equals(a, b);
    }
}

namespace UnityEngine.InputSystem.Controls
{
    /// <summary>A float control. Kettle: the value comes from a sampler over InputHub state, read once per frame.</summary>
    public class AxisControl : InputControl<float>
    {
        public enum Clamp { None = 0, BeforeNormalize = 1, AfterNormalize = 2, ToConstantBeforeNormalize = 3 }

        internal Func<float> m_Source;
        internal float m_Current, m_Previous;
        /// <summary>Per-axis deadzone (stick axes): |v| below min reads 0, above max reads 1.</summary>
        internal float m_DeadzoneMin, m_DeadzoneMax;
        internal bool m_NoMagnitude;   // positions: no notion of actuation

        public Clamp clamp;
        public float clampMin, clampMax, clampConstant, normalizeMin, normalizeMax, normalizeZero;
        public bool normalize, invert, scale;
        public float scaleFactor = 1;

        public override float ReadValue() => m_Current;
        public override float ReadValueFromPreviousFrame() => m_Previous;
        public override float EvaluateMagnitude() => m_NoMagnitude ? -1f : Math.Abs(m_Current);

        internal override void Sample()
        {
            m_Previous = m_Current;
            float v = m_Source != null ? m_Source() : 0f;
            if (m_DeadzoneMax > 0) v = AxisDeadzone(v, m_DeadzoneMin, m_DeadzoneMax);
            m_Current = v;
        }

        /// <summary>Deltas (mouse motion, scroll) reset every frame: any non-zero value is a change.</summary>
        internal bool m_IsDelta;
        internal override bool Changed => m_IsDelta ? m_Current != 0 || m_Previous != 0 : m_Current != m_Previous;

        internal static float AxisDeadzone(float v, float min, float max)
        {
            float a = Math.Abs(v);
            if (a < min) return 0;
            if (a > max) return Math.Sign(v);
            return Math.Sign(v) * ((a - min) / (max - min));
        }
    }

    public class ButtonControl : AxisControl
    {
        public float pressPoint = -1;
        public static float s_GlobalDefaultButtonPressPoint => InputSystem.settings.defaultButtonPressPoint;
        public float pressPointOrDefault => pressPoint > 0 ? pressPoint : InputSystem.settings.defaultButtonPressPoint;

        public bool isPressed => m_Current >= pressPointOrDefault;
        public bool wasPressedThisFrame => m_Previous < pressPointOrDefault && m_Current >= pressPointOrDefault;
        public bool wasReleasedThisFrame => m_Previous >= pressPointOrDefault && m_Current < pressPointOrDefault;
        public bool IsValueConsideredPressed(float value) => value >= pressPointOrDefault;
        public override float EvaluateMagnitude() => m_Current;
    }

    public class KeyControl : ButtonControl
    {
        internal Key m_Key;
        internal int m_ScanCode;
        public Key keyCode => m_Key;
        public int scanCode => m_ScanCode;
    }

    /// <summary>True while any key is down.</summary>
    public class AnyKeyControl : ButtonControl { }

    public class IntegerControl : InputControl<int>
    {
        internal Func<int> m_Source;
        internal int m_Current, m_Previous;
        public override int ReadValue() => m_Current;
        public override int ReadValueFromPreviousFrame() => m_Previous;
        internal override void Sample() { m_Previous = m_Current; m_Current = m_Source != null ? m_Source() : 0; }
        internal override bool Changed => m_Current != m_Previous;
    }

    public class Vector2Control : InputControl<Vector2>
    {
        public AxisControl x { get; internal set; }
        public AxisControl y { get; internal set; }
        public override Vector2 ReadValue() => new Vector2(x.m_Current, y.m_Current);
        public override Vector2 ReadValueFromPreviousFrame() => new Vector2(x.m_Previous, y.m_Previous);
        public override float EvaluateMagnitude() => x.m_NoMagnitude ? -1f : ReadValue().magnitude;

        internal void SetAxes(AxisControl ax, AxisControl ay)
        {
            x = Child(ax, "x", "X", ax is ButtonControl ? "Button" : "Axis");
            y = Child(ay, "y", "Y", ay is ButtonControl ? "Button" : "Axis");
        }
    }

    /// <summary>Mouse delta / scroll: a Vector2 with up/down/left/right buttons.</summary>
    public class DeltaControl : Vector2Control
    {
        public ButtonControl up { get; internal set; }
        public ButtonControl down { get; internal set; }
        public ButtonControl left { get; internal set; }
        public ButtonControl right { get; internal set; }
    }

    /// <summary>A thumbstick: x/y with the default stick deadzone (radial on the vector, per axis on x/y).</summary>
    public class StickControl : Vector2Control
    {
        internal Func<float> m_RawX, m_RawY;
        public ButtonControl up { get; internal set; }
        public ButtonControl down { get; internal set; }
        public ButtonControl left { get; internal set; }
        public ButtonControl right { get; internal set; }
        internal Vector2 m_Current, m_Previous;

        public override Vector2 ReadValue() => m_Current;
        public override Vector2 ReadValueFromPreviousFrame() => m_Previous;
        public override float EvaluateMagnitude() => m_Current.magnitude;

        /// <summary>Sampled after the leaves (InputDevice.SampleAll).</summary>
        internal void SampleVector()
        {
            m_Previous = m_Current;
            var s = InputSystem.settings;
            m_Current = StickDeadzone(new Vector2(m_RawX(), m_RawY()), s.defaultDeadzoneMin, s.defaultDeadzoneMax);
        }

        internal static Vector2 StickDeadzone(Vector2 v, float min, float max)
        {
            float m = v.magnitude;
            if (m < min) return Vector2.zero;
            float n = m > max ? 1f : (m - min) / (max - min);
            return v * (n / m);
        }
    }

    /// <summary>A d-pad: four buttons; the value is (right - left, up - down), normalized on diagonals.</summary>
    public class DpadControl : Vector2Control
    {
        public ButtonControl up { get; internal set; }
        public ButtonControl down { get; internal set; }
        public ButtonControl left { get; internal set; }
        public ButtonControl right { get; internal set; }

        public override Vector2 ReadValue() => MakeDpadVector(up.m_Current, down.m_Current, left.m_Current, right.m_Current);
        public override Vector2 ReadValueFromPreviousFrame() => MakeDpadVector(up.m_Previous, down.m_Previous, left.m_Previous, right.m_Previous);
        public override float EvaluateMagnitude() => ReadValue().magnitude;

        public static Vector2 MakeDpadVector(bool up, bool down, bool left, bool right, bool normalize = true)
            => MakeDpadVector(up ? 1 : 0, down ? 1 : 0, left ? 1 : 0, right ? 1 : 0, normalize);

        public static Vector2 MakeDpadVector(float up, float down, float left, float right, bool normalize = true)
        {
            var v = new Vector2(right - left, up - down);
            if (normalize && v.x != 0 && v.y != 0) v = v.normalized;
            return v;
        }
    }
}
