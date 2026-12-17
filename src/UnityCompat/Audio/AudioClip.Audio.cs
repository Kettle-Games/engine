using System;
using Kettle;
using Kettle.Compat;
using Kettle.Audio;

namespace UnityEngine
{
    public enum AudioDataLoadState { Unloaded, Loading, Loaded, Failed }

    public sealed partial class AudioClip : Object
    {
        public delegate void PCMReaderCallback(float[] data);
        public delegate void PCMSetPositionCallback(int position);

        internal Pcm pcm;
        public AudioClip() { }

        public static AudioClip Create(string name, int lengthSamples, int channels, int frequency, bool stream)
            => Create(name, lengthSamples, channels, frequency, stream, null, null);
        public static AudioClip Create(string name, int lengthSamples, int channels, int frequency, bool stream, PCMReaderCallback pcmreadercallback)
            => Create(name, lengthSamples, channels, frequency, stream, pcmreadercallback, null);
        public static AudioClip Create(string name, int lengthSamples, int channels, int frequency, bool stream, PCMReaderCallback pcmreadercallback, PCMSetPositionCallback pcmsetpositioncallback)
        {
            if (lengthSamples <= 0 || channels <= 0 || frequency <= 0)
            {
                Debug.LogError("AudioClip.Create failed. Invalid length, channel count or frequency.");
                return null;
            }
            var c = new AudioClip { pcm = new Pcm(lengthSamples, channels, frequency) };
            c.name = name;
            ObjectRegistry.Register(c);
            if (pcmreadercallback != null)
            {
                // Kettle fills reader-backed clips once, at creation (Bards never streams from a callback).
                pcmsetpositioncallback?.Invoke(0);
                pcmreadercallback(c.pcm.Data);
            }
            return c;
        }

        public int samples => pcm?.Frames ?? 0;
        public int channels => pcm?.Channels ?? 0;
        public int frequency => pcm?.Frequency ?? 0;
        public float length => pcm == null ? 0 : pcm.Frames / (float)pcm.Frequency;
        public AudioDataLoadState loadState => AudioDataLoadState.Loaded;
        public bool loadInBackground => false;
        public bool preloadAudioData => true;
        public bool ambisonic => false;
        public bool LoadAudioData() => true;
        public bool UnloadAudioData() => true;

        /// <summary>Copies interleaved samples in at a sample (frame) offset; wraps past the end.</summary>
        public bool SetData(float[] data, int offsetSamples)
        {
            if (pcm == null || data == null || offsetSamples < 0 || offsetSamples >= pcm.Frames) return false;
            int ch = pcm.Channels, frames = Math.Min(data.Length / ch, pcm.Frames);
            int first = Math.Min(frames, pcm.Frames - offsetSamples);
            Array.Copy(data, 0, pcm.Data, offsetSamples * ch, first * ch);
            if (first < frames) Array.Copy(data, first * ch, pcm.Data, 0, (frames - first) * ch);
            return true;
        }

        /// <summary>Reads interleaved samples from a sample (frame) offset; wraps past the end (loop-friendly, as Unity's does).</summary>
        public bool GetData(float[] data, int offsetSamples)
        {
            if (pcm == null || data == null || offsetSamples < 0 || offsetSamples >= pcm.Frames) return false;
            int ch = pcm.Channels, frames = Math.Min(data.Length / ch, pcm.Frames);
            int first = Math.Min(frames, pcm.Frames - offsetSamples);
            Array.Copy(pcm.Data, offsetSamples * ch, data, 0, first * ch);
            if (first < frames) Array.Copy(pcm.Data, 0, data, first * ch, (frames - first) * ch);
            return true;
        }
    }
}
