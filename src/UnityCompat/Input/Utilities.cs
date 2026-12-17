using System;
using System.Collections;
using System.Collections.Generic;

namespace UnityEngine.InputSystem.Utilities
{
    /// <summary>A read-only view of (part of) an array; foreach over it doesn't allocate.</summary>
    public readonly struct ReadOnlyArray<TValue> : IReadOnlyList<TValue>
    {
        internal readonly TValue[] m_Array;
        internal readonly int m_StartIndex;
        internal readonly int m_Length;

        public ReadOnlyArray(TValue[] array)
        {
            m_Array = array; m_StartIndex = 0; m_Length = array?.Length ?? 0;
        }

        public ReadOnlyArray(TValue[] array, int index, int length)
        {
            m_Array = array; m_StartIndex = index; m_Length = length;
        }

        public int Count => m_Length;

        public TValue this[int index]
        {
            get
            {
                if ((uint)index >= (uint)m_Length) throw new ArgumentOutOfRangeException(nameof(index));
                return m_Array[m_StartIndex + index];
            }
        }

        public TValue[] ToArray()
        {
            var result = new TValue[m_Length];
            if (m_Length > 0) Array.Copy(m_Array, m_StartIndex, result, 0, m_Length);
            return result;
        }

        public int IndexOf(Predicate<TValue> predicate)
        {
            for (int i = 0; i < m_Length; i++) if (predicate(m_Array[m_StartIndex + i])) return i;
            return -1;
        }

        public Enumerator GetEnumerator() => new Enumerator(m_Array, m_StartIndex, m_Length);
        IEnumerator<TValue> IEnumerable<TValue>.GetEnumerator() => GetEnumerator();
        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

        public static implicit operator ReadOnlyArray<TValue>(TValue[] array) => new ReadOnlyArray<TValue>(array);

        public override string ToString() => $"ReadOnlyArray<{typeof(TValue).Name}>[{m_Length}]";

        public struct Enumerator : IEnumerator<TValue>
        {
            readonly TValue[] array;
            readonly int start, end;
            int index;

            internal Enumerator(TValue[] array, int start, int length)
            {
                this.array = array; this.start = start; end = start + length; index = start - 1;
            }

            public bool MoveNext() => ++index < end;
            public void Reset() => index = start - 1;
            public TValue Current => array[index];
            object IEnumerator.Current => Current;
            public void Dispose() { }
        }
    }

    public static class ReadOnlyArrayExtensions
    {
        public static bool Contains<TValue>(this ReadOnlyArray<TValue> array, TValue value) where TValue : IEquatable<TValue>
        {
            for (int i = 0; i < array.m_Length; i++) if (array.m_Array[array.m_StartIndex + i].Equals(value)) return true;
            return false;
        }

        public static bool ContainsReference<TValue>(this ReadOnlyArray<TValue> array, TValue value) where TValue : class
            => IndexOfReference(array, value) >= 0;

        public static int IndexOfReference<TValue>(this ReadOnlyArray<TValue> array, TValue value) where TValue : class
        {
            for (int i = 0; i < array.m_Length; i++) if (ReferenceEquals(array.m_Array[array.m_StartIndex + i], value)) return i;
            return -1;
        }
    }

    /// <summary>A case-insensitive string (Unity interns these); here a thin wrapper.</summary>
    public readonly struct InternedString : IEquatable<InternedString>
    {
        readonly string text;
        public InternedString(string text) { this.text = text; }
        public bool IsEmpty() => string.IsNullOrEmpty(text);
        public int length => text?.Length ?? 0;
        public string ToLower() => text?.ToLowerInvariant();
        public bool Equals(InternedString other) => string.Equals(text, other.text, StringComparison.OrdinalIgnoreCase);
        public override bool Equals(object obj) => obj is InternedString s && Equals(s);
        public override int GetHashCode() => text == null ? 0 : StringComparer.OrdinalIgnoreCase.GetHashCode(text);
        public override string ToString() => text ?? "";
        public static bool operator ==(InternedString a, InternedString b) => a.Equals(b);
        public static bool operator !=(InternedString a, InternedString b) => !a.Equals(b);
        public static bool operator ==(InternedString a, string b) => string.Equals(a.text, b, StringComparison.OrdinalIgnoreCase);
        public static bool operator !=(InternedString a, string b) => !(a == b);
        public static implicit operator string(InternedString s) => s.text;
    }

    /// <summary>Four-character code tagging event and state formats.</summary>
    public readonly struct FourCC : IEquatable<FourCC>
    {
        readonly int code;
        public FourCC(int code) { this.code = code; }
        public FourCC(char a, char b = ' ', char c = ' ', char d = ' ') { code = (a << 24) | (b << 16) | (c << 8) | d; }
        public FourCC(string s) : this(s[0], s.Length > 1 ? s[1] : ' ', s.Length > 2 ? s[2] : ' ', s.Length > 3 ? s[3] : ' ') { }
        public static implicit operator int(FourCC f) => f.code;
        public static implicit operator FourCC(int i) => new FourCC(i);
        public bool Equals(FourCC other) => code == other.code;
        public override bool Equals(object obj) => obj is FourCC f && Equals(f);
        public override int GetHashCode() => code;
        public static bool operator ==(FourCC a, FourCC b) => a.code == b.code;
        public static bool operator !=(FourCC a, FourCC b) => a.code != b.code;
        public override string ToString() => $"{(char)(code >> 24)}{(char)((code >> 16) & 0xff)}{(char)((code >> 8) & 0xff)}{(char)(code & 0xff)}";
    }
}
