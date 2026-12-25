using System.Buffers.Binary;
using System.Text;

namespace Kettle.Capture;

/// <summary>
/// Writes an MP4 from encoded samples: one H.264 track (length-prefixed NAL units, an avcC from its SPS and PPS) and
/// optionally one AAC track (raw access units, an esds from the AudioSpecificConfig). Samples go straight into mdat
/// as they come; the index (moov) follows at the end. For encoders that give samples, not files (Apple's).
/// Box layouts from ISO/IEC 14496-12, -14 and -15.
/// </summary>
public sealed class Mp4Writer : IDisposable
{
    readonly FileStream file;
    readonly long mdatAt;
    readonly int width, height, fps, sampleRate, channels;
    readonly List<uint> videoSizes = new(), audioSizes = new();
    readonly List<long> videoOffsets = new(), audioOffsets = new();
    readonly List<int> sync = new();
    byte[] avcC, asc;
    int audioPriming;
    bool done;

    public Mp4Writer(string path, int width, int height, int fps, int sampleRate = 0, int channels = 0)
    {
        this.width = width; this.height = height; this.fps = fps; this.sampleRate = sampleRate; this.channels = channels;
        file = new FileStream(path, FileMode.Create, FileAccess.ReadWrite, FileShare.Read, 1 << 20);
        var w = new BoxWriter();
        w.Begin("ftyp"); w.Ascii("isom"); w.U32(512); w.Ascii("isom"); w.Ascii("iso2"); w.Ascii("avc1"); w.Ascii("mp41"); w.End();
        file.Write(w.Bytes);
        mdatAt = file.Position;
        // a 64-bit mdat header, its size filled in at the end
        Span<byte> h = stackalloc byte[16];
        BinaryPrimitives.WriteUInt32BigEndian(h, 1); "mdat"u8.CopyTo(h[4..]);
        file.Write(h);
    }

    /// <summary>The H.264 parameter sets (raw NAL units, no start codes) and the length prefix size of the samples.</summary>
    public void VideoConfig(IReadOnlyList<byte[]> sps, IReadOnlyList<byte[]> pps, int lengthSize = 4)
    {
        var a = new List<byte> { 1, sps[0][1], sps[0][2], sps[0][3], (byte)(0xFC | (lengthSize - 1)), (byte)(0xE0 | sps.Count) };
        foreach (var s in sps) { a.Add((byte)(s.Length >> 8)); a.Add((byte)s.Length); a.AddRange(s); }
        a.Add((byte)pps.Count);
        foreach (var p in pps) { a.Add((byte)(p.Length >> 8)); a.Add((byte)p.Length); a.AddRange(p); }
        avcC = a.ToArray();
    }

    /// <summary>AAC's AudioSpecificConfig, and how many priming samples the encoder put first (cut by an edit list).</summary>
    public void AudioConfig(byte[] audioSpecificConfig, int primingSamples)
    {
        asc = audioSpecificConfig; audioPriming = primingSamples;
    }

    /// <summary>One picture, in decode order (no reordering), as length-prefixed NAL units.</summary>
    public void Video(ReadOnlySpan<byte> sample, bool key)
    {
        videoOffsets.Add(file.Position); videoSizes.Add((uint)sample.Length);
        if (key) sync.Add(videoSizes.Count);
        file.Write(sample);
    }

    /// <summary>One AAC access unit (1024 samples a channel).</summary>
    public void Audio(ReadOnlySpan<byte> accessUnit)
    {
        audioOffsets.Add(file.Position); audioSizes.Add((uint)accessUnit.Length);
        file.Write(accessUnit);
    }

    public void Finish()
    {
        if (done) return;
        done = true;
        if (avcC == null) throw new InvalidOperationException("no H.264 configuration (VideoConfig) before finishing");
        long end = file.Position;
        file.Position = mdatAt + 8;
        Span<byte> size = stackalloc byte[8];
        BinaryPrimitives.WriteUInt64BigEndian(size, (ulong)(end - mdatAt));
        file.Write(size);
        file.Position = end;
        file.Write(Moov());
        file.Flush();
    }

