// Unity.Profiling: markers are cheap no-ops (Kettle has no profiler capture yet); recorders exist so
// HitchRecorder compiles and runs, but no built-in counters are published, so it finds nothing to record.
using System;
using System.Collections.Generic;
using Unity.Profiling.LowLevel;
using Unity.Profiling.LowLevel.Unsafe;

namespace Unity.Profiling
{
    public readonly struct ProfilerCategory
    {
        readonly ushort id;
        readonly string name;
        public ProfilerCategory(string categoryName) { name = categoryName; id = 0; }
        ProfilerCategory(ushort id, string name) { this.id = id; this.name = name; }
        public string Name => name ?? "";
        public static implicit operator ushort(ProfilerCategory c) => c.id;
        public override string ToString() => Name;

        public static ProfilerCategory Render => new ProfilerCategory(0, "Render");
        public static ProfilerCategory Scripts => new ProfilerCategory(1, "Scripts");
        public static ProfilerCategory Gui => new ProfilerCategory(4, "GUI");
        public static ProfilerCategory Physics => new ProfilerCategory(5, "Physics");
        public static ProfilerCategory Animation => new ProfilerCategory(6, "Animation");
        public static ProfilerCategory Ai => new ProfilerCategory(7, "AI");
        public static ProfilerCategory Audio => new ProfilerCategory(8, "Audio");
        public static ProfilerCategory Video => new ProfilerCategory(11, "Video");
        public static ProfilerCategory Particles => new ProfilerCategory(12, "Particles");
        public static ProfilerCategory Lighting => new ProfilerCategory(13, "Lighting");
        public static ProfilerCategory Network => new ProfilerCategory(14, "Network");
        public static ProfilerCategory Loading => new ProfilerCategory(15, "Loading");
        public static ProfilerCategory Vr => new ProfilerCategory(22, "VR");
        public static ProfilerCategory Input => new ProfilerCategory(30, "Input");
        public static ProfilerCategory Memory => new ProfilerCategory(23, "Memory");
        public static ProfilerCategory Internal => new ProfilerCategory(24, "Internal");
        public static ProfilerCategory FileIO => new ProfilerCategory(25, "FileIO");
    }

    /// <summary>Named CPU marker. Begin/End/Auto cost nothing (no capture backend yet).</summary>
    public readonly struct ProfilerMarker
    {
        readonly string name;
        public ProfilerMarker(string name) { this.name = name; }
        public ProfilerMarker(ProfilerCategory category, string name) { this.name = name; }
        public ProfilerMarker(string name, MarkerFlags flags) { this.name = name; }
        public ProfilerMarker(ProfilerCategory category, string name, MarkerFlags flags) { this.name = name; }
        public IntPtr Handle => IntPtr.Zero;
        public void Begin() { }
        public void Begin(UnityEngine.Object contextUnityObject) { }
        public void End() { }
        public AutoScope Auto() => default;

        public readonly struct AutoScope : IDisposable { public void Dispose() { } }
    }

    public readonly struct ProfilerMarker<TP1> where TP1 : unmanaged
    {
        public ProfilerMarker(string name, string param1Name) { }
        public ProfilerMarker(ProfilerCategory category, string name, string param1Name) { }
        public void Begin(TP1 p1) { }
        public void End() { }
        public ProfilerMarker.AutoScope Auto(TP1 p1) => default;
    }

    [Flags]
    public enum ProfilerRecorderOptions { None = 0, StartImmediately = 1, KeepAliveDuringDomainReload = 2, CollectOnlyOnCurrentThread = 4, WrapAroundWhenCapacityReached = 8, SumAllSamplesInFrame = 16, GpuRecorder = 64, Default = 24 }

    public struct ProfilerRecorderSample
    {
        public long Value { get; internal set; }
        public long Count { get; internal set; }
    }

