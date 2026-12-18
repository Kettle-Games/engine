using System;
using System.Collections.Generic;
using Kettle.Input;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.InputSystem.Utilities;

namespace UnityEngine.InputSystem
{
    public partial class InputSettings : ScriptableObject
    {
        public enum UpdateMode { ProcessEventsInDynamicUpdate = 1, ProcessEventsInFixedUpdate = 2, ProcessEventsManually = 3 }
        public enum BackgroundBehavior { ResetAndDisableNonBackgroundDevices = 0, ResetAndDisableAllDevices = 1, IgnoreFocus = 2 }
        public enum EditorInputBehaviorInPlayMode { PointersAndKeyboardsRespectGameViewFocus, AllDeviceInputAlwaysGoesToGameView, AllDevicesRespectGameViewFocus }
        public enum ScrollDeltaBehavior { UniformAcrossAllPlatforms = 0, KeepPlatformSpecificInputRange = 1 }

        public UpdateMode updateMode { get; set; } = UpdateMode.ProcessEventsInDynamicUpdate;
        public BackgroundBehavior backgroundBehavior { get; set; } = BackgroundBehavior.ResetAndDisableNonBackgroundDevices;
        public ScrollDeltaBehavior scrollDeltaBehavior { get; set; } = ScrollDeltaBehavior.UniformAcrossAllPlatforms;
        public float defaultButtonPressPoint { get; set; } = 0.5f;
        public float buttonReleaseThreshold { get; set; } = 0.75f;
        public float defaultDeadzoneMin { get; set; } = 0.125f;
        public float defaultDeadzoneMax { get; set; } = 0.925f;
        public float defaultTapTime { get; set; } = 0.2f;
        public float defaultSlowTapTime { get; set; } = 0.5f;
        public float defaultHoldTime { get; set; } = 0.4f;
        public float tapRadius { get; set; } = 5f;
        public float multiTapDelayTime { get; set; } = 0.75f;
        public bool compensateForScreenOrientation { get; set; } = true;
        public bool filterNoiseOnCurrent { get; set; }
        public int maxEventBytesPerUpdate { get; set; } = 5 * 1024 * 1024;
        public int maxQueuedEventsPerUpdate { get; set; } = 1000;
        public ReadOnlyArray<string> supportedDevices => Array.Empty<string>();
    }

    /// <summary>The input system's entry points. Kettle runs one update per frame: the host calls
    /// <see cref="KettleUpdate"/> right after pumping SDL events (InputHub), before any script runs.</summary>
    public static partial class InputSystem
    {
        public static string version => "1.19.0";
        static InputSettings s_Settings;
        public static InputSettings settings
        {
            get => s_Settings ??= new InputSettings();
            set => s_Settings = value ?? new InputSettings();
        }

        internal static readonly List<InputDevice> s_Devices = new List<InputDevice>();
        static InputDevice[] s_DeviceArray = Array.Empty<InputDevice>();
        /// <summary>Bumped when devices are added or removed (actions re-resolve their bindings).</summary>
        internal static int s_DeviceVersion = 1;
        internal static int s_UpdateCount;
        internal static double s_UpdateTime;
        static bool s_Initialized;
        static int s_HubDeviceVersion = -1;
        static readonly List<Gamepad> s_PadScratch = new List<Gamepad>();

        public static ReadOnlyArray<InputDevice> devices { get { Init(); return new ReadOnlyArray<InputDevice>(s_DeviceArray); } }
        public static ReadOnlyArray<InputDevice> disconnectedDevices => new ReadOnlyArray<InputDevice>(Array.Empty<InputDevice>());

        public static event Action<InputDevice, InputDeviceChange> onDeviceChange;
        public static event Action<object, InputActionChange> onActionChange;
        /// <summary>Kettle: raised once per frame for each device whose state changed, with a whole-state event.</summary>
        public static event Action<InputEventPtr, InputDevice> onEvent;
        public static event Action onBeforeUpdate;
        public static event Action onAfterUpdate;
        public static event Action onSettingsChange;
        public static event Action<string, InputControlLayoutChange> onLayoutChange;

        public static float pollingFrequency { get; set; } = 60;
        public static bool runInBackground { get; set; } = true;

        /// <summary>Kettle updates once per frame in KettleUpdate; a manual Update does nothing more.</summary>
        public static void Update() { }

        // ---------------------------------------------------------------- the frame

