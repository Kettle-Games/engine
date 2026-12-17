using System;
using System.IO;

namespace Kettle.Audio
{
    /// <summary>Writes the mixer output as an IEEE-float stereo WAV.</summary>
    public sealed class WavWriter : IDisposable
    {
        readonly FileStream fs; readonly BinaryWriter bw; readonly int rate; long dataBytes; byte[] buf = new byte[0];
        public WavWriter(string path, int sampleRate, int channels = 2)
        {
            rate = sampleRate; Channels = channels;
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(path)));
            fs = new FileStream(path, FileMode.Create, FileAccess.Write, FileShare.Read);
            bw = new BinaryWriter(fs);
            WriteHeader();
        }
        public int Channels { get; }
        void WriteHeader()
        {
            fs.Position = 0;
            bw.Write(new[] { 'R', 'I', 'F', 'F' }); bw.Write((int)(36 + dataBytes)); bw.Write(new[] { 'W', 'A', 'V', 'E' });
            bw.Write(new[] { 'f', 'm', 't', ' ' }); bw.Write(16); bw.Write((short)3); bw.Write((short)Channels);
            bw.Write(rate); bw.Write(rate * Channels * 4); bw.Write((short)(Channels * 4)); bw.Write((short)32);
            bw.Write(new[] { 'd', 'a', 't', 'a' }); bw.Write((int)dataBytes);
        }
        public void Write(float[] interleaved, int frames)
        {
            int bytes = frames * Channels * 4;
            if (buf.Length < bytes) buf = new byte[bytes];
            Buffer.BlockCopy(interleaved, 0, buf, 0, bytes);
            fs.Write(buf, 0, bytes); dataBytes += bytes;
        }
        public void Dispose() { WriteHeader(); bw.Flush(); fs.Dispose(); }
    }
}
