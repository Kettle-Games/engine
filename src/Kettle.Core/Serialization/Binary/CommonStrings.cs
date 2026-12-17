using System.Collections.Generic;

namespace Kettle.Serialization.Binary
{
    /// <summary>
    /// Unity's built-in TypeTree string table. A node's type or name offset with the high bit set
    /// (0x80000000) points into this table instead of the type's own string buffer. The table is a
    /// run of null-terminated strings; the offset is the byte position of the string's first char.
    /// Entries listed in table order (offsets are computed, so the order is what matters). Strings
    /// appended by newer Unity versions go at the end.
    /// </summary>
    public static class CommonStrings
    {
        static readonly string[] Ordered =
        {
            "AABB", "AnimationClip", "AnimationCurve", "AnimationState", "Array", "Base", "BitField",
            "bitset", "bool", "char", "ColorRGBA", "Component", "data", "deque", "double",
            "dynamic_array", "FastPropertyName", "first", "float", "Font", "GameObject", "Generic Mono",
            "GradientNEW", "GUID", "GUIStyle", "int", "list", "long long", "map", "Matrix4x4f", "MdFour",
            "MonoBehaviour", "MonoScript", "m_ByteSize", "m_Curve", "m_EditorClassIdentifier",
            "m_EditorHideFlags", "m_Enabled", "m_ExtensionPtr", "m_GameObject", "m_Index", "m_IsArray",
            "m_IsStatic", "m_MetaFlag", "m_Name", "m_ObjectHideFlags", "m_PrefabInternal",
            "m_PrefabParentObject", "m_Script", "m_StaticEditorFlags", "m_Type", "m_Version", "Object",
            "pair", "PPtr<Component>", "PPtr<GameObject>", "PPtr<Material>", "PPtr<MonoBehaviour>",
            "PPtr<MonoScript>", "PPtr<Object>", "PPtr<Prefab>", "PPtr<Sprite>", "PPtr<TextAsset>",
            "PPtr<Texture>", "PPtr<Texture2D>", "PPtr<Transform>", "Prefab", "Quaternionf", "Rectf",
            "RectInt", "RectOffset", "second", "set", "short", "size", "SInt16", "SInt32", "SInt64",
            "SInt8", "staticvector", "string", "TextAsset", "TextMesh", "Texture", "Texture2D",
            "Transform", "TypelessData", "UInt16", "UInt32", "UInt64", "UInt8", "unsigned int",
            "unsigned long long", "unsigned short", "vector", "Vector2f", "Vector3f", "Vector4f",
            "m_ScriptingClassIdentifier", "Gradient", "Type*", "int2_storage", "int3_storage",
            "BoundsInt", "m_CorrespondingSourceObject", "m_PrefabInstance", "m_PrefabAsset", "FileSize",
            "Hash128", "RenderingLayerMask",
        };

        static readonly Dictionary<uint, string> ByOffset = Build();

        static Dictionary<uint, string> Build()
        {
            var map = new Dictionary<uint, string>(Ordered.Length);
            uint offset = 0;
            foreach (string s in Ordered)
            {
                map[offset] = s;
                offset += (uint)s.Length + 1;
            }
            return map;
        }

        /// <summary>Looks up a common-string offset (high bit already cleared). Null when unknown.</summary>
        public static string Get(uint offset) => ByOffset.TryGetValue(offset, out string s) ? s : null;
    }
}
