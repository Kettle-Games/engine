using System.Collections.Generic;
using Kettle.Compat;

namespace UnityEngine
{
    /// <summary>Low-pass on the AudioSource of the same GameObject (applied by the mixer, after the clip and OnAudioFilterRead).</summary>
    public sealed class AudioLowPassFilter : Behaviour
    {
        internal static new readonly List<AudioLowPassFilter> live = new List<AudioLowPassFilter>();
        float cutoff = 5000f, q = 1f;
        public float cutoffFrequency { get => cutoff; set => cutoff = Mathf.Clamp(value, 10f, 22000f); }
        public float lowpassResonanceQ { get => q; set => q = Mathf.Clamp(value, 1f, 10f); }
        internal AudioSource source;

        internal override void OnEngineEnable() { live.Remove(this); live.Add(this); }
        internal override void OnEngineDisable() => live.Remove(this);
        internal override void OnEngineDestroy() => live.Remove(this);
        internal override void CopyTo(Component target, Cloner.Map map) { base.CopyTo(target, map); ((AudioLowPassFilter)target).source = null; }
    }
}
