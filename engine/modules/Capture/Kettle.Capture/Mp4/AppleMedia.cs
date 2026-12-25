using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using System.Runtime.Versioning;

namespace Kettle.Capture;

/// <summary>
/// H.264 and AAC in MP4 on macOS and iOS through the system's own encoders: VideoToolbox compresses the pictures,
/// AudioToolbox's converter the sound, and <see cref="Mp4Writer"/> puts the samples in a file. All C APIs, called
/// directly; the callbacks are plain unmanaged functions. A VideoToolbox decompression session decodes for the checks.
/// </summary>
[SupportedOSPlatform("macos")]
[SupportedOSPlatform("ios")]
static unsafe class AppleMedia
{
    const string CF = "/System/Library/Frameworks/CoreFoundation.framework/CoreFoundation";
    const string CM = "/System/Library/Frameworks/CoreMedia.framework/CoreMedia";
    const string CV = "/System/Library/Frameworks/CoreVideo.framework/CoreVideo";
    const string VT = "/System/Library/Frameworks/VideoToolbox.framework/VideoToolbox";
    const string AT = "/System/Library/Frameworks/AudioToolbox.framework/AudioToolbox";

    [StructLayout(LayoutKind.Sequential)]
    struct CMTime { public long Value; public int Timescale; public uint Flags; public long Epoch; }
    static CMTime Time(long value, int scale) => new() { Value = value, Timescale = scale, Flags = 1 };

    [StructLayout(LayoutKind.Sequential)]
    struct StreamDescription
    {
        public double SampleRate; public uint FormatId, FormatFlags, BytesPerPacket, FramesPerPacket, BytesPerFrame, ChannelsPerFrame, BitsPerChannel, Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    struct BufferList { public uint Buffers; public uint Channels; public uint ByteSize; public void* Data; }   // one buffer (mNumberBuffers, then an AudioBuffer)

    [StructLayout(LayoutKind.Sequential)]
    struct PacketDescription { public long StartOffset; public uint VariableFramesInPacket; public uint DataByteSize; }

    [StructLayout(LayoutKind.Sequential)]
    struct DecodeCallback { public delegate* unmanaged<void*, void*, int, uint, IntPtr, CMTime, CMTime, void> Callback; public void* RefCon; }

    [DllImport(CF)] static extern void CFRelease(IntPtr p);
    [DllImport(CF)] static extern IntPtr CFNumberCreate(IntPtr alloc, int type, void* value);
    [DllImport(CF)] static extern long CFArrayGetCount(IntPtr array);
    [DllImport(CF)] static extern IntPtr CFArrayGetValueAtIndex(IntPtr array, long index);
    [DllImport(CF)] static extern IntPtr CFDictionaryGetValue(IntPtr dict, IntPtr key);

    [DllImport(CM)] static extern IntPtr CMSampleBufferGetDataBuffer(IntPtr sample);
    [DllImport(CM)] static extern IntPtr CMSampleBufferGetFormatDescription(IntPtr sample);
    [DllImport(CM)] static extern IntPtr CMSampleBufferGetSampleAttachmentsArray(IntPtr sample, byte create);
    [DllImport(CM)] static extern nuint CMBlockBufferGetDataLength(IntPtr block);
    [DllImport(CM)] static extern int CMBlockBufferCopyDataBytes(IntPtr block, nuint offset, nuint length, void* destination);
    [DllImport(CM)] static extern int CMVideoFormatDescriptionGetH264ParameterSetAtIndex(IntPtr desc, nuint index, byte** set, nuint* size, nuint* count, int* nalHeaderLength);
    [DllImport(CM)] static extern int CMVideoFormatDescriptionCreateFromH264ParameterSets(IntPtr alloc, nuint count, byte** sets, nuint* sizes, int nalHeaderLength, IntPtr* desc);
    [DllImport(CM)] static extern int CMBlockBufferCreateWithMemoryBlock(IntPtr alloc, void* memory, nuint length, IntPtr blockAllocator, IntPtr customSource, nuint offset, nuint dataLength, uint flags, IntPtr* block);
    [DllImport(CM)] static extern int CMSampleBufferCreateReady(IntPtr alloc, IntPtr block, IntPtr desc, long samples, long timings, void* timing, long sizes, nuint* size, IntPtr* sample);

