using System.Collections.Generic;

namespace Kettle.Serialization.Binary
{
    /// <summary>One field description of a Unity TypeTree, linked into a tree by level.</summary>
    public sealed class TypeTreeNode
    {
        /// <summary>Meta flag: align the stream to 4 bytes after reading this field.</summary>
        public const int AlignBytesFlag = 0x4000;

        public int Version;
        public int Level;
        public int TypeFlags;      // bit 0: is array
        public string Type;
        public string Name;
        public int ByteSize;       // -1 for variable-size
        public int Index;
        public int MetaFlag;
        public ulong RefTypeHash;
        public readonly List<TypeTreeNode> Children = new List<TypeTreeNode>();

        public bool IsArray => (TypeFlags & 1) != 0 || Type == "Array";
        public bool Aligns => (MetaFlag & AlignBytesFlag) != 0;

        /// <summary>Child by name, or null.</summary>
        public TypeTreeNode Find(string name)
        {
            foreach (var c in Children)
                if (c.Name == name) return c;
            return null;
        }

        public override string ToString() => $"{Type} {Name} (size {ByteSize}, flags 0x{MetaFlag:X})";

        /// <summary>Links a flat, depth-first node list (as stored on disk) into a tree; returns the root.</summary>
        internal static TypeTreeNode Link(List<TypeTreeNode> flat)
        {
            if (flat.Count == 0) return null;
            var stack = new List<TypeTreeNode> { flat[0] };
            for (int i = 1; i < flat.Count; i++)
            {
                var n = flat[i];
                while (stack.Count > n.Level) stack.RemoveAt(stack.Count - 1);
                stack[stack.Count - 1].Children.Add(n);
                stack.Add(n);
            }
            return flat[0];
        }
    }
}