    byte[] Moov()
    {
        const uint movieScale = 1000;
        ulong videoDuration = (ulong)videoSizes.Count;   // in 1/fps
        bool sound = asc != null && audioSizes.Count > 0;
        ulong audioMedia = sound ? (ulong)audioSizes.Count * 1024 : 0;
        ulong audioShown = sound ? audioMedia - (ulong)Math.Min(audioPriming, (long)audioMedia) : 0;
        ulong movieDuration = Math.Max(videoDuration * movieScale / (ulong)fps, sound ? audioShown * movieScale / (ulong)sampleRate : 0);

        var w = new BoxWriter();
        w.Begin("moov");
        w.Full("mvhd", 0, 0); w.U32(0); w.U32(0); w.U32(movieScale); w.U32((uint)movieDuration);
        w.U32(0x00010000); w.U16(0x0100); w.Zero(10); Matrix(w); w.Zero(24); w.U32(sound ? 3u : 2u); w.End();

        // the pictures
        w.Begin("trak");
        w.Full("tkhd", 0, 3); w.U32(0); w.U32(0); w.U32(1); w.U32(0); w.U32((uint)(videoDuration * movieScale / (ulong)fps));
        w.Zero(8); w.U16(0); w.U16(0); w.U16(0); w.U16(0); Matrix(w); w.U32((uint)width << 16); w.U32((uint)height << 16); w.End();
        w.Begin("mdia");
        w.Full("mdhd", 0, 0); w.U32(0); w.U32(0); w.U32((uint)fps); w.U32((uint)videoDuration); w.U16(0x55C4); w.U16(0); w.End();
        Handler(w, "vide", "Kettle video");
        w.Begin("minf");
        w.Full("vmhd", 0, 1); w.Zero(8); w.End();
        DataInfo(w);
        w.Begin("stbl");
        w.Full("stsd", 0, 0); w.U32(1);
        w.Begin("avc1"); w.Zero(6); w.U16(1); w.Zero(16); w.U16((ushort)width); w.U16((ushort)height);
        w.U32(0x00480000); w.U32(0x00480000); w.U32(0); w.U16(1); w.Zero(32); w.U16(0x18); w.U16(0xFFFF);
        w.Begin("avcC"); w.Raw(avcC); w.End();
        w.End(); w.End();
        w.Full("stts", 0, 0); w.U32(1); w.U32((uint)videoSizes.Count); w.U32(1); w.End();
        if (sync.Count < videoSizes.Count) { w.Full("stss", 0, 0); w.U32((uint)sync.Count); foreach (var s in sync) w.U32((uint)s); w.End(); }
        SampleSizes(w, videoSizes); Chunks(w, videoOffsets);
        w.End(); w.End(); w.End(); w.End();

        if (sound)
        {
            w.Begin("trak");
            w.Full("tkhd", 0, 3); w.U32(0); w.U32(0); w.U32(2); w.U32(0); w.U32((uint)(audioShown * movieScale / (ulong)sampleRate));
            w.Zero(8); w.U16(0); w.U16(1); w.U16(0x0100); w.U16(0); Matrix(w); w.U32(0); w.U32(0); w.End();
            if (audioPriming > 0)
            {
                // the encoder's priming samples aren't shown: the edit starts after them
                w.Begin("edts"); w.Full("elst", 0, 0); w.U32(1);
                w.U32((uint)(audioShown * movieScale / (ulong)sampleRate)); w.U32((uint)audioPriming); w.U32(0x00010000);
                w.End(); w.End();
            }
            w.Begin("mdia");
            w.Full("mdhd", 0, 0); w.U32(0); w.U32(0); w.U32((uint)sampleRate); w.U32((uint)audioMedia); w.U16(0x55C4); w.U16(0); w.End();
            Handler(w, "soun", "Kettle sound");
            w.Begin("minf");
            w.Full("smhd", 0, 0); w.U32(0); w.End();
            DataInfo(w);
            w.Begin("stbl");
            w.Full("stsd", 0, 0); w.U32(1);
            w.Begin("mp4a"); w.Zero(6); w.U16(1); w.Zero(8); w.U16((ushort)channels); w.U16(16); w.U32(0); w.U32((uint)sampleRate << 16);
            Esds(w);
            w.End(); w.End();
            w.Full("stts", 0, 0); w.U32(1); w.U32((uint)audioSizes.Count); w.U32(1024); w.End();
            SampleSizes(w, audioSizes); Chunks(w, audioOffsets);
            w.End(); w.End(); w.End(); w.End();
        }
        w.End();
        return w.Bytes;
    }