    [DllImport(CV)] static extern int CVPixelBufferCreate(IntPtr alloc, nuint width, nuint height, uint format, IntPtr attributes, IntPtr* buffer);
    [DllImport(CV)] static extern int CVPixelBufferLockBaseAddress(IntPtr buffer, ulong flags);
    [DllImport(CV)] static extern int CVPixelBufferUnlockBaseAddress(IntPtr buffer, ulong flags);
    [DllImport(CV)] static extern byte* CVPixelBufferGetBaseAddressOfPlane(IntPtr buffer, nuint plane);
    [DllImport(CV)] static extern nuint CVPixelBufferGetBytesPerRowOfPlane(IntPtr buffer, nuint plane);
    [DllImport(CV)] static extern nuint CVPixelBufferGetWidthOfPlane(IntPtr buffer, nuint plane);
    [DllImport(CV)] static extern nuint CVPixelBufferGetHeightOfPlane(IntPtr buffer, nuint plane);

    [DllImport(VT)] static extern int VTCompressionSessionCreate(IntPtr alloc, int width, int height, uint codec, IntPtr encoderSpec, IntPtr sourceAttributes, IntPtr dataAlloc,
        delegate* unmanaged<void*, void*, int, uint, IntPtr, void> callback, void* refCon, IntPtr* session);
    [DllImport(VT)] static extern int VTSessionSetProperty(IntPtr session, IntPtr key, IntPtr value);
    [DllImport(VT)] static extern int VTCompressionSessionPrepareToEncodeFrames(IntPtr session);
    [DllImport(VT)] static extern int VTCompressionSessionEncodeFrame(IntPtr session, IntPtr image, CMTime pts, CMTime duration, IntPtr frameProperties, void* frameRefCon, uint* infoFlags);
    [DllImport(VT)] static extern int VTCompressionSessionCompleteFrames(IntPtr session, CMTime until);
    [DllImport(VT)] static extern void VTCompressionSessionInvalidate(IntPtr session);
    [DllImport(VT)] static extern int VTDecompressionSessionCreate(IntPtr alloc, IntPtr desc, IntPtr decoderSpec, IntPtr imageAttributes, DecodeCallback* callback, IntPtr* session);
    [DllImport(VT)] static extern int VTDecompressionSessionDecodeFrame(IntPtr session, IntPtr sample, uint flags, void* frameRefCon, uint* infoFlags);
    [DllImport(VT)] static extern int VTDecompressionSessionWaitForAsynchronousFrames(IntPtr session);
    [DllImport(VT)] static extern void VTDecompressionSessionInvalidate(IntPtr session);

    [DllImport(AT)] static extern int AudioConverterNew(StreamDescription* source, StreamDescription* destination, IntPtr* converter);
    [DllImport(AT)] static extern int AudioConverterDispose(IntPtr converter);
    [DllImport(AT)] static extern int AudioConverterSetProperty(IntPtr converter, uint id, uint size, void* data);
    [DllImport(AT)] static extern int AudioConverterGetProperty(IntPtr converter, uint id, uint* size, void* data);
    [DllImport(AT)] static extern int AudioConverterFillComplexBuffer(IntPtr converter, delegate* unmanaged<IntPtr, uint*, BufferList*, PacketDescription**, void*, int> input,
        void* userData, uint* packets, BufferList* output, PacketDescription* descriptions);

    static IntPtr Symbol(string library, string name) => *(IntPtr*)NativeLibrary.GetExport(NativeLibrary.Load(library), name);
    static void Check(int status, string what)
    {
        if (status != 0) throw new InvalidOperationException($"{what} failed (OSStatus {status})");
    }
    static uint FourCC(string s) => (uint)s[0] << 24 | (uint)s[1] << 16 | (uint)s[2] << 8 | s[3];

    /// <summary>What the encoder callback writes into (one encode at a time per state).</summary>
    sealed class EncodeState
    {
        public Mp4Writer Writer;
        public bool Configured;
        public Exception Failed;
        public IntPtr NotSync, True;
        public List<byte[]> Sound;   // AAC access units, 1024 samples a channel
        public int SoundIndex, SampleRate, Fps, Pictures;
        public byte[] Scratch = new byte[1 << 16];
    }

