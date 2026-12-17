using System;
using System.Collections.Generic;
using System.Threading;
using SDL;
using static SDL.SDL3;

namespace Kettle.Audio
{
    /// <summary>SDL3 playback: an audio stream bound to the default device, fed by a dedicated mixer thread that keeps a few
    /// blocks queued. (The thread pushes with SDL_PutAudioStreamData; no managed callbacks cross the native boundary.)</summary>
    public sealed unsafe class SdlOutput : IDisposable
    {
        SDL_AudioStream* stream;
        Thread thread; volatile bool running;
        readonly AudioMixer mixer;
        float[] outBuf;              // pinned: clamped copy of the mixed block
        public int SampleRate { get; private set; }
        public string DeviceName { get; private set; }

        public SdlOutput(AudioMixer mixer) { this.mixer = mixer; }

        /// <summary>Opens the default playback device; false when there is none.</summary>
        public bool Open()
        {
            try
            {
                if (!SDL_InitSubSystem(SDL_InitFlags.SDL_INIT_AUDIO)) { Log.Warn("audio: SDL_InitSubSystem: " + SDL_GetError()); return false; }
                SDL_AudioSpec dev; int frames;
                int rate = 48000;
                if (SDL_GetAudioDeviceFormat(SDL_AUDIO_DEVICE_DEFAULT_PLAYBACK, &dev, &frames) && dev.freq > 0) rate = dev.freq;
                var spec = new SDL_AudioSpec { format = SDL_AudioFormat.SDL_AUDIO_F32LE, channels = 2, freq = rate };
                stream = SDL_OpenAudioDeviceStream(SDL_AUDIO_DEVICE_DEFAULT_PLAYBACK, &spec, null, IntPtr.Zero);
                if (stream == null) { Log.Warn("audio: SDL_OpenAudioDeviceStream: " + SDL_GetError()); return false; }
                SampleRate = rate;
                var id = SDL_GetAudioStreamDevice(stream);
                DeviceName = SDL_GetAudioDeviceName(id);
                return true;
            }
            catch (Exception e) { Log.Warn("audio: device unavailable: " + e.Message); return false; }
        }

        public void Start()
        {
            mixer.Configure(SampleRate, mixer.BlockFrames);
            outBuf = GC.AllocateArray<float>(mixer.BlockFrames * 2, pinned: true);
            running = true;
            SDL_ResumeAudioStreamDevice(stream);
            thread = new Thread(Run) { Name = "Kettle audio", IsBackground = true, Priority = ThreadPriority.AboveNormal };
            thread.Start();
        }

        void Run()
        {
            int blockBytes = mixer.BlockFrames * 2 * sizeof(float);
            int target = blockBytes * 3;
            while (running)
            {
                int queued = SDL_GetAudioStreamQueued(stream);
                if (queued >= target) { Thread.Sleep(2); continue; }
                var mx = mixer.RenderBlock();
                var o = outBuf;
                for (int i = 0; i < o.Length; i++) { float x = mx[i]; o[i] = x > 1f ? 1f : x < -1f ? -1f : x; }
                fixed (float* p = o) SDL_PutAudioStreamData(stream, (IntPtr)p, blockBytes);
            }
        }

        public void Dispose()
        {
            running = false;
            thread?.Join(500);
            if (stream != null) { SDL_DestroyAudioStream(stream); stream = null; }
        }
    }

    /// <summary>SDL3 recording devices.</summary>
    public static unsafe class SdlRecording
    {
        public static List<(uint id, string name)> List()
        {
            var l = new List<(uint, string)>();
            try
            {
                if (!SDL_InitSubSystem(SDL_InitFlags.SDL_INIT_AUDIO)) return l;
                int n;
                var ids = SDL_GetAudioRecordingDevices(&n);
                if (ids == null) return l;
                for (int i = 0; i < n; i++) l.Add(((uint)ids[i], SDL_GetAudioDeviceName(ids[i])));
                SDL_free((IntPtr)ids);
            }
            catch (Exception e) { Log.Warn("audio: recording devices: " + e.Message); }
            return l;
        }

        public sealed class Recorder : IDisposable
        {
            SDL_AudioStream* stream;
            public int Rate;
            public static Recorder Open(uint deviceId, int rate)
            {
                try
                {
                    var spec = new SDL_AudioSpec { format = SDL_AudioFormat.SDL_AUDIO_F32LE, channels = 1, freq = rate };
                    var s = SDL_OpenAudioDeviceStream(deviceId == 0 ? SDL_AUDIO_DEVICE_DEFAULT_RECORDING : (SDL_AudioDeviceID)deviceId, &spec, null, IntPtr.Zero);
                    if (s == null) { Log.Warn("audio: open recording: " + SDL_GetError()); return null; }
                    SDL_ResumeAudioStreamDevice(s);
                    return new Recorder { stream = s, Rate = rate };
                }
                catch (Exception e) { Log.Warn("audio: open recording: " + e.Message); return null; }
            }
            /// <summary>Reads what has arrived (mono float) into dst; returns samples read.</summary>
            public int Read(float[] dst)
            {
                int avail = SDL_GetAudioStreamAvailable(stream) / sizeof(float);
                int n = Math.Min(avail, dst.Length);
                if (n <= 0) return 0;
                fixed (float* p = dst) return SDL_GetAudioStreamData(stream, (IntPtr)p, n * sizeof(float)) / sizeof(float);
            }
            public void Dispose() { if (stream != null) { SDL_DestroyAudioStream(stream); stream = null; } }
        }
    }
}
