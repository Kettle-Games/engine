using System.Buffers.Binary;
using System.Text;

namespace Kettle.Capture;

/// <summary>
/// Reads an MP4's index (the moov box): its tracks, their durations, sample counts and places, and the H.264 track's
/// configuration (avcC). What the checks probe an encoded clip with, and how a platform decoder is fed a picture.
/// Box layouts from ISO/IEC 14496-12 and -15.
/// </summary>
public sealed class Mp4File
{
    public sealed class Track
    {
        public string Handler = "";       // "vide" or "soun"
        public string Codec = "";         // the sample entry: avc1, mp4a …
        public uint Timescale;
        public ulong Duration;            // in the track's timescale
        public int Width, Height;         // video
        public int Channels, SampleRate;  // sound
        public byte[] AvcC;               // H.264's decoder configuration record
        public byte[] Esds;               // AAC's elementary stream descriptor
        public readonly List<uint> Sizes = new();
        public readonly List<long> Offsets = new();
        public readonly List<int> Sync = new();   // 1-based key pictures; empty means every sample is one
        public double Seconds => Timescale == 0 ? 0 : Duration / (double)Timescale;
        public int Samples => Sizes.Count;
    }

    public readonly List<Track> Tracks = new();
    public uint Timescale;
    public ulong Duration;
    public string Brand = "";
    public readonly string Path;
    public double Seconds => Timescale == 0 ? 0 : Duration / (double)Timescale;
    public Track Video => Tracks.FirstOrDefault(t => t.Handler == "vide");
    public Track Sound => Tracks.FirstOrDefault(t => t.Handler == "soun");

    Mp4File(string path) { Path = path; }

    public static Mp4File Read(string path)
    {
        var f = new Mp4File(path);
        var b = File.ReadAllBytes(path);
        bool moov = false;
        foreach (var (type, body) in Boxes(b, 0, b.Length))
        {
            if (type == "ftyp" && body.len >= 4) f.Brand = Encoding.ASCII.GetString(b, body.at, 4);
            if (type == "moov") { f.Moov(b, body.at, body.len); moov = true; }
        }
        if (!moov) throw new FormatException($"{path}: no moov box (not a finished MP4)");
        return f;
    }

    /// <summary>The bytes of a sample (for a decoder: H.264 samples are length-prefixed NAL units).</summary>
    public byte[] SampleBytes(Track t, int index)
    {
        using var s = File.OpenRead(Path);
        s.Position = t.Offsets[index];
        var data = new byte[t.Sizes[index]];
        s.ReadExactly(data);
        return data;
    }

    /// <summary>The H.264 sequence and picture parameter sets in the avcC (without start codes or lengths).</summary>
    public static (List<byte[]> sps, List<byte[]> pps, int lengthSize) ParameterSets(byte[] avcC)
    {
        var sps = new List<byte[]>(); var pps = new List<byte[]>();
        int lengthSize = (avcC[4] & 3) + 1, p = 5;
        int n = avcC[p++] & 31;
        for (int i = 0; i < n; i++) { int len = avcC[p] << 8 | avcC[p + 1]; sps.Add(avcC.AsSpan(p + 2, len).ToArray()); p += 2 + len; }
        n = avcC[p++];
        for (int i = 0; i < n; i++) { int len = avcC[p] << 8 | avcC[p + 1]; pps.Add(avcC.AsSpan(p + 2, len).ToArray()); p += 2 + len; }
        return (sps, pps, lengthSize);
    }