    public static void Encode(Mp4Source src, string mp4)
    {
        // the sound first (small): its access units interleave with the pictures as they come out
        var st = new EncodeState { Fps = src.Fps, SampleRate = src.SampleRate };
        int priming = 0;
        if (src.Pcm != null) st.Sound = EncodeAac(src, out priming);
        using var writer = new Mp4Writer(mp4, src.Width, src.Height, src.Fps, src.SampleRate, src.Channels);
        st.Writer = writer;
        if (src.Pcm != null) writer.AudioConfig(AudioSpecificConfig(src.SampleRate, src.Channels), priming);
        st.NotSync = Symbol(CM, "kCMSampleAttachmentKey_NotSync");
        st.True = Symbol(CF, "kCFBooleanTrue");

        var handle = GCHandle.Alloc(st);
        IntPtr session = 0, pixels = 0;
        try
        {
            Check(VTCompressionSessionCreate(0, src.Width, src.Height, FourCC("avc1"), 0, 0, 0, &Encoded, (void*)GCHandle.ToIntPtr(handle), &session), "VTCompressionSessionCreate");
            Check(VTSessionSetProperty(session, Symbol(VT, "kVTCompressionPropertyKey_AllowFrameReordering"), Symbol(CF, "kCFBooleanFalse")), "no frame reordering");
            Check(VTSessionSetProperty(session, Symbol(VT, "kVTCompressionPropertyKey_RealTime"), Symbol(CF, "kCFBooleanFalse")), "not real time");
            VTSessionSetProperty(session, Symbol(VT, "kVTCompressionPropertyKey_ProfileLevel"), Symbol(VT, "kVTProfileLevel_H264_High_AutoLevel"));
            SetNumber(session, Symbol(VT, "kVTCompressionPropertyKey_AverageBitRate"), Math.Clamp(src.Width * src.Height * src.Fps / 4, 1_000_000, 40_000_000));
            SetNumber(session, Symbol(VT, "kVTCompressionPropertyKey_MaxKeyFrameInterval"), src.Fps * 2);
            Check(VTCompressionSessionPrepareToEncodeFrames(session), "VTCompressionSessionPrepareToEncodeFrames");

            Check(CVPixelBufferCreate(0, (nuint)src.Width, (nuint)src.Height, FourCC("420v"), 0, &pixels), "CVPixelBufferCreate");
            for (int f = 0; f < src.Frames; f++)
            {
                src.Read(f);
                // the encoder holds the buffer until it's done with it: a new one a picture keeps them apart
                if (f > 0) { CFRelease(pixels); pixels = 0; Check(CVPixelBufferCreate(0, (nuint)src.Width, (nuint)src.Height, FourCC("420v"), 0, &pixels), "CVPixelBufferCreate"); }
                Check(CVPixelBufferLockBaseAddress(pixels, 0), "CVPixelBufferLockBaseAddress");
                int yStride = (int)CVPixelBufferGetBytesPerRowOfPlane(pixels, 0), uvStride = (int)CVPixelBufferGetBytesPerRowOfPlane(pixels, 1);
                byte* y = CVPixelBufferGetBaseAddressOfPlane(pixels, 0), uv = CVPixelBufferGetBaseAddressOfPlane(pixels, 1);
                FillNv12(src, y, yStride, uv, uvStride);
                CVPixelBufferUnlockBaseAddress(pixels, 0);
                uint flags;
                Check(VTCompressionSessionEncodeFrame(session, pixels, Time(f, src.Fps), Time(1, src.Fps), 0, null, &flags), "VTCompressionSessionEncodeFrame");
                if (st.Failed != null) throw st.Failed;
            }
            Check(VTCompressionSessionCompleteFrames(session, default), "VTCompressionSessionCompleteFrames");
            if (st.Failed != null) throw st.Failed;
            if (st.Pictures != src.Frames) throw new InvalidOperationException($"VideoToolbox gave {st.Pictures} pictures for {src.Frames}");
            if (st.Sound != null) while (st.SoundIndex < st.Sound.Count) writer.Audio(st.Sound[st.SoundIndex++]);
            writer.Finish();
        }
        finally
        {
            if (pixels != 0) CFRelease(pixels);
            if (session != 0) { VTCompressionSessionInvalidate(session); CFRelease(session); }
            handle.Free();
        }
    }

