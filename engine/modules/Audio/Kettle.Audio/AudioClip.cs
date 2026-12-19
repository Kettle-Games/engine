using System.Buffers.Binary;

namespace Kettle.Audio;

/// <summary>Sound data: interleaved float samples (mono or stereo) at the clip's own rate; the mixer resamples while
/// it plays. Loaded from WAV files by <see cref="AudioSystem.Clip"/> (cached per path), or made in code. The data
/// never changes once made, so the mixer thread reads it without locks.</summary>
public sealed class AudioClip
{
    public readonly string name;
    /// <summary>Interleaved samples, <see cref="channels"/> per frame.</summary>
    public readonly float[] data;
    public readonly int channels;
    /// <summary>Sample rate in Hz.</summary>
    public readonly int frequency;
    /// <summary>Length in sample frames (Unity's name).</summary>
    public readonly int samples;
    /// <summary>Length in seconds.</summary>
    public float length => samples / (float)frequency;

    AudioClip(string name, float[] data, int channels, int frequency)
    {
        this.name = name; this.data = data; this.channels = channels; this.frequency = frequency;
        samples = data.Length / channels;
    }

    /// <summary>A clip from interleaved samples (1 or 2 channels). The array is kept, not copied.</summary>
    public static AudioClip FromSamples(string name, float[] interleaved, int channels, int frequency)
    {
        if (channels is not (1 or 2)) throw new ArgumentException("1 or 2 channels", nameof(channels));
        if (frequency < 1000 || frequency > 384000) throw new ArgumentException("rate out of range", nameof(frequency));
        if (interleaved.Length % channels != 0) throw new ArgumentException("partial frame", nameof(interleaved));
        return new AudioClip(name, interleaved, channels, frequency);
    }

    /// <summary>A mono sine tone (a built-in test sound).</summary>
    public static AudioClip Tone(float hz, float seconds, int frequency = 48000, float amplitude = 0.5f)
    {
        int n = Math.Max(1, (int)Math.Round(seconds * frequency));
        var d = new float[n];
        for (int i = 0; i < n; i++) d[i] = amplitude * MathF.Sin(2 * MathF.PI * hz * i / frequency);
        return new AudioClip($"tone {hz} Hz", d, 1, frequency);
    }

    public static AudioClip ReadWav(string path) => ParseWav(File.ReadAllBytes(path), Path.GetFileNameWithoutExtension(path));

    /// <summary>Reads a RIFF/WAVE file: PCM 8, 16, 24 or 32-bit, or 32-bit float; mono or stereo (more channels keep
    /// the first two).</summary>
    public static AudioClip ParseWav(ReadOnlySpan<byte> b, string name)
    {
        if (b.Length < 12 || !b[..4].SequenceEqual("RIFF"u8) || !b.Slice(8, 4).SequenceEqual("WAVE"u8)) throw new FormatException($"{name}: not a WAV file");
        int format = 0, ch = 0, rate = 0, bits = 0;
        ReadOnlySpan<byte> pcm = default;
        bool haveData = false;
        for (int p = 12; p + 8 <= b.Length;)
        {
            var id = b.Slice(p, 4);
            int size = BinaryPrimitives.ReadInt32LittleEndian(b.Slice(p + 4, 4));
            int body = p + 8;
            if (size < 0) throw new FormatException($"{name}: bad chunk size");
            int avail = Math.Min(size, b.Length - body);
            if (id.SequenceEqual("fmt "u8))
            {
                if (avail < 16) throw new FormatException($"{name}: short fmt chunk");
                format = BinaryPrimitives.ReadUInt16LittleEndian(b.Slice(body, 2));
                ch = BinaryPrimitives.ReadUInt16LittleEndian(b.Slice(body + 2, 2));
                rate = BinaryPrimitives.ReadInt32LittleEndian(b.Slice(body + 4, 4));
                bits = BinaryPrimitives.ReadUInt16LittleEndian(b.Slice(body + 14, 2));
                if (format == 0xFFFE && avail >= 26) format = BinaryPrimitives.ReadUInt16LittleEndian(b.Slice(body + 24, 2));   // extensible: the sub-format
            }
            else if (id.SequenceEqual("data"u8)) { pcm = b.Slice(body, avail); haveData = true; }
            p = body + size + (size & 1);
        }
        if (format == 0 || !haveData) throw new FormatException($"{name}: no fmt or data chunk");
        if (ch < 1) throw new FormatException($"{name}: {ch} channels");
        bool ok = (format == 1 && bits is 8 or 16 or 24 or 32) || (format == 3 && bits == 32);
        if (!ok) throw new FormatException($"{name}: unsupported WAV encoding (format {format}, {bits}-bit); use 16-bit PCM or 32-bit float");
        int bps = bits / 8, frameBytes = bps * ch, frames = pcm.Length / frameBytes, outCh = Math.Min(ch, 2);
        var d = new float[frames * outCh];
        for (int f = 0; f < frames; f++)
            for (int c = 0; c < outCh; c++)
            {
                var s = pcm.Slice(f * frameBytes + c * bps, bps);
                d[f * outCh + c] = format == 3 ? BinaryPrimitives.ReadSingleLittleEndian(s) : bits switch
                {
                    8 => (s[0] - 128) / 128f,
                    16 => BinaryPrimitives.ReadInt16LittleEndian(s) / 32768f,
                    24 => ((s[0] | (s[1] << 8) | (s[2] << 16)) << 8 >> 8) / 8388608f,
                    _ => BinaryPrimitives.ReadInt32LittleEndian(s) / 2147483648f,
                };
            }
        return new AudioClip(name, d, outCh, rate);
    }

