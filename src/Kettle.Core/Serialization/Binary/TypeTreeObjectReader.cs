using System;
using System.Collections.Generic;
using System.Text;

namespace Kettle.Serialization.Binary
{
    /// <summary>
    /// Walks a TypeTree over an object's bytes and builds a <see cref="BinaryNode"/> tree.
    /// Arrays of primitives are copied in one span copy; everything honours the 0x4000
    /// "align to 4 bytes after this field" meta flag.
    /// </summary>
    public static class TypeTreeObjectReader
    {
        enum Prim { None, S8, U8, Bool, S16, U16, S32, U32, S64, U64, F32, F64 }

        static Prim PrimitiveOf(string type) => type switch
        {
            "SInt8" => Prim.S8,
            "UInt8" or "char" => Prim.U8,
            "bool" => Prim.Bool,
            "SInt16" or "short" => Prim.S16,
            "UInt16" or "unsigned short" => Prim.U16,
            "SInt32" or "int" => Prim.S32,
            "UInt32" or "unsigned int" or "Type*" => Prim.U32,
            "SInt64" or "long long" => Prim.S64,
            "UInt64" or "unsigned long long" or "FileSize" => Prim.U64,
            "float" => Prim.F32,
            "double" => Prim.F64,
            _ => Prim.None,
        };

        public static BinaryNode Read(TypeTreeNode root, ReadOnlySpan<byte> data, bool bigEndian) =>
            Read(root, data, bigEndian, out _);

        /// <summary>As <see cref="Read(TypeTreeNode, ReadOnlySpan{byte}, bool)"/>, also returning how many bytes the tree consumed.</summary>
        public static BinaryNode Read(TypeTreeNode root, ReadOnlySpan<byte> data, bool bigEndian, out int bytesConsumed)
        {
            var r = new DataReader(data, bigEndian);
            var node = ReadNode(root, ref r);
            bytesConsumed = r.Position;
            return node;
        }

        static BinaryNode ReadNode(TypeTreeNode t, ref DataReader r)
        {
            bool align = t.Aligns;
            BinaryNode node;
            var prim = t.Children.Count == 0 ? PrimitiveOf(t.Type) : Prim.None;

            if (prim != Prim.None)
            {
                node = new BinaryNode(t.Name, t.Type, BinaryNodeKind.Primitive) { Value = ReadPrimitive(prim, ref r) };
            }
            else if (t.Type == "string")
            {
                int len = r.S32();
                node = new BinaryNode(t.Name, t.Type, BinaryNodeKind.String) { Value = Encoding.UTF8.GetString(r.Take(len)) };
                if (t.Children.Count > 0 && t.Children[0].Aligns) align = true;
            }
            else if (t.Type == "TypelessData")
            {
                int len = r.S32();
                node = new BinaryNode(t.Name, t.Type, BinaryNodeKind.Bytes) { Data = r.Take(len).ToArray() };
            }
            else if (t.IsArray && t.Children.Count == 2 && t.Type == "Array")
            {
                // A bare Array node (size, data).
                node = ReadArray(t.Name, t.Type, t, ref r);
            }
            else if (t.Children.Count > 0 && t.Children[0].IsArray && t.Children[0].Type == "Array")
            {
                // vector / map / set / staticvector …: one Array child holding (size, data).
                var arr = t.Children[0];
                if (arr.Aligns) align = true;
                node = ReadArray(t.Name, t.Type, arr, ref r);
            }
            else
            {
                node = new BinaryNode(t.Name, t.Type, BinaryNodeKind.Struct) { Children = new List<BinaryNode>(t.Children.Count) };
                foreach (var c in t.Children) node.Children.Add(ReadNode(c, ref r));
            }

            if (align) r.Align();
            return node;
        }

        static BinaryNode ReadArray(string name, string type, TypeTreeNode arr, ref DataReader r)
        {
            int count = r.S32();
            if (count < 0) throw new InvalidOperationException($"{type} {name}: negative array size {count}");
            var elem = arr.Children[1];
            var prim = elem.Children.Count == 0 ? PrimitiveOf(elem.Type) : Prim.None;
            if (prim != Prim.None && !elem.Aligns)
            {
                Array data = prim switch
                {
                    Prim.S8 => r.Array<sbyte>(count),
                    Prim.U8 => r.Array<byte>(count),
                    Prim.Bool => r.Array<bool>(count),
                    Prim.S16 => r.Array<short>(count),
                    Prim.U16 => r.Array<ushort>(count),
                    Prim.S32 => r.Array<int>(count),
                    Prim.U32 => r.Array<uint>(count),
                    Prim.S64 => r.Array<long>(count),
                    Prim.U64 => r.Array<ulong>(count),
                    Prim.F32 => r.Array<float>(count),
                    _ => r.Array<double>(count),
                };
                return new BinaryNode(name, type, BinaryNodeKind.PrimitiveArray) { Data = data };
            }
            var node = new BinaryNode(name, type, BinaryNodeKind.Array) { Children = new List<BinaryNode>(Math.Min(count, 1 << 16)) };
            for (int i = 0; i < count; i++) node.Children.Add(ReadNode(elem, ref r));
            return node;
        }

        static object ReadPrimitive(Prim p, ref DataReader r) => p switch
        {
            Prim.S8 => r.S8(),
            Prim.U8 => r.U8(),
            Prim.Bool => r.Bool(),
            Prim.S16 => r.S16(),
            Prim.U16 => r.U16(),
            Prim.S32 => r.S32(),
            Prim.U32 => r.U32(),
            Prim.S64 => r.S64(),
            Prim.U64 => r.U64(),
            Prim.F32 => r.F32(),
            Prim.F64 => r.F64(),
            _ => throw new InvalidOperationException(),
        };
    }
}
