using System.Runtime.InteropServices;
using System.Runtime.Versioning;
using System.Text;

namespace Kettle.Capture;

/// <summary>
/// H.264 and AAC in MP4 on Android through the NDK's MediaCodec encoders and MediaMuxer (libmediandk, API 21+): NV12
/// pictures and 16-bit PCM in, the system's encoders and muxer do the rest. The sound is encoded first (small) and
/// interleaves with the pictures as they come out, since the muxer starts only once it knows both tracks.
/// </summary>
[SupportedOSPlatform("android")]
static unsafe class AndroidMedia
{
    const string Ndk = "libmediandk.so";
    const int EncodeFlag = 1, EndOfStream = 4, CodecConfig = 2;
    const int TryAgain = -1, FormatChanged = -2, BuffersChanged = -3;
    const long Wait = 10_000;   // µs

    [StructLayout(LayoutKind.Sequential)]
    struct BufferInfo { public int Offset, Size; public long TimeUs; public uint Flags; }

    [DllImport(Ndk)] static extern IntPtr AMediaFormat_new();
    [DllImport(Ndk)] static extern int AMediaFormat_delete(IntPtr format);
    [DllImport(Ndk)] static extern void AMediaFormat_setInt32(IntPtr format, byte* name, int value);
    [DllImport(Ndk)] static extern void AMediaFormat_setString(IntPtr format, byte* name, byte* value);
    [DllImport(Ndk)] static extern IntPtr AMediaCodec_createEncoderByType(byte* mime);
    [DllImport(Ndk)] static extern int AMediaCodec_configure(IntPtr codec, IntPtr format, IntPtr surface, IntPtr crypto, uint flags);
    [DllImport(Ndk)] static extern int AMediaCodec_start(IntPtr codec);
    [DllImport(Ndk)] static extern int AMediaCodec_stop(IntPtr codec);
    [DllImport(Ndk)] static extern int AMediaCodec_delete(IntPtr codec);
    [DllImport(Ndk)] static extern nint AMediaCodec_dequeueInputBuffer(IntPtr codec, long timeoutUs);
    [DllImport(Ndk)] static extern byte* AMediaCodec_getInputBuffer(IntPtr codec, nuint index, nuint* size);
    [DllImport(Ndk)] static extern int AMediaCodec_queueInputBuffer(IntPtr codec, nuint index, long offset, nuint size, ulong timeUs, uint flags);
    [DllImport(Ndk)] static extern nint AMediaCodec_dequeueOutputBuffer(IntPtr codec, BufferInfo* info, long timeoutUs);
    [DllImport(Ndk)] static extern byte* AMediaCodec_getOutputBuffer(IntPtr codec, nuint index, nuint* size);
    [DllImport(Ndk)] static extern IntPtr AMediaCodec_getOutputFormat(IntPtr codec);
    [DllImport(Ndk)] static extern int AMediaCodec_releaseOutputBuffer(IntPtr codec, nuint index, byte render);
    [DllImport(Ndk)] static extern IntPtr AMediaMuxer_new(int fd, int format);
    [DllImport(Ndk)] static extern int AMediaMuxer_delete(IntPtr muxer);
    [DllImport(Ndk)] static extern nint AMediaMuxer_addTrack(IntPtr muxer, IntPtr format);
    [DllImport(Ndk)] static extern int AMediaMuxer_start(IntPtr muxer);
    [DllImport(Ndk)] static extern int AMediaMuxer_stop(IntPtr muxer);
    [DllImport(Ndk)] static extern int AMediaMuxer_writeSampleData(IntPtr muxer, nuint track, byte* data, BufferInfo* info);

    static void Check(int status, string what)
    {
        if (status != 0) throw new InvalidOperationException($"{what} failed (media status {status})");
    }

    static void Set(IntPtr f, string key, int v) { fixed (byte* k = Z(key)) AMediaFormat_setInt32(f, k, v); }
    static void Set(IntPtr f, string key, string v) { fixed (byte* k = Z(key)) fixed (byte* s = Z(v)) AMediaFormat_setString(f, k, s); }
    static byte[] Z(string s) => Encoding.ASCII.GetBytes(s + "\0");

