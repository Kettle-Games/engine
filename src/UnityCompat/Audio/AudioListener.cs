using System.Collections.Generic;
using Kettle.Audio;
using Kettle.Compat;

namespace UnityEngine
{
    public sealed class AudioListener : Behaviour
    {
        internal static new readonly List<AudioListener> live = new List<AudioListener>();
        internal FilterRead[] filters;

        static float masterVolume = 1f;
        /// <summary>Master volume of everything the mixer outputs.</summary>
        public static float volume { get => masterVolume; set => masterVolume = Mathf.Clamp01(value); }
        public static bool pause { get; set; }

        internal override void OnEngineEnable() { live.Remove(this); live.Add(this); }
        internal override void OnEngineDisable() => live.Remove(this);
        internal override void OnEngineDestroy() => live.Remove(this);
    }
}
