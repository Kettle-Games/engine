using System;
using System.Collections;
using System.Collections.Generic;
using System.Runtime.CompilerServices;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.Utilities;

namespace UnityEngine.InputSystem
{
    public enum InputActionType { Value, Button, PassThrough }
    public enum InputActionPhase { Disabled, Waiting, Started, Performed, Canceled }
    public enum InputActionChange
    {
        ActionEnabled, ActionDisabled, ActionMapEnabled, ActionMapDisabled,
        ActionStarted, ActionPerformed, ActionCanceled,
        BoundControlsAboutToChange, BoundControlsChanged,
    }

    public interface IInputActionCollection : IEnumerable<InputAction>
    {
        InputBinding? bindingMask { get; set; }
        ReadOnlyArray<InputDevice>? devices { get; set; }
        ReadOnlyArray<InputControlScheme> controlSchemes { get; }
        bool Contains(InputAction action);
        void Enable();
        void Disable();
    }

    public interface IInputActionCollection2 : IInputActionCollection
    {
        IEnumerable<InputBinding> bindings { get; }
        InputAction FindAction(string actionNameOrId, bool throwIfNotFound = false);
        int FindBinding(InputBinding mask, out InputAction action);
    }

    /// <summary>An action: bindings to controls, read once per frame (InputSystem.KettleUpdate) into a value and a
    /// phase. Reading it (ReadValue, WasPressedThisFrame, IsPressed...) never allocates.</summary>
    [Serializable]
    public sealed partial class InputAction : ICloneable, IDisposable
    {
        [SerializeField] internal string m_Name;
        [SerializeField] internal InputActionType m_Type;
        [SerializeField] internal string m_ExpectedControlType;
        [SerializeField] internal string m_Id;
        [SerializeField] internal string m_Processors;
        [SerializeField] internal string m_Interactions;
        [SerializeField] internal bool m_InitialStateCheck;
        internal InputActionMap m_ActionMap;
        internal readonly List<InputBinding> m_Bindings = new List<InputBinding>();
        InputBinding[] m_BindingsArray;
        internal int m_BindingsVersion;

        public InputAction() : this(null) { }

        public InputAction(string name = null, InputActionType type = default, string binding = null,
            string interactions = null, string processors = null, string expectedControlType = null)
        {
            m_Name = name;
            m_Type = type;
            m_Interactions = interactions;
            m_Processors = processors;
            m_ExpectedControlType = expectedControlType;
            m_Id = Guid.NewGuid().ToString();
            m_InitialStateCheck = type == InputActionType.Value;
            if (!string.IsNullOrEmpty(binding)) AddBindingInternal(new InputBinding(binding, name));
        }

        public string name => m_Name;
        public InputActionType type => m_Type;
        public Guid id => Guid.TryParse(m_Id, out var g) ? g : Guid.Empty;
        internal string idString => m_Id;
        public string expectedControlType { get => m_ExpectedControlType; set => m_ExpectedControlType = value; }
        public string processors => m_Processors;
        public string interactions => m_Interactions;
        public InputActionMap actionMap => m_ActionMap != null && !m_ActionMap.m_Hidden ? m_ActionMap : null;
        public bool wantsInitialStateCheck { get => m_InitialStateCheck || m_Type == InputActionType.Value; set => m_InitialStateCheck = value; }
        public InputBinding? bindingMask { get; set; }

        public ReadOnlyArray<InputBinding> bindings => new ReadOnlyArray<InputBinding>(m_BindingsArray ??= m_Bindings.ToArray());

        public ReadOnlyArray<InputControl> controls
        {
            get { EnsureResolved(); return new ReadOnlyArray<InputControl>(m_Resolution.controls); }
        }

        public InputControl activeControl => m_Enabled ? m_ActiveControl : null;
        public Type activeValueType => m_ActiveControl?.valueType;
        public InputActionPhase phase => m_Phase;
        public bool enabled => m_Enabled;
        public bool inProgress => m_Phase == InputActionPhase.Started || m_Phase == InputActionPhase.Performed;
        public bool triggered => WasPerformedThisFrame();