        /// <summary>Once per frame, after InputHub has the frame's events and before scripts: syncs devices with
        /// InputHub, samples every control, raises onEvent / text input, and evaluates the enabled actions
        /// (firing started / performed / canceled). Allocation-free unless devices change.</summary>
        public static void KettleUpdate()
        {
            Init();
            s_UpdateCount++;
            s_UpdateTime = Time.realtimeSinceStartupAsDouble;
            SyncGamepads();
            onBeforeUpdate?.Invoke();

            var devs = s_DeviceArray;
            for (int i = 0; i < devs.Length; i++)
            {
                var d = devs[i];
                if (!d.m_Enabled) continue;
                if (d.SampleAll())
                {
                    d.m_LastUpdateTime = s_UpdateTime;
                    d.m_LastUpdateFrame = s_UpdateCount;
                }
            }

            // Gamepad.current / Pointer.current follow use.
            for (int i = 0; i < devs.Length; i++)
                if (devs[i] is Gamepad g && g.m_ChangedThisFrame && Gamepad.current != g && Used(g)) g.MakeCurrent();

            if (onEvent != null)
                for (int i = 0; i < devs.Length; i++)
                {
                    var d = devs[i];
                    if (!d.m_ChangedThisFrame) continue;
                    try { onEvent(new InputEventPtr(d, s_UpdateTime), d); }
                    catch (Exception e) { Kettle.Log.Exception(e, "InputSystem.onEvent"); }
                }

            var kb = Keyboard.current;
            if (kb != null)
                if (!InputHub.GameKeyboardBlocked) for (int i = 0; i < InputHub.TextLength; i++) kb.RaiseText(InputHub.Text[i]);

            InputActionState.UpdateAll();
            onAfterUpdate?.Invoke();
        }

        static bool Used(Gamepad g)
        {
            var leaves = g.m_Leaves;
            for (int i = 0; i < leaves.Length; i++)
                if (leaves[i].Changed && leaves[i].EvaluateMagnitude() > 0.4f) return true;
            return false;
        }

        /// <summary>Creates the keyboard, mouse and connected pads on first use (any time before the first KettleUpdate too).</summary>
        internal static void EnsureInitialized() { if (!s_Initialized) Init(); }

        static void Init()
        {
            if (s_Initialized) return;
            s_Initialized = true;
            AddDeviceInternal(new Keyboard());
            AddDeviceInternal(new Mouse());
            SyncGamepads();
        }

        static void SyncGamepads()
        {
            if (s_HubDeviceVersion == InputHub.DeviceVersion) return;
            s_HubDeviceVersion = InputHub.DeviceVersion;
            // removed
            s_PadScratch.Clear();
            foreach (var d in s_Devices) if (d is Gamepad g && !InputHub.Gamepads.Contains(g.m_State)) s_PadScratch.Add(g);
            foreach (var g in s_PadScratch) RemoveDeviceInternal(g);
            // added
            foreach (var state in InputHub.Gamepads)
            {
                bool known = false;
                foreach (var d in s_Devices) if (d is Gamepad g && g.m_State == state) { known = true; break; }
                if (!known) AddDeviceInternal(new Gamepad(state));
            }
        }

        static void AddDeviceInternal(InputDevice device)
        {
            // Unity names a second device of a layout "<layout>1", a third "<layout>2"...
            string baseName = device.m_Name;
            int n = 0;
            while (s_Devices.Exists(d => string.Equals(d.m_Name, n == 0 ? baseName : baseName + n, StringComparison.OrdinalIgnoreCase))) n++;
            if (n > 0) InputDevice.Rename(device, baseName + n);
            s_Devices.Add(device);
            s_DeviceArray = s_Devices.ToArray();
            device.m_Added = true;
            s_DeviceVersion++;
            device.CallOnAdded();
            device.MakeCurrent();
            Kettle.Log.Info($"input: device added {device.path} ({device.displayName})");
            RaiseDeviceChange(device, InputDeviceChange.Added);
            InputActionState.DevicesChanged();
        }

        static void RemoveDeviceInternal(InputDevice device)
        {
            if (!s_Devices.Remove(device)) return;
            s_DeviceArray = s_Devices.ToArray();
            device.m_Added = false;
            s_DeviceVersion++;
            device.CallOnRemoved();
            Kettle.Log.Info($"input: device removed {device.path}");
            RaiseDeviceChange(device, InputDeviceChange.Removed);
            InputActionState.DevicesChanged();
        }

        static void RaiseDeviceChange(InputDevice device, InputDeviceChange change)
        {
            var h = onDeviceChange;
            if (h == null) return;
            try { h(device, change); } catch (Exception e) { Kettle.Log.Exception(e, "InputSystem.onDeviceChange"); }
        }

        internal static void RaiseActionChange(object obj, InputActionChange change)
        {
            var h = onActionChange;
            if (h == null) return;
            try { h(obj, change); } catch (Exception e) { Kettle.Log.Exception(e, "InputSystem.onActionChange"); }
        }

        // ---------------------------------------------------------------- devices

        public static InputDevice GetDevice(string nameOrLayout)
        {
            Init();
            foreach (var d in s_Devices) if (string.Equals(d.name, nameOrLayout, StringComparison.OrdinalIgnoreCase)) return d;
            foreach (var d in s_Devices) if (IsLayoutOrBasedOn(d.layout, nameOrLayout)) return d;
            return null;
        }

