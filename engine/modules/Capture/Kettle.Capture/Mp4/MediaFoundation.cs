using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Kettle.Capture;

/// <summary>
/// H.264 and AAC in MP4 through Windows' own Media Foundation: a sink writer takes NV12 pictures and 16-bit PCM and
/// writes the file (the encoders and the H.264 licence are the operating system's). The COM calls go through each
/// interface's function table (its slots in the order the Windows SDK's headers declare them), so nothing here needs a
/// binding package or runtime marshalling. A source reader decodes for the checks.
/// </summary>
[SupportedOSPlatform("windows")]
static unsafe class MediaFoundation
{
    const uint MF_VERSION = 0x00020070;
    const uint FirstVideoStream = 0xFFFFFFFC, AllStreams = 0xFFFFFFFE, EndOfStream = 0x2;

    static readonly Guid MajorType = new("48eba18e-f8c9-4687-bf11-0a74c9f96a8f");
    static readonly Guid Subtype = new("f7e34c9a-42e8-4714-b74b-cb29d72c35e5");
    static readonly Guid AvgBitrate = new("20332624-fb0d-4d9e-bd0d-cbf6786c102e");
    static readonly Guid InterlaceMode = new("e2724bb8-e676-4806-b4b2-a8d6efb44ccd");
    static readonly Guid FrameSize = new("1652c33d-d6b2-4012-b834-72030849a37d");
    static readonly Guid FrameRate = new("c459a2e8-3d2c-4e44-b132-fee5156c7bb0");
    static readonly Guid PixelAspect = new("c6376a1e-8d0a-4027-be45-6d9a0ad39bb6");
    static readonly Guid DefaultStride = new("644b4e48-1e02-4516-b0eb-c01ca9d49ac6");
    static readonly Guid Mpeg2Profile = new("ad76a80b-2d5c-4e0b-b375-64e520137036");
    static readonly Guid Channels = new("37e48bf5-645e-4c5b-89de-ada9e29b696a");
    static readonly Guid SamplesPerSecond = new("5faeeae7-0290-4c31-9e8a-c534f68d9dba");
    static readonly Guid BlockAlignment = new("322de230-9eeb-43bd-ab7a-ff412251541d");
    static readonly Guid AvgBytesPerSecond = new("1aab75c8-cfef-451c-ab95-ac034b8e1731");
    static readonly Guid BitsPerSample = new("f2deb57f-40fa-4764-aa33-ed4f2d1ff669");
    static readonly Guid AllSamplesIndependent = new("c9173739-5e56-461c-b713-46fb995cb95f");
    static readonly Guid Video = new("73646976-0000-0010-8000-00AA00389B71");
    static readonly Guid Audio = new("73647561-0000-0010-8000-00AA00389B71");
    static readonly Guid H264 = new("34363248-0000-0010-8000-00AA00389B71");
    static readonly Guid Nv12 = new("3231564E-0000-0010-8000-00AA00389B71");
    static readonly Guid Aac = new("00001610-0000-0010-8000-00AA00389B71");
    static readonly Guid Pcm = new("00000001-0000-0010-8000-00AA00389B71");
    static readonly Guid DisableThrottling = new("08b845d8-2b74-4afe-9d53-be16d2d5ae4f");
    static readonly Guid ContainerType = new("150ff23f-4abc-478b-ac4f-e1916fba1cca");
    static readonly Guid Mpeg4Container = new("dc6cd05d-b9d0-40ef-bd35-fa622c1ab28a");
    static readonly Guid EnableVideoProcessing = new("fb394f3d-ccf1-42ee-bbb3-f9b845d5681d");

