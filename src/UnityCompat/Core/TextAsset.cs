using System.Text;

namespace UnityEngine
{
    public class TextAsset : Object
    {
        readonly byte[] data;
        public TextAsset() : this("") { }
        public TextAsset(string text) { data = Encoding.UTF8.GetBytes(text ?? ""); }
        internal TextAsset(byte[] bytes) { data = bytes; }
        public string text
        {
            get
            {
                int o = data.Length >= 3 && data[0] == 0xEF && data[1] == 0xBB && data[2] == 0xBF ? 3 : 0;
                return Encoding.UTF8.GetString(data, o, data.Length - o);
            }
        }
        public byte[] bytes => data;
        public long dataSize => data.Length;
        public override string ToString() => text;
    }
}
