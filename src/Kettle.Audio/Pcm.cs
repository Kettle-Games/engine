using System;

namespace Kettle.Audio
{
    /// <summary>Interleaved float PCM owned by an AudioClip and read by the mixer thread. Writers (SetData, microphone
    /// capture) may race with the reader; float writes are atomic so the worst case is one glitched sample.</summary>
    public sealed class Pcm
    {
        public float[] Data;
        public int Channels, Frequency, Frames;
        public Pcm(int frames, int channels, int frequency)
        {
            Frames = Math.Max(0, frames); Channels = Math.Max(1, channels); Frequency = Math.Max(1, frequency);
            Data = new float[Frames * Channels];
        }
    }

    /// <summary>Unity's OnAudioFilterRead shape: interleaved buffer, channel count.</summary>
    public delegate void FilterRead(float[] data, int channels);

    public static class RolloffMode { public const int Logarithmic = 0, Linear = 1, Custom = 2; }
}
