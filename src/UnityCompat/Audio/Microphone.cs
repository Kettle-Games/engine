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
        sealed class Session { public string Device; public SdlRecording.Recorder Rec; public AudioClip Clip; public bool Loop; public int Pos; public double WavPos; }
        // KETTLE_MIC_WAV=file.wav: a test microphone that plays a WAV file in real time (headless checks of voice capture)
        static float[] wav; static int wavRate; static bool wavTried;
        const string WavDevice = "Kettle test microphone (WAV)";
        static bool WavMic()
        {
            if (wavTried) return wav != null;
            wavTried = true;
            var path = Environment.GetEnvironmentVariable("KETTLE_MIC_WAV");
            if (string.IsNullOrEmpty(path)) return false;
            try { wav = ReadWav(path, out wavRate); Log.Info($"microphone: test input {path} ({wav.Length / (float)wavRate:0.0} s at {wavRate} Hz)"); }
            catch (Exception e) { Log.Warn($"microphone: can't read {path}: {e.Message}"); wav = null; }
            return wav != null;
        }

        /// <summary>Mono samples of a PCM16 or float32 WAV (channels mixed down).</summary>
        static float[] ReadWav(string path, out int rate)
        {
            var b = System.IO.File.ReadAllBytes(path);
            int ch = 1, bits = 16, fmt = 1; rate = 44100;
            int p = 12;
            while (p + 8 <= b.Length)
            {
                string id = System.Text.Encoding.ASCII.GetString(b, p, 4);
                int len = BitConverter.ToInt32(b, p + 4);
                if (id == "fmt ") { fmt = BitConverter.ToInt16(b, p + 8); ch = BitConverter.ToInt16(b, p + 10); rate = BitConverter.ToInt32(b, p + 12); bits = BitConverter.ToInt16(b, p + 22); }
                else if (id == "data")
                {
                    int bps = bits / 8, frames = Math.Min(len, b.Length - p - 8) / (bps * ch);
                    var r = new float[frames];
                    for (int f = 0; f < frames; f++)
                    {
                        float sum = 0;
                        for (int c = 0; c < ch; c++)
                        {
                            int o = p + 8 + (f * ch + c) * bps;
                            sum += fmt == 3 && bits == 32 ? BitConverter.ToSingle(b, o) : BitConverter.ToInt16(b, o) / 32768f;
                        }
                        r[f] = sum / ch;
                    }
                    return r;
                }
                p += 8 + len + (len & 1);
            }
            throw new Exception("no data chunk");
        }
        static readonly List<Session> sessions = new List<Session>();
        static readonly float[] tmp = new float[8192];
        static List<(uint id, string name)> list = new List<(uint, string)>();
        static string[] names = new string[0];

        static bool Enabled => !(Engine.Options != null && Engine.Options.Headless) && Environment.GetEnvironmentVariable("KETTLE_AUDIO") != "off";

        public static string[] DeviceNames()
        {
            if (WavMic()) { if (names.Length != 1) names = new[] { WavDevice }; return names; }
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
            if (frequency <= 0) frequency = 44100;
            if (WavMic())
            {
                End(device);
                var wclip = AudioClip.Create("Microphone", Math.Max(1, lengthSec) * frequency, 1, frequency, false);
                sessions.Add(new Session { Device = device ?? "", Clip = wclip, Loop = loop });
                return wclip;
            }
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
            s.Rec?.Dispose(); sessions.Remove(s);
        }

        public static bool IsRecording(string device) => Find(device) != null;
        public static int GetPosition(string device) => Find(device)?.Pos ?? 0;

        public static void Update()
        {
            for (int i = sessions.Count - 1; i >= 0; i--)
            {
                var s = sessions[i];
                var pcm = s.Clip.pcm;
                if (s.Rec == null)
                {
                    // the WAV test microphone: as many samples as real time advanced
                    int rate = s.Clip.frequency;
                    int count = Math.Min(pcm.Frames, (int)Math.Round(Time.unscaledDeltaTime * rate));
                    double step = wavRate / (double)rate;
                    for (int k = 0; k < count; k++)
                    {
                        if (s.Pos >= pcm.Frames) { if (!s.Loop) break; s.Pos = 0; }
                        pcm.Data[s.Pos++] = wav[(int)s.WavPos % wav.Length];
                        s.WavPos += step;
                    }
                    continue;
                }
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

        public static void Shutdown() { foreach (var s in sessions) s.Rec?.Dispose(); sessions.Clear(); }
    }
}