        public event Action<CallbackContext> started;
        public event Action<CallbackContext> performed;
        public event Action<CallbackContext> canceled;

        public void Enable() => EnableInternal(true);
        public void Disable() => DisableInternal(true);
        public void Dispose() { Disable(); }
        public InputAction Clone()
        {
            var clone = new InputAction(m_Name, m_Type, null, m_Interactions, m_Processors, m_ExpectedControlType);
            foreach (var b in m_Bindings) clone.AddBindingInternal(b);
            return clone;
        }
        object ICloneable.Clone() => Clone();

        public bool IsPressed() => m_Enabled && m_Pressed;
        public bool IsInProgress() => m_Enabled && inProgress;
        public bool WasPressedThisFrame() => m_Enabled && m_PressedFrame == InputSystem.s_UpdateCount;
        public bool WasReleasedThisFrame() => m_Enabled && m_ReleasedFrame == InputSystem.s_UpdateCount;
        public bool WasPerformedThisFrame() => m_Enabled && m_PerformedFrame == InputSystem.s_UpdateCount;
        public bool WasCompletedThisFrame() => WasPerformedThisFrame();
        public float GetTimeoutCompletionPercentage() => m_Phase == InputActionPhase.Performed ? 1f : 0f;

        /// <summary>The action's current value (default when disabled or not actuated).</summary>
        public TValue ReadValue<TValue>() where TValue : struct => m_Enabled ? Convert<TValue>(m_Value, m_ValueIsVector) : default;
        public object ReadValueAsObject()
        {
            if (!m_Enabled || m_ActiveControl == null) return null;
            return m_ValueIsVector ? m_Value : (object)m_Value.x;
        }
        public float GetControlMagnitude() => m_Enabled ? m_Actuation : 0f;

        public override string ToString()
        {
            string n = m_Name ?? "<Unnamed>";
            if (actionMap != null) n = actionMap.name + "/" + n;
            var b = bindings;
            if (b.Count == 0) return n;
            var sb = new System.Text.StringBuilder(n).Append('[');
            for (int i = 0; i < b.Count; i++) { if (i > 0) sb.Append(','); sb.Append(b[i].effectivePath); }
            return sb.Append(']').ToString();
        }

        internal static TValue Convert<TValue>(Vector2 v, bool isVector) where TValue : struct
        {
            if (typeof(TValue) == typeof(Vector2)) return Unsafe.As<Vector2, TValue>(ref v);
            if (typeof(TValue) == typeof(float)) { float f = isVector ? v.magnitude : v.x; return Unsafe.As<float, TValue>(ref f); }
            if (typeof(TValue) == typeof(bool)) { bool b = (isVector ? v.magnitude : v.x) >= InputSystem.settings.defaultButtonPressPoint; return Unsafe.As<bool, TValue>(ref b); }
            if (typeof(TValue) == typeof(double)) { double d = isVector ? v.magnitude : v.x; return Unsafe.As<double, TValue>(ref d); }
            if (typeof(TValue) == typeof(int)) { int i = (int)(isVector ? v.magnitude : v.x); return Unsafe.As<int, TValue>(ref i); }
            if (typeof(TValue) == typeof(Vector3)) { var v3 = new Vector3(v.x, v.y, 0); return Unsafe.As<Vector3, TValue>(ref v3); }
            Kettle.Log.NotYet("InputAction.ReadValue<" + typeof(TValue).Name + ">");
            return default;
        }

        // ---- bindings (setup)

        internal int AddBindingInternal(InputBinding binding)
        {
            if (string.IsNullOrEmpty(binding.action)) binding.action = m_Name;
            if (string.IsNullOrEmpty(binding.m_Id)) binding.m_Id = Guid.NewGuid().ToString();
            m_Bindings.Add(binding);
            BindingsChanged();
            return m_Bindings.Count - 1;
        }