    void Esds(BoxWriter w)
    {
        // ES_Descriptor → DecoderConfigDescriptor (AAC, audio stream) → DecoderSpecificInfo (the ASC); SLConfig
        w.Full("esds", 0, 0);
        int dsi = asc.Length, dcd = 13 + 5 + dsi, es = 3 + 5 + dcd + 5 + 1;
        w.U8(0x03); Length(w, es); w.U16(2); w.U8(0);
        w.U8(0x04); Length(w, dcd); w.U8(0x40); w.U8(0x15); w.U8(0); w.U16(0); w.U32(128000); w.U32(128000);
        w.U8(0x05); Length(w, dsi); w.Raw(asc);
        w.U8(0x06); Length(w, 1); w.U8(0x02);
        w.End();
    }

    static void Length(BoxWriter w, int n) { w.U8((byte)(0x80 | (n >> 21 & 0x7F))); w.U8((byte)(0x80 | (n >> 14 & 0x7F))); w.U8((byte)(0x80 | (n >> 7 & 0x7F))); w.U8((byte)(n & 0x7F)); }

    static void Matrix(BoxWriter w) { w.U32(0x00010000); w.U32(0); w.U32(0); w.U32(0); w.U32(0x00010000); w.U32(0); w.U32(0); w.U32(0); w.U32(0x40000000); }

    static void Handler(BoxWriter w, string type, string name)
    {
        w.Full("hdlr", 0, 0); w.U32(0); w.Ascii(type); w.Zero(12); w.Raw(Encoding.ASCII.GetBytes(name)); w.U8(0); w.End();
    }

    static void DataInfo(BoxWriter w)
    {
        w.Begin("dinf"); w.Full("dref", 0, 0); w.U32(1); w.Full("url ", 0, 1); w.End(); w.End(); w.End();
    }

    static void SampleSizes(BoxWriter w, List<uint> sizes)
    {
        w.Full("stsz", 0, 0); w.U32(0); w.U32((uint)sizes.Count); foreach (var s in sizes) w.U32(s); w.End();
    }

    /// <summary>A chunk a sample (samples of the two tracks interleave as they came).</summary>
    static void Chunks(BoxWriter w, List<long> offsets)
    {
        w.Full("stsc", 0, 0); w.U32(1); w.U32(1); w.U32(1); w.U32(1); w.End();
        bool wide = offsets.Count > 0 && offsets[^1] > uint.MaxValue;
        w.Full(wide ? "co64" : "stco", 0, 0); w.U32((uint)offsets.Count);
        foreach (var o in offsets) { if (wide) w.U64((ulong)o); else w.U32((uint)o); }
        w.End();
    }

    public void Dispose()
    {
        file.Dispose();
    }

    /// <summary>Big-endian boxes, nested by Begin/End (sizes patched on End).</summary>
    sealed class BoxWriter
    {
        readonly MemoryStream m = new();
        readonly Stack<long> open = new();
        public byte[] Bytes => m.ToArray();
        public void Begin(string type) { open.Push(m.Position); U32(0); Ascii(type); }
        public void Full(string type, byte version, uint flags) { Begin(type); U32((uint)version << 24 | flags); }
        public void End()
        {
            long at = open.Pop(), end = m.Position;
            m.Position = at; U32((uint)(end - at)); m.Position = end;
        }
        public void U8(byte v) => m.WriteByte(v);
        public void U16(ushort v) { Span<byte> b = stackalloc byte[2]; BinaryPrimitives.WriteUInt16BigEndian(b, v); m.Write(b); }
        public void U32(uint v) { Span<byte> b = stackalloc byte[4]; BinaryPrimitives.WriteUInt32BigEndian(b, v); m.Write(b); }
        public void U64(ulong v) { Span<byte> b = stackalloc byte[8]; BinaryPrimitives.WriteUInt64BigEndian(b, v); m.Write(b); }
        public void Ascii(string s) => m.Write(Encoding.ASCII.GetBytes(s));
        public void Raw(ReadOnlySpan<byte> b) => m.Write(b);
        public void Zero(int n) { for (int i = 0; i < n; i++) m.WriteByte(0); }
    }
}
