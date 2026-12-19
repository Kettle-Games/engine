using System.Globalization;
using System.Text.Json;

namespace Kettle;

/// <summary>
/// Small settings kept between runs, under Unity's names and meanings: ints, floats and strings by key, in
/// prefs.json in <see cref="Application.persistentDataPath"/>. Changes are kept in memory until <see cref="Save"/>
/// (Kettle saves them on a clean quit too). A getter with a key of the other type returns the default, as Unity's does.
/// </summary>
public static class PlayerPrefs
{
    static readonly object gate = new();
    static Dictionary<string, object> values;
    static bool dirty;

    /// <summary>Where the prefs are kept; settable for tests and tools (null: persistentDataPath/prefs.json).</summary>
    public static string path;

    static string FilePath => path ?? Path.Combine(Application.persistentDataPath, "prefs.json");

    static Dictionary<string, object> Values
    {
        get
        {
            if (values != null) return values;
            values = new Dictionary<string, object>(StringComparer.Ordinal);
            try
            {
                if (File.Exists(FilePath))
                {
                    using var doc = JsonDocument.Parse(File.ReadAllText(FilePath));
                    foreach (var p in doc.RootElement.EnumerateObject())
                    {
                        var v = p.Value;
                        if (v.ValueKind == JsonValueKind.String) values[p.Name] = v.GetString();
                        else if (v.ValueKind == JsonValueKind.Object && v.TryGetProperty("f", out var f)) values[p.Name] = f.GetSingle();
                        else if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out int i)) values[p.Name] = i;
                    }
                }
            }
            catch (Exception e) when (e is IOException or JsonException or UnauthorizedAccessException)
            {
                Log.Warn($"PlayerPrefs: couldn't read {FilePath} ({e.Message}); starting empty");
            }
            return values;
        }
    }

    static void Set(string key, object value) { lock (gate) { Values[key] = value; dirty = true; } }
    static T Get<T>(string key, T defaultValue) { lock (gate) return Values.TryGetValue(key, out var v) && v is T t ? t : defaultValue; }

    public static void SetInt(string key, int value) => Set(key, value);
    public static void SetFloat(string key, float value) => Set(key, value);
    public static void SetString(string key, string value) => Set(key, value ?? "");
    public static int GetInt(string key, int defaultValue = 0) => Get(key, defaultValue);
    public static float GetFloat(string key, float defaultValue = 0f) => Get(key, defaultValue);
    public static string GetString(string key, string defaultValue = "") => Get(key, defaultValue);
    public static bool HasKey(string key) { lock (gate) return Values.ContainsKey(key); }
    public static void DeleteKey(string key) { lock (gate) { if (Values.Remove(key)) dirty = true; } }
    public static void DeleteAll() { lock (gate) { Values.Clear(); dirty = true; } }

    /// <summary>Writes the prefs to disk if anything changed (written to a temporary file, then moved into place).</summary>
    public static void Save()
    {
        lock (gate)
        {
            if (!dirty || values == null) return;
            string file = FilePath, temp = file + ".tmp";
            Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
            using (var stream = File.Create(temp))
            using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = true }))
            {
                w.WriteStartObject();
                foreach (var (k, v) in values.OrderBy(p => p.Key, StringComparer.Ordinal))
                    switch (v)
                    {
                        case int i: w.WriteNumber(k, i); break;
                        case float f: w.WriteStartObject(k); w.WriteNumber("f", f); w.WriteEndObject(); break;   // kept apart from ints
                        case string s: w.WriteString(k, s); break;
                    }
                w.WriteEndObject();
            }
            File.Move(temp, file, overwrite: true);
            dirty = false;
        }
    }

    /// <summary>Forgets what's in memory (tests; a different <see cref="path"/>).</summary>
    public static void Reload() { lock (gate) { values = null; dirty = false; } }
}
