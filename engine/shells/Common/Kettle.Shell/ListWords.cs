using System.Globalization;
using Kettle.Kernel;

namespace Kettle.Shells;

/// <summary>A change to a list or a nested class in words, not JSON: "added Mill", "removed row 2", "Well · Wait 2.5 →
/// 3". Toasts and History use it for a field whose value is a list (not a vector) or a nested class.</summary>
public static class ListWords
{
    /// <summary>Whether a field's change is a list's or a nested class's (either side).</summary>
    public static bool Applies(Value old, Value now) => Roomy(old) || Roomy(now);

    static bool Roomy(Value v) => v != null && (v.Kind == ValueKind.Array && !v.TryVector3(out _) || v.Kind == ValueKind.Object && !v.IsRef);

    /// <summary>The field's name as a person says it: "jumpHeight" → "Jump height".</summary>
    public static string Title(string field)
    {
        if (string.IsNullOrEmpty(field)) return field;
        var b = new System.Text.StringBuilder(field.Length + 4);
        for (int i = 0; i < field.Length; i++)
        {
            char ch = field[i];
            if (ch == '_') { b.Append(' '); continue; }
            if (i > 0 && char.IsUpper(ch) && !char.IsUpper(field[i - 1])) { b.Append(' '); b.Append(char.ToLowerInvariant(ch)); continue; }
            b.Append(i == 0 ? char.ToUpperInvariant(ch) : ch);
        }
        return b.ToString();
    }

    /// <summary>A field's name in a sentence: "fogGroundHeight" → "fog ground height" (Unity's own words for the
    /// transform's: position, rotation, scale).</summary>
    public static string Words(string field) => field switch
    {
        "localPosition" => "position", "localRotation" => "rotation", "localScale" => "scale",
        null or "" => field,
        _ => char.ToLowerInvariant(Title(field)[0]) + Title(field)[1..],
    };

    /// <summary>What changed between two values of a list or a nested class.</summary>
    public static string Change(Value old, Value now)
    {
        bool hadNone = old == null || old.IsNull, hasNone = now == null || now.IsNull;
        if (hadNone && !hasNone) return "set to " + Size(now);
        if (hasNone) return "cleared";
        if (old.Kind == ValueKind.Object && now.Kind == ValueKind.Object) return Members(old, now) ?? "changed";
        if (old.Kind != ValueKind.Array || now.Kind != ValueKind.Array) return $"{Size(old)} → {Size(now)}";
        int a = old.Count, b = now.Count, first = 0;
        while (first < a && first < b && Value.Same(old[first], now[first])) first++;
        if (first == a && first == b) return "unchanged";
        if (b == a + 1 && Tail(old, first, now, first + 1)) return first == a ? "added " + Label(now, first) : $"added {Label(now, first)} at row {first}";
        if (a == b + 1 && Tail(old, first + 1, now, first)) return "removed " + Label(old, first);
        if (a == b)
        {
            int last = a - 1;
            while (last > first && Value.Same(old[last], now[last])) last--;
            if (last == first)
            {
                var o = old[first]; var n = now[first];
                if (o.Kind == ValueKind.Object && n.Kind == ValueKind.Object && Members(o, n) is { } m) return $"{Label(old, first)} · {m}";
                return $"row {first} {Item(o)} → {Item(n)}";
            }
            return $"changed rows {first}–{last}";
        }
        return $"{Size(old)} → {Size(now)}";
    }

    static bool Tail(Value a, int i, Value b, int j)
    {
        if (a.Count - i != b.Count - j) return false;
        for (; i < a.Count; i++, j++) if (!Value.Same(a[i], b[j])) return false;
        return true;
    }

    /// <summary>One member changed: "Wait 2.5 → 3"; else null.</summary>
    static string Members(Value o, Value n)
    {
        if (o.Count != n.Count) return null;
        int at = -1;
        for (int i = 0; i < o.Count; i++)
        {
            if (o.KeyAt(i) != n.KeyAt(i)) return null;
            if (Value.Same(o[i], n[i])) continue;
            if (at >= 0) return null;
            at = i;
        }
        return at < 0 ? null : $"{Title(o.KeyAt(at))} {Item(o[at])} → {Item(n[at])}";
    }

    /// <summary>A row by what it's called (its name, title or id member, or itself when it's a word), else "row N".</summary>
    static string Label(Value list, int i)
    {
        var v = list[i];
        if (v.Kind == ValueKind.String && v.AsString.Length is > 0 and <= 24) return v.AsString;
        if (v.Kind == ValueKind.Object)
            foreach (var key in new[] { "name", "title", "id", "label" })
                if (v.Get(key) is { Kind: ValueKind.String } s && s.AsString.Length is > 0 and <= 24) return s.AsString;
        return "row " + i.ToString(CultureInfo.InvariantCulture);
    }

    static string Size(Value v) => v.Kind switch
    {
        ValueKind.Array => v.Count == 1 ? "1 item" : $"{v.Count} items",
        ValueKind.Object => v.Count == 1 ? "1 field" : $"{v.Count} fields",
        _ => Item(v),
    };

    static string Item(Value v)
    {
        if (v == null || v.IsNull) return "nothing";
        if (v.Kind == ValueKind.String) return FileWord(v.AsString);
        if (v.Kind == ValueKind.Number) return v.AsNumber.ToString("0.###", CultureInfo.InvariantCulture);
        if (v.Kind == ValueKind.Bool) return v.AsBool ? "on" : "off";
        if (v.Kind == ValueKind.Array && v.TryVector3(out var p)) return $"{Lines.N(p.X)}, {Lines.N(p.Y)}, {Lines.N(p.Z)}";
        return Size(v);
    }

    /// <summary>A file named in a value by its name: "Assets/Settings/Atmosphere/Night.asset" → "Night".</summary>
    static string FileWord(string s)
    {
        int slash = s.LastIndexOf('/'), dot = s.LastIndexOf('.');
        return slash > 0 && dot > slash + 1 ? s[(slash + 1)..dot] : s;
    }
}