    static void FillNv12(Mp4Source src, byte* y, int yStride, byte* uv, int uvStride)
    {
        int w = src.Width, h = src.Height, cw = w / 2, ch = h / 2, u0 = w * h, v0 = u0 + cw * ch;
        var p = src.I420;
        for (int r = 0; r < h; r++) p.AsSpan(r * w, w).CopyTo(new Span<byte>(y + r * yStride, w));
        for (int r = 0; r < ch; r++)
        {
            byte* row = uv + r * uvStride;
            for (int x = 0; x < cw; x++) { row[2 * x] = p[u0 + r * cw + x]; row[2 * x + 1] = p[v0 + r * cw + x]; }
        }
    }

    static void SetNumber(IntPtr session, IntPtr key, int value)
    {
        IntPtr n = CFNumberCreate(0, 3, &value);   // kCFNumberSInt32Type
        try { VTSessionSetProperty(session, key, n); } finally { CFRelease(n); }
    }

    [UnmanagedCallersOnly]
    static void Encoded(void* refCon, void* frameRefCon, int status, uint infoFlags, IntPtr sample)
    {
        var st = (EncodeState)GCHandle.FromIntPtr((IntPtr)refCon).Target!;
        try
        {
            if (status != 0) throw new InvalidOperationException($"VideoToolbox encoding failed (OSStatus {status})");
            if (sample == 0) throw new InvalidOperationException("VideoToolbox dropped a picture");
            if (!st.Configured)
            {
                var desc = CMSampleBufferGetFormatDescription(sample);
                nuint count = 0; int nal = 0; byte* set; nuint size;
                Check(CMVideoFormatDescriptionGetH264ParameterSetAtIndex(desc, 0, &set, &size, &count, &nal), "H.264 parameter sets");
                var sets = new List<byte[]>();
                for (nuint i = 0; i < count; i++)
                {
                    Check(CMVideoFormatDescriptionGetH264ParameterSetAtIndex(desc, i, &set, &size, null, null), "H.264 parameter set");
                    sets.Add(new ReadOnlySpan<byte>(set, (int)size).ToArray());
                }
                st.Writer.VideoConfig(sets.Where(s => (s[0] & 31) == 7).ToList(), sets.Where(s => (s[0] & 31) == 8).ToList(), nal);
                st.Configured = true;
            }
            bool key = true;
            IntPtr attachments = CMSampleBufferGetSampleAttachmentsArray(sample, 0);
            if (attachments != 0 && CFArrayGetCount(attachments) > 0)
            {
                IntPtr notSync = CFDictionaryGetValue(CFArrayGetValueAtIndex(attachments, 0), st.NotSync);
                key = notSync == 0 || notSync != st.True;
            }
            IntPtr block = CMSampleBufferGetDataBuffer(sample);
            int length = (int)CMBlockBufferGetDataLength(block);
            if (st.Scratch.Length < length) st.Scratch = new byte[length * 2];
            fixed (byte* d = st.Scratch) Check(CMBlockBufferCopyDataBytes(block, 0, (nuint)length, d), "CMBlockBufferCopyDataBytes");
            st.Writer.Video(st.Scratch.AsSpan(0, length), key);
            st.Pictures++;
            // the sound up to the end of this picture
            if (st.Sound != null)
            {
                long until = (long)st.Pictures * st.SampleRate / st.Fps;
                while (st.SoundIndex < st.Sound.Count && (long)st.SoundIndex * 1024 < until) st.Writer.Audio(st.Sound[st.SoundIndex++]);
            }
        }
        catch (Exception e) { st.Failed ??= e; }
    }

    // ---- AAC ----

    sealed class PcmState { public short[] Pcm; public int Channels; public long At; public GCHandle Pin; }