    [DllImport("mfplat.dll")] static extern int MFStartup(uint version, uint flags);
    [DllImport("mfplat.dll")] static extern int MFShutdown();
    [DllImport("mfplat.dll")] static extern int MFCreateAttributes(out IntPtr attributes, uint size);
    [DllImport("mfplat.dll")] static extern int MFCreateMediaType(out IntPtr type);
    [DllImport("mfplat.dll")] static extern int MFCreateSample(out IntPtr sample);
    [DllImport("mfplat.dll")] static extern int MFCreateMemoryBuffer(uint length, out IntPtr buffer);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)] static extern int MFCreateSinkWriterFromURL(string url, IntPtr byteStream, IntPtr attributes, out IntPtr writer);
    [DllImport("mfreadwrite.dll", CharSet = CharSet.Unicode)] static extern int MFCreateSourceReaderFromURL(string url, IntPtr attributes, out IntPtr reader);

    // ---- the slots used (IUnknown 0–2; IMFAttributes 3–32; IMFMediaType and IMFSample from 33) ----
    static void* Slot(IntPtr p, int i) => (*(void***)p)[i];
    static void Release(IntPtr p) { if (p != 0) ((delegate* unmanaged[Stdcall]<IntPtr, uint>)Slot(p, 2))(p); }
    static void Check(int hr, string what)
    {
        if (hr < 0) throw new InvalidOperationException($"Media Foundation: {what} failed (0x{hr:X8})");
    }

    static void SetU32(IntPtr a, Guid key, uint v) => Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint, int>)Slot(a, 21))(a, &key, v), "SetUINT32");
    static void SetU64(IntPtr a, Guid key, ulong v) => Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong, int>)Slot(a, 22))(a, &key, v), "SetUINT64");
    static void SetGuid(IntPtr a, Guid key, Guid v) => Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, Guid*, int>)Slot(a, 24))(a, &key, &v), "SetGUID");
    static ulong GetU64(IntPtr a, Guid key) { ulong v; Check(((delegate* unmanaged[Stdcall]<IntPtr, Guid*, ulong*, int>)Slot(a, 8))(a, &key, &v), "GetUINT64"); return v; }
    static bool TryGetU32(IntPtr a, Guid key, out uint v) { uint x; int hr = ((delegate* unmanaged[Stdcall]<IntPtr, Guid*, uint*, int>)Slot(a, 7))(a, &key, &x); v = x; return hr >= 0; }

    // IMFSample
    static void SetTime(IntPtr s, long t) => Check(((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Slot(s, 36))(s, t), "SetSampleTime");
    static void SetDuration(IntPtr s, long d) => Check(((delegate* unmanaged[Stdcall]<IntPtr, long, int>)Slot(s, 38))(s, d), "SetSampleDuration");
    static void AddBuffer(IntPtr s, IntPtr b) => Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, int>)Slot(s, 42))(s, b), "AddBuffer");
    static IntPtr Contiguous(IntPtr s) { IntPtr b; Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr*, int>)Slot(s, 41))(s, &b), "ConvertToContiguousBuffer"); return b; }

    // IMFMediaBuffer
    static byte* Lock(IntPtr b, out uint length) { byte* p; uint max, cur; Check(((delegate* unmanaged[Stdcall]<IntPtr, byte**, uint*, uint*, int>)Slot(b, 3))(b, &p, &max, &cur), "Lock"); length = cur; return p; }
    static void Unlock(IntPtr b) => Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(b, 4))(b), "Unlock");
    static void SetLength(IntPtr b, uint n) => Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, int>)Slot(b, 6))(b, n), "SetCurrentLength");

    // IMFSinkWriter
    static uint AddStream(IntPtr w, IntPtr type) { uint i; Check(((delegate* unmanaged[Stdcall]<IntPtr, IntPtr, uint*, int>)Slot(w, 3))(w, type, &i), "AddStream"); return i; }
    static void SetInput(IntPtr w, uint stream, IntPtr type, string what) => Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, IntPtr, int>)Slot(w, 4))(w, stream, type, 0), what);
    static void BeginWriting(IntPtr w) => Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(w, 5))(w), "BeginWriting");
    static void WriteSample(IntPtr w, uint stream, IntPtr s) => Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr, int>)Slot(w, 6))(w, stream, s), "WriteSample");
    static void Finish(IntPtr w) => Check(((delegate* unmanaged[Stdcall]<IntPtr, int>)Slot(w, 11))(w), "Finalize");

    static IntPtr NewType()
    {
        Check(MFCreateMediaType(out var t), "MFCreateMediaType");
        return t;
    }

    /// <summary>Encodes the masters to an MP4 at <paramref name="mp4"/>.</summary>
    public static void Encode(Mp4Source src, string mp4)
    {
        Check(MFStartup(MF_VERSION, 0), "MFStartup");
        IntPtr attrs = 0, writer = 0;
        var types = new List<IntPtr>();
        try
        {
            Check(MFCreateAttributes(out attrs, 2), "MFCreateAttributes");
            SetU32(attrs, DisableThrottling, 1);
            SetGuid(attrs, ContainerType, Mpeg4Container);
            if (File.Exists(mp4)) File.Delete(mp4);
            Check(MFCreateSinkWriterFromURL(Path.GetFullPath(mp4), 0, attrs, out writer), "MFCreateSinkWriterFromURL");

            ulong size = (ulong)src.Width << 32 | (uint)src.Height, rate = (ulong)src.Fps << 32 | 1u, square = 1UL << 32 | 1u;
            IntPtr outV = NewType(); types.Add(outV);
            SetGuid(outV, MajorType, Video); SetGuid(outV, Subtype, H264);
            SetU32(outV, AvgBitrate, (uint)Math.Clamp(src.Width * src.Height * src.Fps / 8 * 2, 1_000_000, 40_000_000));   // ≈ 0.25 bits a pixel
            SetU32(outV, InterlaceMode, 2);   // progressive
            SetU64(outV, FrameSize, size); SetU64(outV, FrameRate, rate); SetU64(outV, PixelAspect, square);
            SetU32(outV, Mpeg2Profile, 100);  // High
            uint video = AddStream(writer, outV);

            IntPtr inV = NewType(); types.Add(inV);
            SetGuid(inV, MajorType, Video); SetGuid(inV, Subtype, Nv12);
            SetU32(inV, InterlaceMode, 2);
            SetU64(inV, FrameSize, size); SetU64(inV, FrameRate, rate); SetU64(inV, PixelAspect, square);
            SetU32(inV, DefaultStride, (uint)src.Width);
            SetU32(inV, AllSamplesIndependent, 1);
            SetInput(writer, video, inV, "SetInputMediaType (NV12 pictures)");

            uint sound = uint.MaxValue;
            if (src.Pcm != null)
            {
                IntPtr outA = NewType(); types.Add(outA);
                SetGuid(outA, MajorType, Audio); SetGuid(outA, Subtype, Aac);
                SetU32(outA, BitsPerSample, 16); SetU32(outA, SamplesPerSecond, (uint)src.SampleRate); SetU32(outA, Channels, (uint)src.Channels);
                SetU32(outA, AvgBytesPerSecond, 24000);   // 192 kb/s
                sound = AddStream(writer, outA);
                IntPtr inA = NewType(); types.Add(inA);
                SetGuid(inA, MajorType, Audio); SetGuid(inA, Subtype, Pcm);
                SetU32(inA, BitsPerSample, 16); SetU32(inA, SamplesPerSecond, (uint)src.SampleRate); SetU32(inA, Channels, (uint)src.Channels);
                SetU32(inA, BlockAlignment, (uint)(2 * src.Channels)); SetU32(inA, AvgBytesPerSecond, (uint)(2 * src.Channels * src.SampleRate));
                SetInput(writer, sound, inA, "SetInputMediaType (16-bit PCM)");
            }
            BeginWriting(writer);

            int pictureBytes = src.Width * src.Height * 3 / 2;
            long soundAt = 0, soundFrames = src.Pcm == null ? 0 : src.Pcm.Length / src.Channels;
            const int Chunk = 4800;   // 100 ms at 48 kHz
            for (int f = 0; f < src.Frames; f++)
            {
                src.Read(f);
                Check(MFCreateMemoryBuffer((uint)pictureBytes, out var buf), "MFCreateMemoryBuffer");
                byte* p = Lock(buf, out _);
                src.ToNv12(new Span<byte>(p, pictureBytes), src.Width, src.Width);
                Unlock(buf); SetLength(buf, (uint)pictureBytes);
                WriteBuffer(writer, video, buf, src.Time100ns(f), src.Time100ns(f + 1) - src.Time100ns(f));

                // the sound up to the end of this picture, interleaved with it
                long until = src.Pcm == null ? 0 : Math.Min(soundFrames, (long)Math.Round((f + 1) * (double)src.SampleRate / src.Fps));
                if (f == src.Frames - 1) until = soundFrames;
                while (soundAt < until)
                {
                    int n = (int)Math.Min(Chunk, until - soundAt);
                    int bytes = n * src.Channels * 2;
                    Check(MFCreateMemoryBuffer((uint)bytes, out var ab), "MFCreateMemoryBuffer");
                    byte* q = Lock(ab, out _);
                    MemoryMarshal.AsBytes(src.Pcm.AsSpan((int)(soundAt * src.Channels), n * src.Channels)).CopyTo(new Span<byte>(q, bytes));
                    Unlock(ab); SetLength(ab, (uint)bytes);
                    WriteBuffer(writer, sound, ab, soundAt * 10_000_000 / src.SampleRate, (long)n * 10_000_000 / src.SampleRate);
                    soundAt += n;
                }
            }
            Finish(writer);
        }
        finally
        {
            foreach (var t in types) Release(t);
            Release(writer); Release(attrs);
            MFShutdown();
        }
    }

    static void WriteBuffer(IntPtr writer, uint stream, IntPtr buffer, long time, long duration)
    {
        IntPtr sample = 0;
        try
        {
            Check(MFCreateSample(out sample), "MFCreateSample");
            AddBuffer(sample, buffer);
            SetTime(sample, time); SetDuration(sample, duration);
            WriteSample(writer, stream, sample);
        }
        finally { Release(sample); Release(buffer); }
    }

    /// <summary>Decodes an MP4's pictures and keeps the luma plane of picture <paramref name="keep"/>: for the checks.</summary>
    public static (int frames, int width, int height, byte[] luma) Decode(string mp4, int keep)
    {
        Check(MFStartup(MF_VERSION, 0), "MFStartup");
        IntPtr attrs = 0, reader = 0, want = 0, have = 0;
        try
        {
            Check(MFCreateAttributes(out attrs, 1), "MFCreateAttributes");
            SetU32(attrs, EnableVideoProcessing, 1);
            Check(MFCreateSourceReaderFromURL(Path.GetFullPath(mp4), attrs, out reader), "MFCreateSourceReaderFromURL");
            Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, int, int>)Slot(reader, 4))(reader, AllStreams, 0), "SetStreamSelection");
            Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, int, int>)Slot(reader, 4))(reader, FirstVideoStream, 1), "SetStreamSelection");
            want = NewType();
            SetGuid(want, MajorType, Video); SetGuid(want, Subtype, Nv12);
            Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, uint*, IntPtr, int>)Slot(reader, 7))(reader, FirstVideoStream, null, want), "SetCurrentMediaType (NV12)");
            Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, IntPtr*, int>)Slot(reader, 6))(reader, FirstVideoStream, &have), "GetCurrentMediaType");
            ulong size = GetU64(have, FrameSize);
            int w = (int)(size >> 32), h = (int)(size & 0xFFFFFFFF);
            int stride = TryGetU32(have, DefaultStride, out uint s) && (int)s >= w ? (int)s : w;
            byte[] luma = null;
            int frames = 0;
            while (true)
            {
                uint index, flags; long time; IntPtr sample = 0;
                Check(((delegate* unmanaged[Stdcall]<IntPtr, uint, uint, uint*, uint*, long*, IntPtr*, int>)Slot(reader, 9))(reader, FirstVideoStream, 0, &index, &flags, &time, &sample), "ReadSample");
                if (sample != 0)
                {
                    if (frames == keep)
                    {
                        IntPtr b = Contiguous(sample);
                        byte* p = Lock(b, out uint length);
                        luma = new byte[w * h];
                        for (int y = 0; y < h && (long)y * stride + w <= length; y++) new ReadOnlySpan<byte>(p + y * stride, w).CopyTo(luma.AsSpan(y * w, w));
                        Unlock(b); Release(b);
                    }
                    frames++;
                    Release(sample);
                }
                if ((flags & EndOfStream) != 0) break;
            }
            return (frames, w, h, luma);
        }
        finally
        {
            Release(have); Release(want); Release(reader); Release(attrs);
            MFShutdown();
        }
    }
}