    static IntPtr Start(IntPtr format, string mime)
    {
        IntPtr codec;
        fixed (byte* m = Z(mime)) codec = AMediaCodec_createEncoderByType(m);
        if (codec == 0) throw new InvalidOperationException($"no {mime} encoder on this device");
        Check(AMediaCodec_configure(codec, format, 0, 0, EncodeFlag), $"configuring the {mime} encoder");
        Check(AMediaCodec_start(codec), $"starting the {mime} encoder");
        return codec;
    }

    public static void Encode(Mp4Source src, string mp4)
    {
        var sound = new List<(byte[] data, long timeUs)>();
        IntPtr soundFormat = 0;
        if (src.Pcm != null) soundFormat = EncodeAac(src, sound);

        IntPtr vf = AMediaFormat_new(), codec = 0, muxer = 0;
        using var file = new FileStream(mp4, FileMode.Create, FileAccess.ReadWrite);
        try
        {
            Set(vf, "mime", "video/avc");
            Set(vf, "width", src.Width); Set(vf, "height", src.Height);
            Set(vf, "color-format", 21);   // COLOR_FormatYUV420SemiPlanar (NV12)
            Set(vf, "bitrate", Math.Clamp(src.Width * src.Height * src.Fps / 4, 1_000_000, 40_000_000));
            Set(vf, "frame-rate", src.Fps);
            Set(vf, "i-frame-interval", 2);
            codec = Start(vf, "video/avc");
            muxer = AMediaMuxer_new((int)file.SafeFileHandle.DangerousGetHandle(), 0);   // MPEG-4
            if (muxer == 0) throw new InvalidOperationException("MediaMuxer couldn't start");
            nint videoTrack = -1, soundTrack = -1;
            int fed = 0, soundAt = 0;
            bool inputDone = false, started = false;
            var info = new BufferInfo();
            int pictureBytes = src.Width * src.Height * 3 / 2;
            while (true)
            {
                if (!inputDone)
                {
                    nint i = AMediaCodec_dequeueInputBuffer(codec, Wait);
                    if (i >= 0)
                    {
                        nuint cap;
                        byte* buf = AMediaCodec_getInputBuffer(codec, (nuint)i, &cap);
                        if (fed < src.Frames)
                        {
                            if ((int)cap < pictureBytes) throw new InvalidOperationException($"the encoder's input buffer is {cap} bytes for a {pictureBytes}-byte picture");
                            src.Read(fed);
                            src.ToNv12(new Span<byte>(buf, pictureBytes), src.Width, src.Width);
                            Check(AMediaCodec_queueInputBuffer(codec, (nuint)i, 0, (nuint)pictureBytes, (ulong)(fed * 1_000_000L / src.Fps), 0), "queueing a picture");
                            fed++;
                        }
                        else { Check(AMediaCodec_queueInputBuffer(codec, (nuint)i, 0, 0, (ulong)(fed * 1_000_000L / src.Fps), EndOfStream), "ending the pictures"); inputDone = true; }
                    }
                }
                nint o = AMediaCodec_dequeueOutputBuffer(codec, &info, Wait);
                if (o == FormatChanged)
                {
                    IntPtr format = AMediaCodec_getOutputFormat(codec);
                    videoTrack = AMediaMuxer_addTrack(muxer, format);
                    AMediaFormat_delete(format);
                    if (soundFormat != 0) soundTrack = AMediaMuxer_addTrack(muxer, soundFormat);
                    Check(AMediaMuxer_start(muxer), "starting the muxer");
                    started = true;
                }
                else if (o >= 0)
                {
                    nuint size;
                    byte* data = AMediaCodec_getOutputBuffer(codec, (nuint)o, &size);
                    if ((info.Flags & CodecConfig) == 0 && info.Size > 0)
                    {
                        if (!started) throw new InvalidOperationException("the encoder gave pictures before its format");
                        var write = info;
                        Check(AMediaMuxer_writeSampleData(muxer, (nuint)videoTrack, data, &write), "writing a picture");
                        // the sound up to this picture
                        while (soundTrack >= 0 && soundAt < sound.Count && sound[soundAt].timeUs <= info.TimeUs) WriteSound(muxer, soundTrack, sound[soundAt++]);
                    }
                    AMediaCodec_releaseOutputBuffer(codec, (nuint)o, 0);
                    if ((info.Flags & EndOfStream) != 0) break;
                }
            }
            while (soundTrack >= 0 && soundAt < sound.Count) WriteSound(muxer, soundTrack, sound[soundAt++]);
            Check(AMediaMuxer_stop(muxer), "finishing the MP4");
        }
        finally
        {
            if (muxer != 0) AMediaMuxer_delete(muxer);
            if (codec != 0) { AMediaCodec_stop(codec); AMediaCodec_delete(codec); }
            AMediaFormat_delete(vf);
            if (soundFormat != 0) AMediaFormat_delete(soundFormat);
        }
    }