        internal void BindingsChanged()
        {
            m_BindingsArray = null;
            m_BindingsVersion++;
            if (m_Enabled) { EnsureResolved(); InputSystem.RaiseActionChange(this, InputActionChange.BoundControlsChanged); }
        }

        /// <summary>Context of a started / performed / canceled callback.</summary>
        public struct CallbackContext
        {
            internal InputAction m_Action;
            internal InputControl m_Control;
            internal InputActionPhase m_Phase;
            internal double m_Time, m_StartTime;

            public InputAction action => m_Action;
            public InputControl control => m_Control;
            public InputActionPhase phase => m_Phase;
            public object interaction => null;
            public double time => m_Time;
            public double startTime => m_StartTime;
            public double duration => m_Time - m_StartTime;
            public bool started => m_Phase == InputActionPhase.Started;
            public bool performed => m_Phase == InputActionPhase.Performed;
            public bool canceled => m_Phase == InputActionPhase.Canceled;
            public Type valueType => m_Control?.valueType;
            public int valueSizeInBytes => m_Control?.valueSizeInBytes ?? 0;
            public TValue ReadValue<TValue>() where TValue : struct => m_Action != null ? m_Action.ReadValue<TValue>() : default;
            public object ReadValueAsObject() => m_Action?.ReadValueAsObject();
            public bool ReadValueAsButton() => m_Action != null && m_Action.m_Actuation >= InputSystem.settings.defaultButtonPressPoint;
            public override string ToString() => $"{{ action={m_Action} phase={m_Phase} time={m_Time} control={m_Control} }}";
        }
    }

    // ------------------------------------------------------------------ InputActionMap

    [Serializable]
    public sealed class InputActionMap : ICloneable, IInputActionCollection2, IDisposable
    {
        [SerializeField] internal string m_Name;
        [SerializeField] internal string m_Id;
        internal InputActionAsset m_Asset;
        internal readonly List<InputAction> m_Actions = new List<InputAction>();
        InputAction[] m_ActionsArray;
        internal bool m_Hidden;   // the map of a standalone action

        public InputActionMap() : this(null) { }
        public InputActionMap(string name)
        {
            m_Name = name;
            m_Id = Guid.NewGuid().ToString();
        }

        public string name => m_Name;
        public InputActionAsset asset => m_Asset;
        public Guid id => Guid.TryParse(m_Id, out var g) ? g : Guid.Empty;
        public ReadOnlyArray<InputAction> actions => new ReadOnlyArray<InputAction>(m_ActionsArray ??= m_Actions.ToArray());
        public bool enabled
        {
            get { foreach (var a in m_Actions) if (a.enabled) return true; return false; }
        }
        public InputBinding? bindingMask { get; set; }
        public ReadOnlyArray<InputDevice>? devices { get; set; }
        public ReadOnlyArray<InputControlScheme> controlSchemes => m_Asset != null ? m_Asset.controlSchemes : default;
        public event Action<InputAction.CallbackContext> actionTriggered;

        public ReadOnlyArray<InputBinding> bindings
        {
            get
            {
                var all = new List<InputBinding>();
                foreach (var a in m_Actions) all.AddRange(a.m_Bindings);
                return all.ToArray();
            }
        }
        IEnumerable<InputBinding> IInputActionCollection2.bindings => bindings;

        public InputAction this[string actionNameOrId]
        {
            get
            {
                var a = FindAction(actionNameOrId);
                if (a == null) throw new KeyNotFoundException($"Cannot find action '{actionNameOrId}' in '{this}'");
                return a;
            }
        }