    static IEnumerable<(string type, (int at, int len) body)> Boxes(byte[] b, int at, int len)
    {
        int end = at + len;
        while (at + 8 <= end)
        {
            long size = BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(at));
            string type = Encoding.ASCII.GetString(b, at + 4, 4);
            int header = 8;
            if (size == 1) { size = (long)BinaryPrimitives.ReadUInt64BigEndian(b.AsSpan(at + 8)); header = 16; }
            else if (size == 0) size = end - at;
            if (size < header || at + size > end) throw new FormatException($"box {type} runs past its parent");
            yield return (type, (at + header, (int)size - header));
            at += (int)size;
        }
    }

    void Moov(byte[] b, int at, int len)
    {
        foreach (var (type, body) in Boxes(b, at, len))
        {
            if (type == "mvhd")
            {
                int v = b[body.at];
                if (v == 1) { Timescale = U32(b, body.at + 20); Duration = U64(b, body.at + 24); }
                else { Timescale = U32(b, body.at + 12); Duration = U32(b, body.at + 16); }
            }
            else if (type == "trak") { var t = new Track(); Tracks.Add(t); Container(b, body.at, body.len, t); }
        }
    }

    void Container(byte[] b, int at, int len, Track t)
    {
        foreach (var (type, body) in Boxes(b, at, len))
            switch (type)
            {
                case "mdia" or "minf" or "stbl": Container(b, body.at, body.len, t); break;
                case "mdhd":
                    if (b[body.at] == 1) { t.Timescale = U32(b, body.at + 20); t.Duration = U64(b, body.at + 24); }
                    else { t.Timescale = U32(b, body.at + 12); t.Duration = U32(b, body.at + 16); }
                    break;
                case "hdlr": t.Handler = Encoding.ASCII.GetString(b, body.at + 8, 4); break;
                case "stsd": SampleEntry(b, body.at + 8, body.len - 8, t); break;
                case "stsz":
                {
                    uint fixedSize = U32(b, body.at + 4), n = U32(b, body.at + 8);
                    for (int i = 0; i < n; i++) t.Sizes.Add(fixedSize != 0 ? fixedSize : U32(b, body.at + 12 + 4 * i));
                    break;
                }
                case "stss":
                {
                    uint n = U32(b, body.at + 4);
                    for (int i = 0; i < n; i++) t.Sync.Add((int)U32(b, body.at + 8 + 4 * i));
                    break;
                }
                case "stco" or "co64": chunks = new List<long>(); for (int i = 0, n = (int)U32(b, body.at + 4); i < n; i++) chunks.Add(type == "stco" ? U32(b, body.at + 8 + 4 * i) : (long)U64(b, body.at + 8 + 8 * i)); break;
                case "stsc": stsc = new List<(uint first, uint count)>(); for (int i = 0, n = (int)U32(b, body.at + 4); i < n; i++) stsc.Add((U32(b, body.at + 8 + 12 * i), U32(b, body.at + 12 + 12 * i))); break;
            }
        if (chunks != null && stsc != null && t.Sizes.Count > 0 && t.Offsets.Count == 0) Place(t);
    }

    List<long> chunks;
    List<(uint first, uint count)> stsc;

    /// <summary>Each sample's file offset, from the chunk offsets, samples-per-chunk runs and sizes.</summary>
    void Place(Track t)
    {
        int sample = 0;
        for (int c = 0; c < chunks.Count && sample < t.Sizes.Count; c++)
        {
            uint per = 0;
            foreach (var run in stsc) if (run.first <= c + 1) per = run.count;
            long at = chunks[c];
            for (int i = 0; i < per && sample < t.Sizes.Count; i++) { t.Offsets.Add(at); at += t.Sizes[sample++]; }
        }
        chunks = null; stsc = null;
    }

    static void SampleEntry(byte[] b, int at, int len, Track t)
    {
        foreach (var (type, body) in Boxes(b, at, len))
        {
            t.Codec = type;
            if (t.Handler == "vide")
            {
                // VisualSampleEntry: 6 reserved, data ref (2), 16 pre-defined, width, height … 78 bytes, then boxes
                t.Width = b[body.at + 24] << 8 | b[body.at + 25];
                t.Height = b[body.at + 26] << 8 | b[body.at + 27];
                foreach (var (inner, ib) in Boxes(b, body.at + 78, body.len - 78))
                    if (inner == "avcC") t.AvcC = b.AsSpan(ib.at, ib.len).ToArray();
            }
            else if (t.Handler == "soun")
            {
                // AudioSampleEntry: 6 reserved, data ref (2), 8 reserved, channels, sample size, 4 reserved, rate 16.16
                t.Channels = b[body.at + 16] << 8 | b[body.at + 17];
                t.SampleRate = (int)(U32(b, body.at + 24) >> 16);
                foreach (var (inner, ib) in Boxes(b, body.at + 28, body.len - 28))
                    if (inner == "esds") t.Esds = b.AsSpan(ib.at, ib.len).ToArray();
            }
            return;
        }
    }

    static uint U32(byte[] b, int at) => BinaryPrimitives.ReadUInt32BigEndian(b.AsSpan(at));
    static ulong U64(byte[] b, int at) => BinaryPrimitives.ReadUInt64BigEndian(b.AsSpan(at));
}
