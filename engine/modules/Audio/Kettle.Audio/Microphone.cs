namespace Kettle.Audio;

/// <summary>Unity's AudioMixerGroup, by name. Kettle mixes every source on one bus, so a group is only carried.</summary>
public sealed class AudioMixerGroup : Object
{
}

/// <summary>
/// Unity's Microphone. Kettle has no capture yet (voice comes later, on the platform's microphone), so there are no
/// devices: code that asks finds none and falls back as it would on a machine without one.
/// </summary>
public static class Microphone
{
    public static string[] devices { get; } = [];

    public static AudioClip Start(string deviceName, bool loop, int lengthSec, int frequency) => null;
    public static void End(string deviceName) { }
    public static bool IsRecording(string deviceName) => false;
    public static int GetPosition(string deviceName) => 0;

    public static void GetDeviceCaps(string deviceName, out int minFreq, out int maxFreq)
    {
        minFreq = 0;
        maxFreq = 0;
    }
}
