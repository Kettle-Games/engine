using System.Collections;
using System.Diagnostics.CodeAnalysis;
using System.Reflection;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kettle;

/// <summary>
/// An object's saved fields as JSON, as Unity's JsonUtility writes them: public fields and [SerializeField] ones
/// (never [NonSerialized]), nested plain classes and structs, arrays and lists, enums as numbers, vectors and colours
/// as <c>{"x":…}</c> and <c>{"r":…}</c>. Behaviours and assets inside are left out (Unity writes an instance id
/// there; Kettle has none to give).
/// </summary>
[UnconditionalSuppressMessage("Trimming", "IL2067", Justification = "the types written and read are the game's own saved classes, rooted in its build")]
[UnconditionalSuppressMessage("Trimming", "IL2070", Justification = "as above")]
[UnconditionalSuppressMessage("Trimming", "IL2075", Justification = "as above, for the base classes")]
[UnconditionalSuppressMessage("AOT", "IL3050", Justification = "arrays of the game's own field types, which its build makes")]
public static class JsonUtility
{
    public static string ToJson(object obj) => ToJson(obj, false);

    public static string ToJson(object obj, bool prettyPrint)
    {
        if (obj == null) return "";
        using var stream = new MemoryStream();
        using (var w = new Utf8JsonWriter(stream, new JsonWriterOptions { Indented = prettyPrint }))
            WriteObject(w, obj);
        return System.Text.Encoding.UTF8.GetString(stream.ToArray());
    }

    public static T FromJson<T>(string json) => (T)FromJson(json, typeof(T));

    public static object FromJson(string json, Type type)
    {
        if (string.IsNullOrEmpty(json)) return null;
        var node = JsonNode.Parse(json) as JsonObject ?? throw new ArgumentException("JsonUtility: the JSON isn't an object");
        object target = Activator.CreateInstance(type);
        Fill(node, ref target, type);
        return target;
    }

    /// <summary>Sets the fields the JSON names on an object that exists; the rest keep their values.</summary>
    public static void FromJsonOverwrite(string json, object objectToOverwrite)
    {
        if (string.IsNullOrEmpty(json) || objectToOverwrite == null) return;
        if (JsonNode.Parse(json) is not JsonObject node) throw new ArgumentException("JsonUtility: the JSON isn't an object");
        if (objectToOverwrite.GetType().IsValueType) throw new ArgumentException("JsonUtility: can't overwrite a struct in place");
        Fill(node, ref objectToOverwrite, objectToOverwrite.GetType());
    }

    // ---- members ----

    readonly record struct Member(string Name, Type Type, Func<object, object> Get, Action<object, object> Set);
    // weak: a script's type kept here would keep its whole assembly after a reload
    static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Type, Member[]> members = new();
    static JsonUtility() => ScriptHandlers.Cache(members.Clear);

    static Member[] MembersOf(Type t)
    {
        lock (members)
        {
            if (members.TryGetValue(t, out var known)) return known;
            var list = new List<Member>();
            bool numerics = t.Namespace == "System.Numerics";
            for (var at = t; at != null && at != typeof(object) && at != typeof(ValueType); at = at.BaseType)
            {
                foreach (var f in at.GetFields(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.DeclaredOnly))
                {
                    if (f.GetCustomAttribute<NonSerializedAttribute>() != null || f.IsInitOnly || f.Name.Contains('<')) continue;
                    if (!f.IsPublic && f.GetCustomAttribute<SerializeFieldAttribute>() == null) continue;
                    string name = numerics ? f.Name.ToLowerInvariant() : f.Name;
                    list.Add(new Member(name, f.FieldType, f.GetValue, f.SetValue));
                }
            }
            // record structs (Color, Rect, Vector2Int…): their positional properties
            if (list.Count == 0 && t.IsValueType)
                foreach (var p in t.GetProperties(BindingFlags.Instance | BindingFlags.Public))
                    if (p.CanRead && p.CanWrite && p.GetIndexParameters().Length == 0 && p.SetMethod.IsPublic)
                        list.Add(new Member(p.Name, p.PropertyType, p.GetValue, p.SetValue));
            var made = list.ToArray();
            members.AddOrUpdate(t, made);
            return made;
        }
    }

