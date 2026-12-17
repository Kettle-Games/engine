using System;
using System.Buffers.Binary;
using System.Numerics;

namespace Kettle.Input
{
    /// <summary>xxHash64 (seed 0), written from the published algorithm description (xxHash by Yann Collet, BSD-2).
    /// Unity derives scripted-importer sub-asset fileIDs from it.</summary>
    public static class XxHash64
    {
        const ulong P1 = 11400714785074694791UL, P2 = 14029467366897019727UL, P3 = 1609587929392839161UL,
                    P4 = 9650029242287828579UL, P5 = 2870177450012600261UL;

        public static ulong Hash(ReadOnlySpan<byte> data, ulong seed = 0)
        {
            int len = data.Length, i = 0;
            ulong h;
            if (len >= 32)
            {
                ulong v1 = seed + P1 + P2, v2 = seed + P2, v3 = seed, v4 = seed - P1;
                for (; i + 32 <= len; i += 32)
                {
                    v1 = Round(v1, BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(i)));
                    v2 = Round(v2, BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(i + 8)));
                    v3 = Round(v3, BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(i + 16)));
                    v4 = Round(v4, BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(i + 24)));
                }
                h = BitOperations.RotateLeft(v1, 1) + BitOperations.RotateLeft(v2, 7) + BitOperations.RotateLeft(v3, 12) + BitOperations.RotateLeft(v4, 18);
                h = Merge(h, v1); h = Merge(h, v2); h = Merge(h, v3); h = Merge(h, v4);
            }
            else h = seed + P5;
            h += (ulong)len;
            for (; i + 8 <= len; i += 8)
            {
                h ^= Round(0, BinaryPrimitives.ReadUInt64LittleEndian(data.Slice(i)));
                h = BitOperations.RotateLeft(h, 27) * P1 + P4;
            }
            if (i + 4 <= len)
            {
                h ^= BinaryPrimitives.ReadUInt32LittleEndian(data.Slice(i)) * P1;
                h = BitOperations.RotateLeft(h, 23) * P2 + P3;
                i += 4;
            }
            for (; i < len; i++)
            {
                h ^= data[i] * P5;
                h = BitOperations.RotateLeft(h, 11) * P1;
            }
            h ^= h >> 33; h *= P2;
            h ^= h >> 29; h *= P3;
            h ^= h >> 32;
            return h;
        }

        static ulong Round(ulong acc, ulong input)
        {
            acc += input * P2;
            acc = BitOperations.RotateLeft(acc, 31);
            return acc * P1;
        }

        static ulong Merge(ulong acc, ulong val)
        {
            acc ^= Round(0, val);
            return acc * P1 + P4;
        }
    }
}