    static List<byte[]> EncodeAac(Mp4Source src, out int priming)
    {
        var input = new StreamDescription
        {
            SampleRate = src.SampleRate, FormatId = FourCC("lpcm"), FormatFlags = 0x4 | 0x8,   // signed integer, packed
            BytesPerPacket = (uint)(2 * src.Channels), FramesPerPacket = 1, BytesPerFrame = (uint)(2 * src.Channels),
            ChannelsPerFrame = (uint)src.Channels, BitsPerChannel = 16,
        };
        var output = new StreamDescription { SampleRate = src.SampleRate, FormatId = FourCC("aac "), FormatFlags = 2, FramesPerPacket = 1024, ChannelsPerFrame = (uint)src.Channels };
        IntPtr conv;
        Check(AudioConverterNew(&input, &output, &conv), "AudioConverterNew (AAC)");
        var st = new PcmState { Pcm = src.Pcm, Channels = src.Channels, Pin = GCHandle.Alloc(src.Pcm, GCHandleType.Pinned) };
        var handle = GCHandle.Alloc(st);
        try
        {
            uint rate = 192000;
            AudioConverterSetProperty(conv, FourCC("brat"), 4, &rate);
            var units = new List<byte[]>();
            var buffer = new byte[8192];
            fixed (byte* b = buffer)
                while (true)
                {
                    uint packets = 1;
                    var list = new BufferList { Buffers = 1, Channels = (uint)src.Channels, ByteSize = (uint)buffer.Length, Data = b };
                    PacketDescription d;
                    int status = AudioConverterFillComplexBuffer(conv, &Pcm, (void*)GCHandle.ToIntPtr(handle), &packets, &list, &d);
                    if (status != 0 && status != 1) throw new InvalidOperationException($"AudioConverterFillComplexBuffer failed (OSStatus {status})");
                    if (packets == 0) break;
                    units.Add(buffer.AsSpan(0, (int)list.ByteSize).ToArray());
                }
            // leading frames the encoder added (an edit list cuts them)
            long* prime = stackalloc long[1];   // AudioConverterPrimeInfo: leadingFrames, trailingFrames (two UInt32)
            uint size = 8;
            priming = AudioConverterGetProperty(conv, FourCC("prim"), &size, prime) == 0 ? (int)(uint)(*prime & 0xFFFFFFFF) : 2112;
            return units;
        }
        finally
        {
            handle.Free(); st.Pin.Free();
            AudioConverterDispose(conv);
        }
    }

    [UnmanagedCallersOnly]
    static int Pcm(IntPtr converter, uint* packets, BufferList* data, PacketDescription** descriptions, void* user)
    {
        var st = (PcmState)GCHandle.FromIntPtr((IntPtr)user).Target!;
        long frames = st.Pcm.Length / st.Channels;
        uint n = (uint)Math.Min(*packets, Math.Max(0, frames - st.At));
        if (descriptions != null) *descriptions = null;
        data->Buffers = 1;
        data->Channels = (uint)st.Channels;
        data->ByteSize = n * (uint)(2 * st.Channels);
        data->Data = (byte*)st.Pin.AddrOfPinnedObject() + st.At * 2 * st.Channels;
        st.At += n;
        *packets = n;   // none left: the end (the encoder flushes)
        return 0;
    }

    /// <summary>AAC-LC's two-byte AudioSpecificConfig.</summary>
    static byte[] AudioSpecificConfig(int rate, int channels)
    {
        int[] rates = [96000, 88200, 64000, 48000, 44100, 32000, 24000, 22050, 16000, 12000, 11025, 8000, 7350];
        int i = Array.IndexOf(rates, rate);
        if (i < 0) throw new InvalidOperationException($"AAC takes no {rate} Hz sound");
        return [(byte)(2 << 3 | i >> 1), (byte)((i & 1) << 7 | channels << 3)];
    }

    // ---- decoding (checks) ----

    sealed class DecodeState { public int Keep, Frames; public byte[] Luma; public int Width, Height; public int Status; }