        public InputAction FindAction(string actionNameOrId, bool throwIfNotFound = false)
        {
            if (string.IsNullOrEmpty(actionNameOrId)) { if (throwIfNotFound) throw new ArgumentNullException(nameof(actionNameOrId)); return null; }
            string id = actionNameOrId.Trim('{', '}');
            foreach (var a in m_Actions)
                if (string.Equals(a.m_Name, actionNameOrId, StringComparison.OrdinalIgnoreCase) || string.Equals(a.m_Id, id, StringComparison.OrdinalIgnoreCase))
                    return a;
            if (throwIfNotFound) throw new ArgumentException($"No action '{actionNameOrId}' in map '{m_Name}'", nameof(actionNameOrId));
            return null;
        }

        public InputAction FindAction(Guid id)
        {
            foreach (var a in m_Actions) if (a.id == id) return a;
            return null;
        }

        public int FindBinding(InputBinding mask, out InputAction action)
        {
            foreach (var a in m_Actions)
            {
                var b = a.m_Bindings;
                for (int i = 0; i < b.Count; i++) if (mask.Matches(b[i])) { action = a; return i; }
            }
            action = null;
            return -1;
        }

        public bool Contains(InputAction action) => action != null && action.m_ActionMap == this;

        public void Enable()
        {
            bool was = enabled;
            foreach (var a in m_Actions) a.EnableInternal(false);
            if (!was && m_Actions.Count > 0) InputSystem.RaiseActionChange(this, InputActionChange.ActionMapEnabled);
        }

        public void Disable()
        {
            bool was = enabled;
            foreach (var a in m_Actions) a.DisableInternal(false);
            if (was) InputSystem.RaiseActionChange(this, InputActionChange.ActionMapDisabled);
        }

        public void Dispose() => Disable();

        public InputActionMap Clone()
        {
            var clone = new InputActionMap(m_Name) { m_Id = m_Id };
            foreach (var a in m_Actions)
            {
                var c = a.Clone();
                c.m_Id = a.m_Id;
                clone.AddExisting(c);
            }
            return clone;
        }
        object ICloneable.Clone() => Clone();

        internal void AddExisting(InputAction action)
        {
            action.m_ActionMap = this;
            m_Actions.Add(action);
            m_ActionsArray = null;
        }

        internal void RaiseTriggered(in InputAction.CallbackContext ctx)
        {
            var h = actionTriggered;
            if (h == null) return;
            try { h(ctx); } catch (Exception e) { Kettle.Log.Exception(e, "InputActionMap.actionTriggered"); }
        }

        public IEnumerator<InputAction> GetEnumerator() => m_Actions.GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public string ToJson() => InputActionJson.MapsToJson(new[] { this });
        public static InputActionMap[] FromJson(string json) => InputActionJson.ParseMaps(json, null);

        public override string ToString() => m_Asset != null ? $"{m_Asset.name}:{m_Name}" : m_Name ?? "<Unnamed>";
    }

    // ------------------------------------------------------------------ InputBinding

    [Serializable]
    public struct InputBinding : IEquatable<InputBinding>
    {
        public const char Separator = ';';

        [Flags]
        public enum DisplayStringOptions { DontUseShortDisplayNames = 1 << 0, DontOmitDevice = 1 << 1, DontIncludeInteractions = 1 << 2, IgnoreBindingOverrides = 1 << 3 }

        [SerializeField] internal string m_Name;
        [SerializeField] internal string m_Id;
        [SerializeField] internal string m_Path;
        [SerializeField] internal string m_Interactions;
        [SerializeField] internal string m_Processors;
        [SerializeField] internal string m_Groups;
        [SerializeField] internal string m_Action;
        internal bool m_IsComposite, m_IsPartOfComposite;
        internal string m_OverridePath, m_OverrideInteractions, m_OverrideProcessors;

        public InputBinding(string path, string action = null, string groups = null, string processors = null, string interactions = null, string name = null)
        {
            m_Path = path; m_Action = action; m_Groups = groups; m_Processors = processors; m_Interactions = interactions; m_Name = name;
            m_Id = null; m_IsComposite = false; m_IsPartOfComposite = false;
            m_OverridePath = null; m_OverrideInteractions = null; m_OverrideProcessors = null;
        }

