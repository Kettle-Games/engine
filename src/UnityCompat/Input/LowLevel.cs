using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine.InputSystem.Controls;
using UnityEngine.InputSystem.LowLevel;
using UnityEngine.InputSystem.Utilities;

namespace UnityEngine.InputSystem.LowLevel
{
    public interface IInputEventTypeInfo { FourCC typeStatic { get; } }
    public interface IInputStateTypeInfo { FourCC format { get; } }

    public struct StateEvent : IInputEventTypeInfo
    {
        public const int Type = 0x53544154; // 'STAT'
        public FourCC typeStatic => Type;
    }

    public struct DeltaStateEvent : IInputEventTypeInfo
    {
        public const int Type = 0x444C5441; // 'DLTA'
        public FourCC typeStatic => Type;
    }

    public struct TextEvent : IInputEventTypeInfo
    {
        public const int Type = 0x54455854; // 'TEXT'
        public FourCC typeStatic => Type;
    }

    public struct DeviceRemoveEvent : IInputEventTypeInfo
    {
        public const int Type = 0x4452454D; // 'DREM'
        public FourCC typeStatic => Type;
    }

    /// <summary>Kettle: an event is "this device's state this frame" (one whole-state event per changed device per
    /// frame, raised from InputSystem.KettleUpdate). Its controls compare this frame's values with the last frame's.</summary>
    public readonly struct InputEventPtr : IEquatable<InputEventPtr>
    {
        internal readonly InputDevice m_Device;
        readonly double m_Time;
        readonly int m_Frame;

        internal InputEventPtr(InputDevice device, double time)
        {
            m_Device = device; m_Time = time; m_Frame = InputSystem.s_UpdateCount;
        }

        public bool valid => m_Device != null;
        public FourCC type => StateEvent.Type;
        public int deviceId => m_Device?.deviceId ?? InputDevice.InvalidDeviceId;
        public double time => m_Time;
        public uint sizeInBytes => 0;
        public int id => m_Frame;
        public bool handled { get => false; set { } }
        /// <summary>The event's frame is the current one (its controls' previous values are the last frame's).</summary>
        internal bool current => m_Frame == InputSystem.s_UpdateCount;

        public bool IsA<TOtherEvent>() where TOtherEvent : struct, IInputEventTypeInfo
            => m_Device != null && default(TOtherEvent).typeStatic == StateEvent.Type;

        public bool Equals(InputEventPtr other) => m_Device == other.m_Device && m_Frame == other.m_Frame;
        public override bool Equals(object obj) => obj is InputEventPtr p && Equals(p);
        public override int GetHashCode() => (m_Device?.deviceId ?? 0) * 397 ^ m_Frame;
        public static bool operator ==(InputEventPtr a, InputEventPtr b) => a.Equals(b);
        public static bool operator !=(InputEventPtr a, InputEventPtr b) => !a.Equals(b);
        public override string ToString() => valid ? $"STAT event for {m_Device} at {m_Time:F3}" : "null";
    }

    public enum InputUpdateType { None = 0, Dynamic = 1, Fixed = 2, BeforeRender = 4, Editor = 8, Manual = 16, Default = Dynamic | Fixed | Editor }
}

namespace UnityEngine.InputSystem
{
    public static class InputControlExtensions
    {
        public static bool IsPressed(this InputControl control, float buttonPressPoint = 0)
        {
            if (control == null) return false;
            if (control is ButtonControl b && buttonPressPoint <= 0) return b.isPressed;
            float pp = buttonPressPoint > 0 ? buttonPressPoint : InputSystem.settings.defaultButtonPressPoint;
            return control.EvaluateMagnitude() >= pp;
        }

        public static bool IsActuated(this InputControl control, float threshold = 0) => control != null && control.IsActuated(threshold);

        /// <summary>Whether the device of this event had a button go down this frame.</summary>
        public static bool HasButtonPress(this InputEventPtr eventPtr, float magnitude = -1, bool buttonControlsOnly = true)
        {
            var device = eventPtr.m_Device;
            if (device == null || !eventPtr.current) return false;
            float pp = magnitude > 0 ? magnitude : InputSystem.settings.defaultButtonPressPoint;
            var leaves = device.m_Leaves;
            for (int i = 0; i < leaves.Length; i++)
            {
                var c = leaves[i];
                if (c is ButtonControl b)
                {
                    if (b.m_Synthetic) continue;
                    if (b.m_Previous < pp && b.m_Current >= pp) return true;
                }
                else if (!buttonControlsOnly && c.Changed && c.EvaluateMagnitude() >= pp) return true;
            }
            return false;
        }

        /// <summary>The device's leaf controls whose value changed this frame (and whose actuation reaches
        /// <paramref name="magnitudeThreshold"/> when it's above 0). foreach over it doesn't allocate.</summary>
        public static InputEventControlCollection EnumerateChangedControls(this InputEventPtr eventPtr, InputDevice device = null, float magnitudeThreshold = 0)
            => new InputEventControlCollection(eventPtr.current ? device ?? eventPtr.m_Device : null, magnitudeThreshold);

        public static InputEventControlCollection EnumerateControls(this InputEventPtr eventPtr, Enumerate flags, InputDevice device = null, float magnitudeThreshold = 0)
            => new InputEventControlCollection(eventPtr.current ? device ?? eventPtr.m_Device : null, magnitudeThreshold);

        [Flags]
        public enum Enumerate { IgnoreControlsInDefaultState = 1, IgnoreControlsInCurrentState = 2, IncludeSyntheticControls = 4, IncludeNoisyControls = 8, IncludeNonLeafControls = 16 }

        public struct InputEventControlCollection : IEnumerable<InputControl>
        {
            readonly InputDevice device;
            readonly float threshold;
            internal InputEventControlCollection(InputDevice device, float threshold) { this.device = device; this.threshold = threshold; }
            public InputEventControlEnumerator GetEnumerator() => new InputEventControlEnumerator(device, threshold);
            IEnumerator<InputControl> IEnumerable<InputControl>.GetEnumerator() => GetEnumerator();
            IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
        }

        public struct InputEventControlEnumerator : IEnumerator<InputControl>
        {
            readonly InputControl[] leaves;
            readonly float threshold;
            int index;

            internal InputEventControlEnumerator(InputDevice device, float threshold)
            {
                leaves = device != null ? device.m_Leaves : Array.Empty<InputControl>();
                this.threshold = threshold;
                index = -1;
            }

            public bool MoveNext()
            {
                while (++index < leaves.Length)
                {
                    var c = leaves[index];
                    if (c.m_Synthetic || !c.Changed) continue;
                    if (threshold > 0 && c.EvaluateMagnitude() < threshold) continue;
                    return true;
                }
                return false;
            }

            public InputControl Current => leaves[index];
            object IEnumerator.Current => Current;
            public void Reset() => index = -1;
            public void Dispose() { }
        }
    }
}
