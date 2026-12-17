using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Reflection;
using System.Text;
using Kettle.Compat;
using Log = Kettle.Log;

namespace UnityEngine
{
    /// <summary>Key/value preferences, kept in a text file under Application.persistentDataPath (Unity uses the
    /// registry on Windows; a file keeps Kettle portable). Written on Save and on quit.</summary>
    public static class PlayerPrefs
    {
        enum Kind : byte { Int, Float, String }
        static Dictionary<string, (Kind kind, string value)> data;
        static bool dirty;
        static string FilePath => Path.Combine(Application.persistentDataPath, "PlayerPrefs.txt");

        static Dictionary<string, (Kind, string)> D
        {
            get
            {
                if (data != null) return data;
                data = new Dictionary<string, (Kind, string)>(StringComparer.Ordinal);
                try
                {
                    if (File.Exists(FilePath))
                        foreach (var line in File.ReadAllLines(FilePath))
                        {
                            var p = line.Split('\t');
                            if (p.Length < 3) continue;
                            var k = p[0] == "i" ? Kind.Int : p[0] == "f" ? Kind.Float : Kind.String;
                            data[Unescape(p[1])] = (k, Unescape(p[2]));
                        }
                }
                catch (Exception e) { Log.Exception(e, "PlayerPrefs load"); }
                Application.quitting += Save;
                return data;
            }
        }
        static string Escape(string s) => s.Replace("\\", "\\\\").Replace("\t", "\\t").Replace("\n", "\\n").Replace("\r", "\\r");
        static string Unescape(string s)
        {
            if (s.IndexOf('\\') < 0) return s;
            var sb = new StringBuilder(s.Length);
            for (int i = 0; i < s.Length; i++)
            {
                if (s[i] != '\\' || i + 1 >= s.Length) { sb.Append(s[i]); continue; }
                char c = s[++i];
                sb.Append(c == 't' ? '\t' : c == 'n' ? '\n' : c == 'r' ? '\r' : c);
            }
            return sb.ToString();
        }

        public static void SetInt(string key, int value) { D[key] = (Kind.Int, value.ToString(CultureInfo.InvariantCulture)); dirty = true; }
        public static void SetFloat(string key, float value) { D[key] = (Kind.Float, value.ToString("R", CultureInfo.InvariantCulture)); dirty = true; }
        public static void SetString(string key, string value) { D[key] = (Kind.String, value ?? ""); dirty = true; }
        public static int GetInt(string key) => GetInt(key, 0);
        public static int GetInt(string key, int defaultValue)
            => D.TryGetValue(key, out var v) && v.Item1 == Kind.Int && int.TryParse(v.Item2, NumberStyles.Integer, CultureInfo.InvariantCulture, out var i) ? i : defaultValue;
        public static float GetFloat(string key) => GetFloat(key, 0f);
        public static float GetFloat(string key, float defaultValue)
            => D.TryGetValue(key, out var v) && v.Item1 == Kind.Float && float.TryParse(v.Item2, NumberStyles.Float, CultureInfo.InvariantCulture, out var f) ? f : defaultValue;
        public static string GetString(string key) => GetString(key, "");
        public static string GetString(string key, string defaultValue) => D.TryGetValue(key, out var v) && v.Item1 == Kind.String ? v.Item2 : defaultValue;
        public static bool HasKey(string key) => D.ContainsKey(key);
        public static void DeleteKey(string key) { if (D.Remove(key)) dirty = true; }
        public static void DeleteAll() { D.Clear(); dirty = true; }

        public static void Save()
        {
            if (!dirty || data == null) return;
            try
            {
                Directory.CreateDirectory(Path.GetDirectoryName(FilePath));
                var sb = new StringBuilder();
                foreach (var kv in data)
                    sb.Append(kv.Value.Item1 == Kind.Int ? "i" : kv.Value.Item1 == Kind.Float ? "f" : "s").Append('\t')
                      .Append(Escape(kv.Key)).Append('\t').Append(Escape(kv.Value.Item2)).Append('\n');
                var tmp = FilePath + ".tmp";
                File.WriteAllText(tmp, sb.ToString());
                File.Move(tmp, FilePath, true);
                dirty = false;
            }
            catch (Exception e) { Log.Exception(e, "PlayerPrefs save"); }
        }
    }

    /// <summary>Unity's JSON of serializable fields (public or [SerializeField]). Only ToJson is used by Bards.</summary>
    public static class JsonUtility
    {
        public static string ToJson(object obj) => ToJson(obj, false);
        public static string ToJson(object obj, bool prettyPrint)
        {
            if (obj == null) return "";
            var sb = new StringBuilder();
            WriteObject(sb, obj, 0);
            return sb.ToString();
        }

        static void WriteObject(StringBuilder sb, object o, int depth)
        {
            sb.Append('{');
            bool first = true;
            foreach (var f in SerializedFields.Of(o.GetType()))
            {
                if (!first) sb.Append(',');
                first = false;
                sb.Append('"').Append(f.Name).Append("\":");
                WriteValue(sb, f.GetValue(o), f.FieldType, depth + 1);
            }
            sb.Append('}');
        }

        static void WriteValue(StringBuilder sb, object v, Type t, int depth)
        {
            if (depth > 10) { sb.Append("null"); return; }
            switch (v)
            {
                case null: sb.Append(typeof(string) == t ? "\"\"" : "null"); return;
                case string s: WriteString(sb, s); return;
                case bool b: sb.Append(b ? "true" : "false"); return;
                case float f: sb.Append(f.ToString("R", CultureInfo.InvariantCulture)); return;
                case double d: sb.Append(d.ToString("R", CultureInfo.InvariantCulture)); return;
                case Enum e: sb.Append(Convert.ToInt64(e, CultureInfo.InvariantCulture)); return;
                case IConvertible c when t.IsPrimitive: sb.Append(c.ToString(CultureInfo.InvariantCulture)); return;
                case Object uo: sb.Append("{\"instanceID\":").Append(uo ? uo.GetInstanceID() : 0).Append('}'); return;
                case IList list:
                    sb.Append('[');
                    var et = t.IsArray ? t.GetElementType() : t.IsGenericType ? t.GetGenericArguments()[0] : typeof(object);
                    for (int i = 0; i < list.Count; i++) { if (i > 0) sb.Append(','); WriteValue(sb, list[i], et, depth + 1); }
                    sb.Append(']');
                    return;
            }
            WriteObject(sb, v, depth);
        }

        static void WriteString(StringBuilder sb, string s)
        {
            sb.Append('"');
            foreach (char c in s)
            {
                switch (c)
                {
                    case '"': sb.Append("\\\""); break;
                    case '\\': sb.Append("\\\\"); break;
                    case '\n': sb.Append("\\n"); break;
                    case '\r': sb.Append("\\r"); break;
                    case '\t': sb.Append("\\t"); break;
                    default: if (c < 0x20) sb.Append("\\u").Append(((int)c).ToString("x4")); else sb.Append(c); break;
                }
            }
            sb.Append('"');
        }

        public static T FromJson<T>(string json) { Log.NotYet("JsonUtility.FromJson"); return default; }
        public static object FromJson(string json, Type type) { Log.NotYet("JsonUtility.FromJson"); return null; }
        public static void FromJsonOverwrite(string json, object objectToOverwrite) => Log.NotYet("JsonUtility.FromJsonOverwrite");
    }
}