        public string name { get => m_Name; set => m_Name = value; }
        public Guid id
        {
            get => Guid.TryParse(m_Id, out var g) ? g : Guid.Empty;
            set => m_Id = value.ToString();
        }
        public string path { get => m_Path; set => m_Path = value; }
        public string overridePath { get => m_OverridePath; set => m_OverridePath = value; }
        public string interactions { get => m_Interactions; set => m_Interactions = value; }
        public string overrideInteractions { get => m_OverrideInteractions; set => m_OverrideInteractions = value; }
        public string processors { get => m_Processors; set => m_Processors = value; }
        public string overrideProcessors { get => m_OverrideProcessors; set => m_OverrideProcessors = value; }
        public string groups { get => m_Groups; set => m_Groups = value; }
        public string action { get => m_Action; set => m_Action = value; }
        public bool isComposite { get => m_IsComposite; set => m_IsComposite = value; }
        public bool isPartOfComposite { get => m_IsPartOfComposite; set => m_IsPartOfComposite = value; }
        public bool hasOverrides => m_OverridePath != null || m_OverrideInteractions != null || m_OverrideProcessors != null;
        public string effectivePath => m_OverridePath ?? m_Path;
        public string effectiveInteractions => m_OverrideInteractions ?? m_Interactions;
        public string effectiveProcessors => m_OverrideProcessors ?? m_Processors;

        public static InputBinding MaskByGroup(string group) => new InputBinding { m_Groups = group };
        public static InputBinding MaskByGroups(params string[] groups) => new InputBinding { m_Groups = string.Join(Separator.ToString(), groups) };

        /// <summary>Whether <paramref name="binding"/> matches this binding used as a mask (null fields match anything).</summary>
        public bool Matches(InputBinding binding)
        {
            if (m_Path != null && !string.Equals(m_Path, binding.effectivePath, StringComparison.OrdinalIgnoreCase) && !string.Equals(m_Path, binding.m_Path, StringComparison.OrdinalIgnoreCase)) return false;
            if (m_Action != null && !string.Equals(m_Action, binding.m_Action, StringComparison.OrdinalIgnoreCase)) return false;
            if (m_Name != null && !string.Equals(m_Name, binding.m_Name, StringComparison.OrdinalIgnoreCase)) return false;
            if (m_Id != null && !string.Equals(m_Id, binding.m_Id, StringComparison.OrdinalIgnoreCase)) return false;
            if (m_Groups != null)
            {
                if (binding.m_Groups == null) return false;
                bool any = false;
                foreach (var g in m_Groups.Split(Separator))
                    foreach (var h in binding.m_Groups.Split(Separator))
                        if (string.Equals(g, h, StringComparison.OrdinalIgnoreCase)) any = true;
                if (!any) return false;
            }
            return true;
        }

        public string ToDisplayString(DisplayStringOptions options = default, InputControl control = null)
            => ToDisplayString(out _, out _, options, control);

        public string ToDisplayString(out string deviceLayoutName, out string controlPath, DisplayStringOptions options = default, InputControl control = null)
        {
            string p = (options & DisplayStringOptions.IgnoreBindingOverrides) != 0 ? m_Path : effectivePath;
            deviceLayoutName = InputControlPath.TryGetDeviceLayout(p);
            controlPath = null;
            if (m_IsComposite) return m_Name ?? p;
            var o = InputControlPath.HumanReadableStringOptions.None;
            if ((options & DisplayStringOptions.DontOmitDevice) == 0) o |= InputControlPath.HumanReadableStringOptions.OmitDevice;
            if ((options & DisplayStringOptions.DontUseShortDisplayNames) == 0) o |= InputControlPath.HumanReadableStringOptions.UseShortNames;
            return InputControlPath.ToHumanReadableString(p, out deviceLayoutName, out controlPath, o, control);
        }

