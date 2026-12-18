using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Numerics;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;

namespace Kettle.UI
{
    /// <summary>Named styles from JSON. Colours are "#rrggbb[aa]"; sizes "fit", 120, "grow", "grow 2", "50%"; radii and
    /// edges a number or an array ([x, y] or [l, t, r, b] / [tl, tr, br, bl]); vectors [x, y]; enums by name. A style can
    /// "extends" another. <see cref="Reload"/> updates the existing style objects in place, so code holding them sees
    /// the change on the next frame (live editing).
    /// <code>{ "button": { "padding": [16, 8], "radius": 8, "background": "#2a3142", "focus": { "borderColor": "#5ac8fa" } },
    ///   "danger": { "extends": "button", "background": "#7a2030" } }</code></summary>
    public sealed class UiStyleSheet
    {
        public readonly Dictionary<string, UiStyle> Styles = new Dictionary<string, UiStyle>(StringComparer.OrdinalIgnoreCase);
        public string Path { get; private set; }

        public UiStyle this[string name] => Styles.TryGetValue(name, out var s) ? s : throw new KeyNotFoundException("UI style '" + name + "'");
        public bool TryGet(string name, out UiStyle s) => Styles.TryGetValue(name, out s);

        public static readonly JsonSerializerOptions Options = MakeOptions();

        static JsonSerializerOptions MakeOptions()
        {
            var o = new JsonSerializerOptions
            {
                IncludeFields = true,
                PropertyNameCaseInsensitive = true,
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                ReadCommentHandling = JsonCommentHandling.Skip,
                AllowTrailingCommas = true,
                WriteIndented = true,
                DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
            };
            o.Converters.Add(new JsonStringEnumConverter(JsonNamingPolicy.CamelCase));
            o.Converters.Add(new ColorConverter());
            o.Converters.Add(new SizeConverter());
            o.Converters.Add(new CornersConverter());
            o.Converters.Add(new EdgesConverter());
            o.Converters.Add(new Vector2Converter());
            return o;
        }

        /// <summary>Sheets loaded from files (the inspector finds a style's file here).</summary>
        public static readonly List<UiStyleSheet> Loaded = new List<UiStyleSheet>();

        public static UiStyleSheet Load(string path)
        {
            var sheet = new UiStyleSheet { Path = path };
            sheet.Reload(File.ReadAllText(path));
            lock (Loaded) Loaded.Add(sheet);
            return sheet;
        }

        /// <summary>The loaded sheet a style object belongs to, if any.</summary>
        public static UiStyleSheet Owning(UiStyle style)
        {
            if (style == null) return null;
            lock (Loaded)
                foreach (var sh in Loaded)
                    foreach (var s in sh.Styles.Values) if (ReferenceEquals(s, style)) return sh;
            return null;
        }

        /// <summary>Writes the named fields of one style into its own entry in the file, leaving everything else as it is
        /// ("extends", the other styles, other fields). JSON comments in the file are not kept.</summary>
        public void SaveFields(UiStyle style, IEnumerable<string> fieldNames)
        {
            if (Path == null || style?.Name == null) return;
            var doc = JsonNode.Parse(File.ReadAllText(Path), documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
                ?? throw new FormatException("UI style sheet: expected an object of named styles");
            if (doc[style.Name] is not JsonObject own) doc[style.Name] = own = new JsonObject();
            var all = JsonSerializer.SerializeToNode(style, Options) as JsonObject;
            foreach (var f in fieldNames)
            {
                string key = Options.PropertyNamingPolicy?.ConvertName(f) ?? f;
                var v = all?[key];
                own[key] = v?.DeepClone();
            }
            File.WriteAllText(Path, doc.ToJsonString(new JsonSerializerOptions { WriteIndented = true }));
        }

        public static UiStyleSheet Parse(string json)
        {
            var sheet = new UiStyleSheet();
            sheet.Reload(json);
            return sheet;
        }

        static readonly FieldInfo[] StyleFields = typeof(UiStyle).GetFields(BindingFlags.Public | BindingFlags.Instance);

        /// <summary>Parses the JSON and updates styles in place (new names are added; existing objects are kept).</summary>
        public void Reload(string json)
        {
            var doc = JsonNode.Parse(json, documentOptions: new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true }) as JsonObject
                ?? throw new FormatException("UI style sheet: expected an object of named styles");
            var resolved = new Dictionary<string, JsonObject>(StringComparer.OrdinalIgnoreCase);
            foreach (var kv in doc) Resolve(doc, kv.Key, resolved, 0);
            foreach (var kv in resolved)
            {
                var parsed = kv.Value.Deserialize<UiStyle>(Options) ?? new UiStyle();
                parsed.Name = kv.Key;
                if (Styles.TryGetValue(kv.Key, out var existing))
                {
                    foreach (var f in StyleFields) f.SetValue(existing, f.GetValue(parsed));
                    existing.hashFrame = -1;
                }
                else Styles[kv.Key] = parsed;
            }
        }

