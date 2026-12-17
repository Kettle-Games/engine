using System;

namespace Kettle.Audio
{
    /// <summary>Everything the main thread can say about a voice. Copied to the mixer under a short lock once per frame
    /// (<see cref="AudioMixer.Commit"/>) and latched by the audio thread once per block, so no field is ever read half-written.</summary>
    public struct VoiceControl
    {
        public bool Active;            // component live; inactive voices are skipped entirely
        public bool WantPlaying, Paused, Loop, Mute;
        public Pcm Clip;
        public float Volume, Pitch, SpatialBlend, MinDistance, MaxDistance, PanStereo;
        public int Rolloff;
        public float X, Y, Z;          // world position
        public bool LowPass; public float Cutoff, Q;
        public int PlaySerial;         // bumped by Play(): restarts the voice
        public double StartDsp;        // dsp time to start at (<=0: next block)
        public int SeekSerial; public double SeekFrames;
        public FilterRead[] Filters;   // OnAudioFilterRead delegates in component order (replaced, never mutated)
        public static VoiceControl Default => new VoiceControl
        {
            Volume = 1, Pitch = 1, SpatialBlend = 0, MinDistance = 1, MaxDistance = 500, Cutoff = 5000, Q = 1,
        };
    }

    public sealed class Voice
    {
        internal int Index;
        public bool InUse;                 // main thread: allocated from the pool
        public VoiceControl C;             // main thread: the control block

        // ---- audio-thread state ----
        internal int AppliedPlay, AppliedSeek;
        internal bool Playing, Fresh;
        internal double Pos;
        internal long StartSample = -1;
        internal float gLL, gLR, gRL, gRR; // current pan matrix (ramped)
        internal float z1L, z2L, z1R, z2R, b0, b1, b2, a1, a2, lastCut = -1, lastQ = -1;
        internal bool filterFaulted;
        // ---- audio -> main ----
        int finishedSerial; double posOut;
        internal void SetFinished(int serial) => System.Threading.Volatile.Write(ref finishedSerial, serial);
        internal void SetPos(double p) => System.Threading.Volatile.Write(ref posOut, p);
        public int FinishedSerial => System.Threading.Volatile.Read(ref finishedSerial);
        public double PositionFrames => System.Threading.Volatile.Read(ref posOut);
        /// <summary>Main thread: playing (or scheduled / waiting for a synth), not paused, not run off the end of its clip.</summary>
        public bool IsPlaying => C.Active && C.WantPlaying && !C.Paused && FinishedSerial != C.PlaySerial;
    }
}
