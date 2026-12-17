using System;
using System.Text;
using Kettle.Net;

namespace Unity.Collections
{
    public enum Allocator { Invalid = 0, None = 1, Temp = 2, TempJob = 3, Persistent = 4, AudioKernel = 5, Domain = 6 }
    public enum NativeArrayOptions { UninitializedMemory = 0, ClearMemory = 1 }
    public enum CopyError { None, Truncation }
    public enum FormatError { None, Overflow, BadFormatSpecifier }
    public enum ConversionError { None, Overflow, Encoding, CodePoint }

    public interface IIndexable<T> where T : unmanaged
    {
        int Length { get; set; }
        [System.Diagnostics.CodeAnalysis.UnscopedRef] ref T ElementAt(int index);
    }
    public interface INativeList<T> : IIndexable<T> where T : unmanaged
    {
        int Capacity { get; set; }
        bool IsEmpty { get; }
        T this[int index] { get; set; }
        void Clear();
    }
    public interface IUTF8Bytes
    {
        bool IsEmpty { get; }
        bool TryResize(int newLength, NativeArrayOptions clearOptions = NativeArrayOptions.ClearMemory);
    }

    internal static class FixedStringUtil
    {
        static readonly System.Collections.Generic.HashSet<string> warned = new System.Collections.Generic.HashSet<string>();

        /// <summary>Copies source in, cut at a whole character if it is too long. The constructors log (once per type) when that happens;
        /// Unity throws there only with collection checks on (editor), so a build behaves like this.</summary>
        public static CopyError Assign(Span<byte> dst, ref ushort length, string source, int max, string warnType, bool warn)
        {
            dst.Clear();
            length = 0;
            if (string.IsNullOrEmpty(source)) return CopyError.None;
            int n = Encoding.UTF8.GetByteCount(source);
            if (n <= max)
            {
                Encoding.UTF8.GetBytes(source, dst);
                length = (ushort)n;
                return CopyError.None;
            }
            length = (ushort)EncodeTruncated(source, dst, max);
            if (warn && warnType != null && warned.Add(warnType))
                Kettle.Log.Warn($"{warnType}: \"{(source.Length > 40 ? source.Substring(0, 40) + "…" : source)}\" is {n} UTF-8 bytes, more than {max}; truncated (Unity throws here in the editor)");
            return CopyError.Truncation;
        }

        public static FormatError Append(Span<byte> dst, ref ushort length, string s, int max)
        {
            if (string.IsNullOrEmpty(s)) return FormatError.None;
            int n = Encoding.UTF8.GetByteCount(s);
            if (length + n > max) return FormatError.Overflow;
            Encoding.UTF8.GetBytes(s, dst.Slice(length));
            length += (ushort)n;
            return FormatError.None;
        }

        static int EncodeTruncated(string s, Span<byte> dst, int max)
        {
            int used = 0;
            Span<byte> tmp = stackalloc byte[4];
            for (int i = 0; i < s.Length;)
            {
                var status = System.Text.Rune.DecodeFromUtf16(s.AsSpan(i), out var rune, out int consumed);
                if (status != System.Buffers.OperationStatus.Done) rune = System.Text.Rune.ReplacementChar;
                int k = rune.EncodeToUtf8(tmp);
                if (used + k > max) break;
                tmp.Slice(0, k).CopyTo(dst.Slice(used));
                used += k;
                i += Math.Max(1, consumed);
            }
            return used;
        }

        public static string Decode(ReadOnlySpan<byte> utf8) => utf8.Length == 0 ? "" : Encoding.UTF8.GetString(utf8);

        public static int Hash(ReadOnlySpan<byte> bytes)
        {
            uint h = 2166136261;
            foreach (var b in bytes) { h ^= b; h *= 16777619; }
            return (int)h;
        }
    }
}