        public bool Equals(InputBinding other) =>
            string.Equals(effectivePath, other.effectivePath, StringComparison.OrdinalIgnoreCase)
            && string.Equals(effectiveInteractions, other.effectiveInteractions, StringComparison.OrdinalIgnoreCase)
            && string.Equals(effectiveProcessors, other.effectiveProcessors, StringComparison.OrdinalIgnoreCase)
            && string.Equals(m_Groups, other.m_Groups, StringComparison.OrdinalIgnoreCase)
            && string.Equals(m_Action, other.m_Action, StringComparison.OrdinalIgnoreCase);
        public override bool Equals(object obj) => obj is InputBinding b && Equals(b);
        public override int GetHashCode() => (effectivePath ?? "").ToLowerInvariant().GetHashCode();
        public static bool operator ==(InputBinding a, InputBinding b) => a.Equals(b);
        public static bool operator !=(InputBinding a, InputBinding b) => !a.Equals(b);

        public override string ToString()
        {
            var s = m_Action != null ? m_Action + ":" : "";
            s += effectivePath;
            if (!string.IsNullOrEmpty(m_Groups)) s += "[" + m_Groups + "]";
            return s;
        }
    }

    // ------------------------------------------------------------------ control schemes

    [Serializable]
    public struct InputControlScheme : IEquatable<InputControlScheme>
    {
        internal string m_Name, m_BindingGroup;
        internal DeviceRequirement[] m_DeviceRequirements;

        public InputControlScheme(string name, IEnumerable<DeviceRequirement> devices = null, string bindingGroup = null)
        {
            m_Name = name; m_BindingGroup = bindingGroup ?? name;
            m_DeviceRequirements = devices != null ? new List<DeviceRequirement>(devices).ToArray() : Array.Empty<DeviceRequirement>();
        }

        public string name => m_Name;
        public string bindingGroup { get => m_BindingGroup; set => m_BindingGroup = value; }
        public ReadOnlyArray<DeviceRequirement> deviceRequirements => new ReadOnlyArray<DeviceRequirement>(m_DeviceRequirements ?? Array.Empty<DeviceRequirement>());

        public bool SupportsDevice(InputDevice device)
        {
            if (m_DeviceRequirements == null) return false;
            foreach (var r in m_DeviceRequirements)
                if (InputControlPath.TryFindControl(device, r.controlPath) != null) return true;
            return false;
        }

        public bool Equals(InputControlScheme other) => string.Equals(m_Name, other.m_Name, StringComparison.OrdinalIgnoreCase);
        public override bool Equals(object obj) => obj is InputControlScheme s && Equals(s);
        public override int GetHashCode() => (m_Name ?? "").ToLowerInvariant().GetHashCode();
        public static bool operator ==(InputControlScheme a, InputControlScheme b) => a.Equals(b);
        public static bool operator !=(InputControlScheme a, InputControlScheme b) => !a.Equals(b);
        public override string ToString() => m_Name;

        [Serializable]
        public struct DeviceRequirement : IEquatable<DeviceRequirement>
        {
            internal string m_ControlPath;
            internal bool m_Optional, m_OrWithPrevious;
            public string controlPath { get => m_ControlPath; set => m_ControlPath = value; }
            public bool isOptional { get => m_Optional; set => m_Optional = value; }
            public bool isOR { get => m_OrWithPrevious; set => m_OrWithPrevious = value; }
            public bool isAND { get => !m_OrWithPrevious; set => m_OrWithPrevious = !value; }
            public bool Equals(DeviceRequirement other) => string.Equals(m_ControlPath, other.m_ControlPath, StringComparison.OrdinalIgnoreCase);
            public override bool Equals(object obj) => obj is DeviceRequirement r && Equals(r);
            public override int GetHashCode() => (m_ControlPath ?? "").GetHashCode();
            public override string ToString() => m_ControlPath;
        }
    }
}