    /// <summary>Writes the clip as a WAV file (16-bit PCM or 32-bit float).</summary>
    public void WriteWav(string path, int bits = 16) => Wav.Write(path, data, channels, frequency, bits);

    public override string ToString() => $"{name} ({samples} frames, {channels} ch, {frequency} Hz)";
}

/// <summary>WAV writing (the mixer's capture and clips).</summary>
public static class Wav
{
    /// <summary>Writes interleaved samples as 16-bit PCM (clamped) or 32-bit float.</summary>
    public static void Write(string path, ReadOnlySpan<float> interleaved, int channels, int rate, int bits = 32)
    {
        if (bits is not (16 or 32)) throw new ArgumentException("16 (PCM) or 32 (float)", nameof(bits));
        string dir = Path.GetDirectoryName(Path.GetFullPath(path));
        if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
        int bps = bits / 8;
        long dataBytes = (long)interleaved.Length * bps;
        if (dataBytes > int.MaxValue - 44) throw new ArgumentException("too long for a WAV file");
        using var fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read, 1 << 16);
        Span<byte> h = stackalloc byte[44];
        "RIFF"u8.CopyTo(h);
        BinaryPrimitives.WriteInt32LittleEndian(h[4..], (int)(36 + dataBytes));
        "WAVEfmt "u8.CopyTo(h[8..]);
        BinaryPrimitives.WriteInt32LittleEndian(h[16..], 16);
        BinaryPrimitives.WriteInt16LittleEndian(h[20..], (short)(bits == 32 ? 3 : 1));
        BinaryPrimitives.WriteInt16LittleEndian(h[22..], (short)channels);
        BinaryPrimitives.WriteInt32LittleEndian(h[24..], rate);
        BinaryPrimitives.WriteInt32LittleEndian(h[28..], rate * channels * bps);
        BinaryPrimitives.WriteInt16LittleEndian(h[32..], (short)(channels * bps));
        BinaryPrimitives.WriteInt16LittleEndian(h[34..], (short)bits);
        "data"u8.CopyTo(h[36..]);
        BinaryPrimitives.WriteInt32LittleEndian(h[40..], (int)dataBytes);
        fs.Write(h);
        Span<byte> buf = new byte[8192 * bps];
        int per = buf.Length / bps;
        for (int i = 0; i < interleaved.Length; i += per)
        {
            int n = Math.Min(per, interleaved.Length - i);
            for (int k = 0; k < n; k++)
            {
                float x = interleaved[i + k];
                if (bits == 32) BinaryPrimitives.WriteSingleLittleEndian(buf[(k * 4)..], x);
                else BinaryPrimitives.WriteInt16LittleEndian(buf[(k * 2)..], (short)Math.Clamp(MathF.Round(x * 32767f), -32768f, 32767f));
            }
            fs.Write(buf[..(n * bps)]);
        }
    }
}