    static void WriteSound(IntPtr muxer, nint track, (byte[] data, long timeUs) unit)
    {
        var info = new BufferInfo { Offset = 0, Size = unit.data.Length, TimeUs = unit.timeUs };
        fixed (byte* d = unit.data) Check(AMediaMuxer_writeSampleData(muxer, (nuint)track, d, &info), "writing sound");
    }

    /// <summary>Encodes all the sound to AAC units (kept, small) and returns the encoder's output format for the muxer.</summary>
    static IntPtr EncodeAac(Mp4Source src, List<(byte[] data, long timeUs)> units)
    {
        IntPtr af = AMediaFormat_new(), codec = 0, outFormat = 0;
        try
        {
            Set(af, "mime", "audio/mp4a-latm");
            Set(af, "sample-rate", src.SampleRate); Set(af, "channel-count", src.Channels);
            Set(af, "bitrate", 192000); Set(af, "aac-profile", 2);   // AAC-LC
            codec = Start(af, "audio/mp4a-latm");
            long frames = src.Pcm.Length / src.Channels, at = 0;
            bool inputDone = false;
            var info = new BufferInfo();
            while (true)
            {
                if (!inputDone)
                {
                    nint i = AMediaCodec_dequeueInputBuffer(codec, Wait);
                    if (i >= 0)
                    {
                        nuint cap;
                        byte* buf = AMediaCodec_getInputBuffer(codec, (nuint)i, &cap);
                        int n = (int)Math.Min(frames - at, (long)cap / (2 * src.Channels));
                        long timeUs = at * 1_000_000 / src.SampleRate;
                        if (n > 0)
                        {
                            MemoryMarshal.AsBytes(src.Pcm.AsSpan((int)(at * src.Channels), n * src.Channels)).CopyTo(new Span<byte>(buf, n * 2 * src.Channels));
                            Check(AMediaCodec_queueInputBuffer(codec, (nuint)i, 0, (nuint)(n * 2 * src.Channels), (ulong)timeUs, 0), "queueing sound");
                            at += n;
                        }
                        else { Check(AMediaCodec_queueInputBuffer(codec, (nuint)i, 0, 0, (ulong)timeUs, EndOfStream), "ending the sound"); inputDone = true; }
                    }
                }
                nint o = AMediaCodec_dequeueOutputBuffer(codec, &info, Wait);
                if (o == FormatChanged) { if (outFormat != 0) AMediaFormat_delete(outFormat); outFormat = AMediaCodec_getOutputFormat(codec); }
                else if (o >= 0)
                {
                    nuint size;
                    byte* data = AMediaCodec_getOutputBuffer(codec, (nuint)o, &size);
                    if ((info.Flags & CodecConfig) == 0 && info.Size > 0) units.Add((new ReadOnlySpan<byte>(data + info.Offset, info.Size).ToArray(), info.TimeUs));
                    AMediaCodec_releaseOutputBuffer(codec, (nuint)o, 0);
                    if ((info.Flags & EndOfStream) != 0) break;
                }
            }
            if (outFormat == 0) throw new InvalidOperationException("the AAC encoder gave no format");
            return outFormat;
        }
        finally
        {
            if (codec != 0) { AMediaCodec_stop(codec); AMediaCodec_delete(codec); }
            AMediaFormat_delete(af);
        }
    }
}