        static JsonObject Resolve(JsonObject doc, string name, Dictionary<string, JsonObject> done, int depth)
        {
            if (done.TryGetValue(name, out var r)) return r;
            if (depth > 16 || doc[name] is not JsonObject own) throw new FormatException($"UI style '{name}': missing or circular 'extends'");
            var result = new JsonObject();
            if (own["extends"] is JsonValue ev && ev.TryGetValue(out string baseName))
                foreach (var kv in Resolve(doc, baseName, done, depth + 1)) result[kv.Key] = kv.Value?.DeepClone();
            foreach (var kv in own) if (kv.Key != "extends") result[kv.Key] = kv.Value?.DeepClone();
            done[name] = result;
            return result;
        }

        public string ToJson()
        {
            var o = new JsonObject();
            foreach (var kv in Styles) o[kv.Key] = JsonSerializer.SerializeToNode(kv.Value, Options);
            return o.ToJsonString(Options);
        }

        // ------------------------------------------------------------------ converters

        sealed class ColorConverter : JsonConverter<UiColor>
        {
            public override UiColor Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o) => UiColor.Hex(r.GetString());
            public override void Write(Utf8JsonWriter w, UiColor v, JsonSerializerOptions o) => w.WriteStringValue(v.ToHex());
        }

        sealed class SizeConverter : JsonConverter<UiSize>
        {
            public override UiSize Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o)
            {
                if (r.TokenType == JsonTokenType.Number) return UiSize.Px(r.GetSingle());
                string s = r.GetString().Trim().ToLowerInvariant();
                if (s == "fit" || s == "auto" || s.Length == 0) return UiSize.Fit;
                if (s.StartsWith("grow")) return UiSize.Grow(s.Length > 4 ? float.Parse(s.Substring(4), CultureInfo.InvariantCulture) : 1);
                if (s.EndsWith("%")) return UiSize.Percent(float.Parse(s.TrimEnd('%'), CultureInfo.InvariantCulture) / 100f);
                return UiSize.Px(float.Parse(s.Replace("px", ""), CultureInfo.InvariantCulture));
            }
            public override void Write(Utf8JsonWriter w, UiSize v, JsonSerializerOptions o)
            {
                if (v.Mode == UiSizeMode.Fixed) w.WriteNumberValue(v.Value); else w.WriteStringValue(v.ToString());
            }
        }

        static float[] Numbers(ref Utf8JsonReader r)
        {
            if (r.TokenType == JsonTokenType.Number) return new[] { r.GetSingle() };
            var l = new List<float>(4);
            while (r.Read() && r.TokenType != JsonTokenType.EndArray) l.Add(r.GetSingle());
            return l.ToArray();
        }

        sealed class CornersConverter : JsonConverter<UiCorners>
        {
            public override UiCorners Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o)
            {
                var n = Numbers(ref r);
                return n.Length >= 4 ? new UiCorners(n[0], n[1], n[2], n[3]) : new UiCorners(n.Length > 0 ? n[0] : 0);
            }
            public override void Write(Utf8JsonWriter w, UiCorners v, JsonSerializerOptions o)
            {
                if (v.TL == v.TR && v.TR == v.BR && v.BR == v.BL) { w.WriteNumberValue(v.TL); return; }
                w.WriteStartArray(); w.WriteNumberValue(v.TL); w.WriteNumberValue(v.TR); w.WriteNumberValue(v.BR); w.WriteNumberValue(v.BL); w.WriteEndArray();
            }
        }

        sealed class EdgesConverter : JsonConverter<UiEdges>
        {
            public override UiEdges Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o)
            {
                var n = Numbers(ref r);
                return n.Length switch { 0 => default, 1 => new UiEdges(n[0]), 2 or 3 => new UiEdges(n[0], n[1]), _ => new UiEdges(n[0], n[1], n[2], n[3]) };
            }
            public override void Write(Utf8JsonWriter w, UiEdges v, JsonSerializerOptions o)
            {
                if (v.L == v.T && v.T == v.R && v.R == v.B) { w.WriteNumberValue(v.L); return; }
                w.WriteStartArray(); w.WriteNumberValue(v.L); w.WriteNumberValue(v.T); w.WriteNumberValue(v.R); w.WriteNumberValue(v.B); w.WriteEndArray();
            }
        }

        sealed class Vector2Converter : JsonConverter<Vector2>
        {
            public override Vector2 Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o)
            {
                var n = Numbers(ref r);
                return n.Length >= 2 ? new Vector2(n[0], n[1]) : new Vector2(n.Length > 0 ? n[0] : 0);
            }
            public override void Write(Utf8JsonWriter w, Vector2 v, JsonSerializerOptions o)
            {
                w.WriteStartArray(); w.WriteNumberValue(v.X); w.WriteNumberValue(v.Y); w.WriteEndArray();
            }
        }
    }
}