    // ---- writing ----

    static void WriteObject(Utf8JsonWriter w, object obj)
    {
        w.WriteStartObject();
        foreach (var m in MembersOf(obj.GetType()))
        {
            if (!Writable(m.Type)) continue;
            w.WritePropertyName(m.Name);
            WriteValue(w, m.Get(obj), m.Type);
        }
        w.WriteEndObject();
    }

    static bool Writable(Type t) =>
        !typeof(Object).IsAssignableFrom(t) && !typeof(Delegate).IsAssignableFrom(t) && !t.IsPointer
        && (ElementOf(t) is not { } e || (!typeof(Object).IsAssignableFrom(e) && ElementOf(e) == null));

    static Type ElementOf(Type t) =>
        t.IsArray ? t.GetElementType()
        : t.IsGenericType && t.GetGenericTypeDefinition() == typeof(List<>) ? t.GetGenericArguments()[0]
        : null;

    static void WriteValue(Utf8JsonWriter w, object v, Type t)
    {
        switch (v)
        {
            case null when t == typeof(string): w.WriteStringValue(""); return;
            case null when ElementOf(t) != null: w.WriteStartArray(); w.WriteEndArray(); return;
            case null when !t.IsValueType:
                // Unity writes a missing plain object as one with default fields
                if (t.GetConstructor(Type.EmptyTypes) is { } ctor) WriteObject(w, ctor.Invoke(null)); else w.WriteNullValue();
                return;
            case string s: w.WriteStringValue(s); return;
            case bool b: w.WriteBooleanValue(b); return;
            case float f: w.WriteNumberValue(f); return;
            case double d: w.WriteNumberValue(d); return;
            case Enum e: w.WriteNumberValue(Convert.ToInt64(e)); return;
            case char c: w.WriteNumberValue(c); return;
            case byte or sbyte or short or ushort or int or uint or long: w.WriteNumberValue(Convert.ToInt64(v)); return;
            case ulong u: w.WriteNumberValue(u); return;
            case decimal m: w.WriteNumberValue(m); return;
        }
        if (ElementOf(t) is { } element)
        {
            w.WriteStartArray();
            foreach (var item in (IEnumerable)v) WriteValue(w, item, element);
            w.WriteEndArray();
            return;
        }
        WriteObject(w, v);
    }

    // ---- reading ----

    static void Fill(JsonObject node, ref object target, Type t)
    {
        foreach (var m in MembersOf(t))
        {
            if (!node.TryGetPropertyValue(m.Name, out var value) || !Writable(m.Type)) continue;
            m.Set(target, Read(value, m.Type, m.Get(target)));
        }
    }

    static object Read(JsonNode node, Type t, object existing)
    {
        if (node == null) return t.IsValueType ? Activator.CreateInstance(t) : null;
        if (t == typeof(string)) return node.GetValueKind() == JsonValueKind.String ? node.GetValue<string>() : node.ToJsonString();
        if (t == typeof(bool)) return node.GetValueKind() == JsonValueKind.True || (node.GetValueKind() == JsonValueKind.Number && node.GetValue<double>() != 0);
        if (t.IsEnum) return Enum.ToObject(t, node.GetValueKind() == JsonValueKind.String ? Convert.ToInt64(Enum.Parse(t, node.GetValue<string>())) : node.GetValue<long>());
        if (t.IsPrimitive || t == typeof(decimal)) return Convert.ChangeType(node.GetValue<double>(), t, System.Globalization.CultureInfo.InvariantCulture);
        if (ElementOf(t) is { } element)
        {
            if (node is not JsonArray array) return existing;
            if (t.IsArray)
            {
                var result = Array.CreateInstance(element, array.Count);
                for (int i = 0; i < array.Count; i++) result.SetValue(Read(array[i], element, null), i);
                return result;
            }
            var list = (IList)Activator.CreateInstance(t);
            foreach (var item in array) list.Add(Read(item, element, null));
            return list;
        }
        if (node is not JsonObject obj) return existing;
        object target = existing ?? Activator.CreateInstance(t);
        Fill(obj, ref target, t);
        return target;
    }
}