    /// <summary>Reads a profiler counter. Kettle publishes no counters yet, so values stay 0 (valid = false).</summary>
    public struct ProfilerRecorder : IDisposable
    {
        bool running;
        public ProfilerRecorder(ProfilerRecorderHandle statHandle, int capacity = 1, ProfilerRecorderOptions options = ProfilerRecorderOptions.Default) { running = (options & ProfilerRecorderOptions.StartImmediately) != 0; }
        public ProfilerRecorder(ProfilerCategory category, string statName, int capacity = 1, ProfilerRecorderOptions options = ProfilerRecorderOptions.Default) { running = (options & ProfilerRecorderOptions.StartImmediately) != 0; }
        public ProfilerRecorder(string categoryName, string statName, int capacity = 1, ProfilerRecorderOptions options = ProfilerRecorderOptions.Default) { running = (options & ProfilerRecorderOptions.StartImmediately) != 0; }
        public static ProfilerRecorder StartNew(ProfilerCategory category, string statName, int capacity = 1, ProfilerRecorderOptions options = ProfilerRecorderOptions.Default)
            => new ProfilerRecorder(category, statName, capacity, options | ProfilerRecorderOptions.StartImmediately);
        public static ProfilerRecorder StartNew(ProfilerRecorderHandle handle, int capacity = 1, ProfilerRecorderOptions options = ProfilerRecorderOptions.Default)
            => new ProfilerRecorder(handle, capacity, options | ProfilerRecorderOptions.StartImmediately);

        public bool Valid => false;
        public bool IsRunning => running;
        public ProfilerMarkerDataType DataType => ProfilerMarkerDataType.Int64;
        public ProfilerMarkerDataUnit UnitType => ProfilerMarkerDataUnit.Undefined;
        public long CurrentValue => 0;
        public double CurrentValueAsDouble => 0;
        public long LastValue => 0;
        public double LastValueAsDouble => 0;
        public int Capacity => 1;
        public int Count => 0;
        public bool WrappedAround => false;
        public void Start() { running = true; }
        public void Stop() { running = false; }
        public void Reset() { }
        public ProfilerRecorderSample GetSample(int index) => default;
        public void CopyTo(List<ProfilerRecorderSample> outSamples, bool reset = false) { outSamples.Clear(); }
        public void Dispose() { running = false; }
    }
}

namespace Unity.Profiling.LowLevel
{
    [Flags]
    public enum MarkerFlags : ushort { Default = 0, Script = 2, ScriptInvoke = 32, ScriptDeepProfiler = 64, AvailabilityEditor = 4, Warning = 16, Counter = 128, SampleGPU = 256 }
    public enum ProfilerMarkerDataType : byte { InstanceId = 1, Int32 = 2, UInt32 = 3, Int64 = 4, UInt64 = 5, Float = 6, Double = 7, String16 = 9, Blob8 = 11, GfxResourceId = 12 }
    public enum ProfilerMarkerDataUnit : byte { Undefined = 0, TimeNanoseconds = 1, Bytes = 2, Count = 3, Percent = 4, FrequencyHz = 5 }
}

namespace Unity.Profiling.LowLevel.Unsafe
{
    public readonly struct ProfilerRecorderHandle
    {
        readonly ulong handle;
        public bool Valid => handle != 0;
        /// <summary>All markers and counters the profiler knows: none in Kettle yet.</summary>
        public static void GetAvailable(List<ProfilerRecorderHandle> outRecorderHandleList) { outRecorderHandleList?.Clear(); }
        public static ProfilerRecorderDescription GetDescription(ProfilerRecorderHandle handle) => default;
        public static ProfilerRecorderHandle Get(ProfilerCategory category, string statName) => default;
    }

    public readonly struct ProfilerRecorderDescription
    {
        public ProfilerCategory Category => default;
        public MarkerFlags Flags => MarkerFlags.Default;
        public ProfilerMarkerDataType DataType => ProfilerMarkerDataType.Int64;
        public ProfilerMarkerDataUnit UnitType => ProfilerMarkerDataUnit.Undefined;
        public int NameUtf8Len => 0;
        public string Name => "";
    }
}
