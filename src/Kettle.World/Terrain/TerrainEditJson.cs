using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;

namespace Kettle.World
{
    /// <summary>
    /// The terrain edit file (docs/TerrainEditor.md): JSON with camelCase names, a stroke's dabs on one line as
    /// <c>[x, z, pressure]</c>, or <c>[x, z, pressure, dx, dz]</c> for a dab that pulls the ground (Grab).
    /// </summary>
    public static class TerrainEditJson
    {
        public static readonly JsonSerializerOptions Options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase, WriteIndented = true,
            Converters = { new DabsConverter() },
        };

        public static TerrainEditFile Parse(string json) => JsonSerializer.Deserialize<TerrainEditFile>(json, Options) ?? new TerrainEditFile();
        public static TerrainEditFile Read(string path) => Parse(File.ReadAllText(path));
        public static string Format(TerrainEditFile file) => JsonSerializer.Serialize(file, Options) + "\n";

        public static void Write(string path, TerrainEditFile file)
        {
            string dir = Path.GetDirectoryName(path);
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            File.WriteAllText(path, Format(file));
        }

        /// <summary>How many strokes the file holds, over every terrain and layer.</summary>
        public static int StrokeCount(TerrainEditFile file)
        {
            int n = 0;
            foreach (var t in file.Terrains.Values) foreach (var l in t.Layers) n += l.Strokes.Count;
            return n;
        }

        sealed class DabsConverter : JsonConverter<List<TerrainDab>>
        {
            public override List<TerrainDab> Read(ref Utf8JsonReader r, Type t, JsonSerializerOptions o)
            {
                var list = new List<TerrainDab>();
                if (r.TokenType != JsonTokenType.StartArray) throw new JsonException("dabs: expected an array");
                while (r.Read() && r.TokenType != JsonTokenType.EndArray)
                {
                    if (r.TokenType != JsonTokenType.StartArray) throw new JsonException("dab: expected [x, z, pressure]");
                    var d = new TerrainDab { P = 1 };
                    int k = 0;
                    while (r.Read() && r.TokenType != JsonTokenType.EndArray)
                    {
                        float v = r.GetSingle();
                        switch (k++)
                        {
                            case 0: d.X = v; break;
                            case 1: d.Z = v; break;
                            case 2: d.P = v; break;
                            case 3: d.DX = v; break;
                            case 4: d.DZ = v; break;
                        }
                    }
                    list.Add(d);
                }
                return list;
            }

            public override void Write(Utf8JsonWriter w, List<TerrainDab> v, JsonSerializerOptions o)
            {
                var sb = new StringBuilder(v.Count * 20 + 2);
                sb.Append('[');
                for (int i = 0; i < v.Count; i++)
                {
                    if (i > 0) sb.Append(',');
                    var d = v[i];
                    sb.Append('[').Append(N(d.X)).Append(',').Append(N(d.Z)).Append(',').Append(N(d.P));
                    // a pull is kept exactly enough to land on the same samples again (the grab moves the ground by it)
                    if (d.DX != 0 || d.DZ != 0) sb.Append(',').Append(N(d.DX)).Append(',').Append(N(d.DZ));
                    sb.Append(']');
                }
                sb.Append(']');
                w.WriteRawValue(sb.ToString(), skipInputValidation: true);
            }

            static string N(float f) => f.ToString("0.###", CultureInfo.InvariantCulture);
        }
    }
}
