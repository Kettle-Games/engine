using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using SDL;
using static SDL.SDL3;

namespace Kettle.Audio;

/// <summary>Live playback: an SDL audio stream on the default device whose callback (SDL's own audio thread) pulls
/// blocks from the mixer. No managed delegate crosses into native code: the callback is an
/// <see cref="UnmanagedCallersOnlyAttribute"/> function and finds this object through a GCHandle. Nothing allocates
/// on the audio thread.</summary>
internal sealed unsafe class SdlOutput : IDisposable
{
    SDL_AudioStream* stream;
    GCHandle self;
    readonly Mixer mixer;
    readonly Runtime runtime;
    readonly float[] outBuf = GC.AllocateArray<float>(Mixer.MaxBlock * Mixer.Channels, pinned: true);
    bool faulted;
    public string Driver { get; private set; }
    public string Device { get; private set; }

    SdlOutput(Mixer mixer, Runtime runtime) { this.mixer = mixer; this.runtime = runtime; }

    /// <summary>Opens the default playback device, or returns null (with a warning) when there is none.</summary>
    public static SdlOutput Open(Mixer mixer, Runtime runtime, string driver)
    {
        var o = new SdlOutput(mixer, runtime);
        try
        {
            if (driver != null) SDL_SetHint(SDL_HINT_AUDIO_DRIVER, driver);
            bool up = SDL_InitSubSystem(SDL_InitFlags.SDL_INIT_AUDIO);
            if (driver != null) SDL_ResetHint(SDL_HINT_AUDIO_DRIVER);
            if (!up) { Log.Warn($"audio: no audio driver ({SDL_GetError()}); running silent"); return null; }
            o.self = GCHandle.Alloc(o);
            var spec = new SDL_AudioSpec { format = SDL_AudioFormat.SDL_AUDIO_F32LE, channels = Mixer.Channels, freq = mixer.SampleRate };
            o.stream = SDL_OpenAudioDeviceStream(SDL_AUDIO_DEVICE_DEFAULT_PLAYBACK, &spec, &Feed, GCHandle.ToIntPtr(o.self));
            if (o.stream == null)
            {
                Log.Warn($"audio: no playback device ({SDL_GetError()}); running silent");
                o.self.Free();
                SDL_QuitSubSystem(SDL_InitFlags.SDL_INIT_AUDIO);
                return null;
            }
            Alive.Made();
            o.Driver = SDL_GetCurrentAudioDriver();
            o.Device = SDL_GetAudioDeviceName(SDL_GetAudioStreamDevice(o.stream));
            SDL_ResumeAudioStreamDevice(o.stream);
            Log.Info($"audio: {o.Device} ({o.Driver}), {mixer.SampleRate} Hz");
            return o;
        }
        catch (Exception e) when (e is DllNotFoundException or EntryPointNotFoundException or BadImageFormatException)
        {
            Log.Warn($"audio: SDL unavailable ({e.Message}); running silent");
            return null;
        }
    }

    [UnmanagedCallersOnly(CallConvs = new[] { typeof(CallConvCdecl) })]
    static void Feed(IntPtr user, SDL_AudioStream* stream, int additional, int total)
    {
        if (GCHandle.FromIntPtr(user).Target is SdlOutput o) o.Fill(stream, additional);
    }

    void Fill(SDL_AudioStream* s, int bytes)
    {
        const int frameBytes = Mixer.Channels * sizeof(float);
        var o = outBuf;
        try
        {
            int frames = (bytes + frameBytes - 1) / frameBytes;
            while (frames > 0)
            {
                int n = Math.Min(frames, Mixer.MaxBlock);
                if (runtime != null && runtime.Paused && runtime.Playing) Array.Clear(o, 0, n * 2);   // paused game: silence, voices hold
                else
                {
                    var mx = mixer.Render(n);
                    for (int i = 0, end = n * 2; i < end; i++) { float x = mx[i]; o[i] = x > 1f ? 1f : x < -1f ? -1f : x; }
                }
                fixed (float* p = o) SDL_PutAudioStreamData(s, (IntPtr)p, n * frameBytes);
                frames -= n;
            }
        }
        catch (Exception e)
        {
            // never let an exception unwind into SDL; report once
            if (!faulted) { faulted = true; Log.Error($"audio thread: {e.GetType().Name}: {e.Message}"); }
        }
    }

    static readonly Kettle.Platform.Leaks.Kind Alive = Kettle.Platform.Leaks.Of("audio output");

    public void Dispose()
    {
        if (stream != null)
        {
            SDL_DestroyAudioStream(stream);   // stops the callback before returning
            stream = null;
            SDL_QuitSubSystem(SDL_InitFlags.SDL_INIT_AUDIO);
            Alive.Freed();
        }
        if (self.IsAllocated) self.Free();
    }
}