        public static TDevice GetDevice<TDevice>() where TDevice : InputDevice
        {
            Init();
            TDevice best = null;
            foreach (var d in s_Devices) if (d is TDevice t && (best == null || t.m_LastUpdateTime > best.m_LastUpdateTime)) best = t;
            return best;
        }

        public static InputDevice GetDeviceById(int deviceId)
        {
            Init();
            foreach (var d in s_Devices) if (d.deviceId == deviceId) return d;
            return null;
        }

        public static void EnableDevice(InputDevice device) { if (device != null) device.m_Enabled = true; }
        public static void DisableDevice(InputDevice device, bool keepSendingEvents = false) { if (device != null) device.m_Enabled = false; }
        public static void ResetDevice(InputDevice device, bool alsoResetDontResetControls = false) { }
        public static void ResetHaptics() { foreach (var g in Gamepad.all) g.ResetHaptics(); }
        public static void PauseHaptics() { foreach (var g in Gamepad.all) g.PauseHaptics(); }
        public static void ResumeHaptics() { }

        public static TDevice AddDevice<TDevice>(string name = null) where TDevice : InputDevice
        {
            Kettle.Log.NotYet("InputSystem.AddDevice (devices come from SDL / InputHub)");
            return null;
        }
        public static void RemoveDevice(InputDevice device) => Kettle.Log.NotYet("InputSystem.RemoveDevice");
        public static void QueueStateEvent<TState>(InputDevice device, TState state, double time = -1) where TState : struct => Kettle.Log.NotYet("InputSystem.QueueStateEvent (use Kettle.Input.InputHub.Inject*)");

        // ---------------------------------------------------------------- layouts

        static readonly Dictionary<string, string> s_BaseLayouts = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["Mouse"] = "Pointer", ["Pen"] = "Pointer", ["Touchscreen"] = "Pointer",
            ["XInputControllerWindows"] = "XInputController", ["XInputController"] = "Gamepad",
            ["DualShock4GamepadHID"] = "DualShockGamepad", ["DualSenseGamepadHID"] = "DualShockGamepad", ["DualShockGamepad"] = "Gamepad",
            ["SwitchProControllerHID"] = "Gamepad", ["NPad"] = "Gamepad",
            ["Key"] = "Button", ["AnyKey"] = "Button", ["Button"] = "Axis",
            ["Stick"] = "Vector2", ["Dpad"] = "Vector2", ["Delta"] = "Vector2",
            ["XRController"] = "TrackedDevice", ["XRHMD"] = "TrackedDevice",
        };

        public static bool IsFirstLayoutBasedOnSecond(string firstLayoutName, string secondLayoutName)
        {
            if (string.IsNullOrEmpty(firstLayoutName) || string.IsNullOrEmpty(secondLayoutName)) return false;
            string l = firstLayoutName;
            for (int guard = 0; guard < 16 && s_BaseLayouts.TryGetValue(l, out var b); guard++)
            {
                if (string.Equals(b, secondLayoutName, StringComparison.OrdinalIgnoreCase)) return true;
                l = b;
            }
            return false;
        }

        internal static bool IsLayoutOrBasedOn(string layout, string wanted)
            => string.Equals(layout, wanted, StringComparison.OrdinalIgnoreCase) || IsFirstLayoutBasedOnSecond(layout, wanted);

        public static string TryFindMatchingLayout(Layouts.InputDeviceDescription description) => null;
        public static IEnumerable<string> ListLayouts() => s_BaseLayouts.Keys;
        public static void RegisterLayout<T>(string name = null, Layouts.InputDeviceMatcher? matches = null) where T : InputControl { }
        public static void RegisterProcessor<T>(string name = null) { }
        public static void RegisterInteraction<T>(string name = null) { }
        public static void RegisterBindingComposite<T>(string name = null) { }

        // ---------------------------------------------------------------- actions

        public static List<InputAction> ListEnabledActions()
        {
            var list = new List<InputAction>();
            ListEnabledActions(list);
            return list;
        }

        /// <summary>Appends every enabled action to the list; returns how many were added. Allocation-free.</summary>
        public static int ListEnabledActions(List<InputAction> actions)
        {
            if (actions == null) throw new ArgumentNullException(nameof(actions));
            var enabled = InputActionState.s_Enabled;
            for (int i = 0; i < enabled.Count; i++) actions.Add(enabled[i]);
            return enabled.Count;
        }

        public static InputActionAsset actions { get; set; }
        public static event Action onActionsChange;
    }

    public enum InputControlLayoutChange { Added, Removed, Replaced }
}

namespace UnityEngine.InputSystem.Layouts
{
    public struct InputDeviceMatcher
    {
        public InputDeviceMatcher WithInterface(string pattern, bool supportRegex = true) => this;
        public InputDeviceMatcher WithProduct(string pattern, bool supportRegex = true) => this;
        public InputDeviceMatcher WithManufacturer(string pattern, bool supportRegex = true) => this;
        public InputDeviceMatcher WithCapability<TValue>(string path, TValue value) => this;
    }
}
