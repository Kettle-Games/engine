using System;
using Kettle.Compat;

namespace UnityEngine
{
    public static class AudioSettings
    {
        public delegate void AudioConfigurationChangeHandler(bool deviceWasChanged);
        public static event AudioConfigurationChangeHandler OnAudioConfigurationChanged;

        /// <summary>Mixer output rate (the device rate; 48000 headless).</summary>
        public static int outputSampleRate { get => AudioSystems.Mixer.SampleRate; set { } }
        /// <summary>Seconds of audio mixed so far (samples mixed / sample rate).</summary>
        public static double dspTime => AudioSystems.Mixer.DspTime;
        public static AudioSpeakerMode speakerMode { get => AudioSpeakerMode.Stereo; set { } }
        public static int driverCapabilities => 2;

        public static void GetDSPBufferSize(out int bufferLength, out int numBuffers)
        {
            bufferLength = AudioSystems.Mixer.BlockFrames; numBuffers = 4;
        }
        public static AudioConfiguration GetConfiguration() => new AudioConfiguration
        {
            speakerMode = AudioSpeakerMode.Stereo, dspBufferSize = AudioSystems.Mixer.BlockFrames,
            sampleRate = AudioSystems.Mixer.SampleRate, numRealVoices = 32, numVirtualVoices = Kettle.Audio.AudioMixer.MaxVoices,
        };
        /// <summary>Restarts the audio device (re-picking the system default); the rate may change.</summary>
        public static bool Reset(AudioConfiguration config)
        {
            bool ok = AudioSystems.RestartDevice();
            OnAudioConfigurationChanged?.Invoke(true);
            return ok;
        }
    }
}
