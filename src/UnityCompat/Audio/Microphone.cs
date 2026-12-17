using System;
using System.Collections.Generic;
using Kettle;
using Kettle.Audio;
using Kettle.Compat;
using UnityEngine;

namespace UnityEngine
{
    /// <summary>SDL3 recording devices. Headless: no devices. Captured samples are pumped into the returned clip's ring each frame.</summary>
    public static class Microphone
    {
        public static string[] devices => MicrophoneSystem.DeviceNames();

        public static void GetDeviceCaps(string deviceName, out int minFreq, out int maxFreq) { minFreq = 0; maxFreq = 0; }   // 0,0 = any rate

        public static AudioClip Start(string deviceName, bool loop, int lengthSec, int frequency)
            => MicrophoneSystem.Start(deviceName, loop, lengthSec, frequency);

        public static void End(string deviceName) => MicrophoneSystem.End(deviceName);
        public static bool IsRecording(string deviceName) => MicrophoneSystem.IsRecording(deviceName);
        public static int GetPosition(string deviceName) => MicrophoneSystem.GetPosition(deviceName);
    }

}

namespace Kettle.Compat
{
    internal static class MicrophoneSystem
    {
        sealed class Session { public string Device; public SdlRecording.Recorder Rec; public AudioClip Clip; public bool Loop; public int Pos; }
        static readonly List<Session> sessions = new List<Session>();
        static readonly float[] tmp = new float[8192];
        static List<(uint id, string name)> list = new List<(uint, string)>();
        static string[] names = new string[0];

        static bool Enabled => !(Engine.Options != null && Engine.Options.Headless) && Environment.GetEnvironmentVariable("KETTLE_AUDIO") != "off";

        public static string[] DeviceNames()
        {
            if (!Enabled) return names;
            var l = SdlRecording.List();
            list = l;
            if (names.Length != l.Count) names = new string[l.Count];
            for (int i = 0; i < l.Count; i++) names[i] = l[i].name;
            return names;
        }

        static Session Find(string device)
        {
            foreach (var s in sessions) if (s.Device == (device ?? "")) return s;
            return null;
        }

        public static AudioClip Start(string device, bool loop, int lengthSec, int frequency)
        {
            if (!Enabled) return null;
            DeviceNames();
            uint id = 0;
            if (!string.IsNullOrEmpty(device))
            {
                bool found = false;
                foreach (var d in list) if (d.name == device) { id = d.id; found = true; break; }
                if (!found) return null;
            }
            else if (list.Count == 0) return null;
            if (frequency <= 0) frequency = 44100;
            End(device);
            var rec = SdlRecording.Recorder.Open(id, frequency);
            if (rec == null) return null;
            var clip = AudioClip.Create("Microphone", Math.Max(1, lengthSec) * frequency, 1, frequency, false);
            sessions.Add(new Session { Device = device ?? "", Rec = rec, Clip = clip, Loop = loop });
            return clip;
        }

        public static void End(string device)
        {
            var s = Find(device);
            if (s == null) return;
            s.Rec.Dispose(); sessions.Remove(s);
        }

        public static bool IsRecording(string device) => Find(device) != null;
        public static int GetPosition(string device) => Find(device)?.Pos ?? 0;

        public static void Update()
        {
            for (int i = sessions.Count - 1; i >= 0; i--)
            {
                var s = sessions[i];
                var pcm = s.Clip.pcm;
                int n;
                while ((n = s.Rec.Read(tmp)) > 0)
                {
                    for (int k = 0; k < n; k++)
                    {
                        if (s.Pos >= pcm.Frames) { if (!s.Loop) break; s.Pos = 0; }
                        pcm.Data[s.Pos++] = tmp[k];
                    }
                    if (!s.Loop && s.Pos >= pcm.Frames) { s.Rec.Dispose(); sessions.RemoveAt(i); break; }
                }
            }
        }

        public static void Shutdown() { foreach (var s in sessions) s.Rec.Dispose(); sessions.Clear(); }
    }
}