    public static (int frames, int width, int height, byte[] luma) Decode(string mp4, int keep)
    {
        var file = Mp4File.Read(mp4);
        var t = file.Video ?? throw new InvalidOperationException($"{mp4}: no video track");
        if (t.AvcC == null) throw new InvalidOperationException($"{mp4}: no H.264 configuration");
        var (sps, pps, lengthSize) = Mp4File.ParameterSets(t.AvcC);
        var sets = sps.Concat(pps).ToList();
        var pins = sets.Select(s => GCHandle.Alloc(s, GCHandleType.Pinned)).ToList();
        IntPtr desc = 0, session = 0;
        var st = new DecodeState { Keep = keep };
        var handle = GCHandle.Alloc(st);
        try
        {
            byte** pointers = stackalloc byte*[sets.Count];
            nuint* sizes = stackalloc nuint[sets.Count];
            for (int i = 0; i < sets.Count; i++) { pointers[i] = (byte*)pins[i].AddrOfPinnedObject(); sizes[i] = (nuint)sets[i].Length; }
            Check(CMVideoFormatDescriptionCreateFromH264ParameterSets(0, (nuint)sets.Count, pointers, sizes, lengthSize, &desc), "CMVideoFormatDescriptionCreateFromH264ParameterSets");
            var callback = new DecodeCallback { Callback = &Decoded, RefCon = (void*)GCHandle.ToIntPtr(handle) };
            Check(VTDecompressionSessionCreate(0, desc, 0, 0, &callback, &session), "VTDecompressionSessionCreate");
            IntPtr nullAllocator = Symbol(CF, "kCFAllocatorNull");
            using var s = File.OpenRead(mp4);
            for (int i = 0; i < t.Samples; i++)
            {
                var data = new byte[t.Sizes[i]];
                s.Position = t.Offsets[i];
                s.ReadExactly(data);
                fixed (byte* d = data)
                {
                    IntPtr block = 0, sample = 0;
                    try
                    {
                        Check(CMBlockBufferCreateWithMemoryBlock(0, d, (nuint)data.Length, nullAllocator, 0, 0, (nuint)data.Length, 0, &block), "CMBlockBufferCreateWithMemoryBlock");
                        nuint size = (nuint)data.Length;
                        Check(CMSampleBufferCreateReady(0, block, desc, 1, 0, null, 1, &size, &sample), "CMSampleBufferCreateReady");
                        uint flags;
                        Check(VTDecompressionSessionDecodeFrame(session, sample, 0, null, &flags), "VTDecompressionSessionDecodeFrame");
                        Check(VTDecompressionSessionWaitForAsynchronousFrames(session), "VTDecompressionSessionWaitForAsynchronousFrames");
                    }
                    finally
                    {
                        if (sample != 0) CFRelease(sample);
                        if (block != 0) CFRelease(block);
                    }
                }
            }
            if (st.Status != 0) throw new InvalidOperationException($"VideoToolbox decoding failed (OSStatus {st.Status})");
            return (st.Frames, st.Width, st.Height, st.Luma);
        }
        finally
        {
            if (session != 0) { VTDecompressionSessionInvalidate(session); CFRelease(session); }
            if (desc != 0) CFRelease(desc);
            foreach (var p in pins) p.Free();
            handle.Free();
        }
    }

    [UnmanagedCallersOnly]
    static void Decoded(void* refCon, void* frameRefCon, int status, uint infoFlags, IntPtr image, CMTime pts, CMTime duration)
    {
        var st = (DecodeState)GCHandle.FromIntPtr((IntPtr)refCon).Target!;
        if (status != 0) { st.Status = status; return; }
        if (image == 0) return;
        if (st.Frames == st.Keep)
        {
            CVPixelBufferLockBaseAddress(image, 1);   // read only
            int w = (int)CVPixelBufferGetWidthOfPlane(image, 0), h = (int)CVPixelBufferGetHeightOfPlane(image, 0), stride = (int)CVPixelBufferGetBytesPerRowOfPlane(image, 0);
            byte* y = CVPixelBufferGetBaseAddressOfPlane(image, 0);
            st.Luma = new byte[w * h]; st.Width = w; st.Height = h;
            for (int r = 0; r < h; r++) new ReadOnlySpan<byte>(y + r * stride, w).CopyTo(st.Luma.AsSpan(r * w, w));
            CVPixelBufferUnlockBaseAddress(image, 1);
        }
        st.Frames++;
    }
}
