using System;

namespace UnityEngine
{
    public enum AudioRolloffMode { Logarithmic, Linear, Custom }
    public enum AudioSpeakerMode { Raw, Mono, Stereo, Quad, Surround, Mode5point1, Mode7point1, Prologic }
    public enum AudioVelocityUpdateMode { Auto, Fixed, Dynamic }
    public enum AudioSourceCurveType { CustomRolloff, SpatialBlend, ReverbZoneMix, Spread }

    public struct AudioConfiguration
    {
        public AudioSpeakerMode speakerMode;
        public int dspBufferSize;
        public int sampleRate;
        public int numRealVoices;
        public int numVirtualVoices;
    }
}

namespace UnityEngine.Audio
{
    /// <summary>Mixer routing is not modelled; the type exists so scripts can carry references.</summary>
    public class AudioMixerGroup : Object { }
    public class AudioMixer : Object { }
}
