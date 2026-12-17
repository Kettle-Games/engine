using System;
using System.Collections.Generic;

namespace UnityEngine
{
    [Serializable]
    public struct LayerMask
    {
        [SerializeField] int m_Mask;
        /// <summary>Layer names from ProjectSettings/TagManager.asset (filled at startup).</summary>
        public static readonly string[] Names = new string[32];
        public int value { get => m_Mask; set => m_Mask = value; }
        public static implicit operator int(LayerMask m) => m.m_Mask;
        public static implicit operator LayerMask(int i) => new LayerMask { m_Mask = i };
        public static string LayerToName(int layer) => layer >= 0 && layer < 32 ? Names[layer] ?? "" : "";
        public static int NameToLayer(string name)
        {
            for (int i = 0; i < 32; i++) if (Names[i] == name) return i;
            if (name == "Default") return 0;
            return -1;
        }
        public static int GetMask(params string[] layerNames)
        {
            int m = 0;
            foreach (var n in layerNames) { int l = NameToLayer(n); if (l >= 0) m |= 1 << l; }
            return m;
        }
    }
}
