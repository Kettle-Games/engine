using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;

namespace Kettle.Kernel;

/// <summary><c>file set "path" ADDRESS value</c> (and <c>file clear "path" ADDRESS</c>): one field of a project file
/// changed through History, so the library's pane can edit an asset with undo. For a prefab (a scene-format file) the
/// address is <c>Object/Path.Component.field</c>; for a flat JSON asset (a material, a profile, data) it is the
/// top-level key, or a dotted path into it (<c>fields.fogEnd</c>: a converted Unity asset). The file is rewritten in Kettle's own format; undo puts the old value back.</summary>
public sealed class SetFileField : Command
{
    public readonly string Path, Address;
    public readonly Value NewValue;   // null: cleared
    public SetFileField(string path, string address, Value value) { Path = path; Address = address; NewValue = value; }
    public override string Op => "file-set";

    public override Command Apply(Workspace w, List<Delta> deltas)
    {
        var e = w.Files.Get(Path) ?? throw new CommandError($"no file {Path}");
        string abs = w.Abs(Path);
        string text = File.ReadAllText(abs);
        Value old;
        string written;
        if (IsScene(text))
        {
            var data = SceneFormat.Read(text, Path);
            int f = Address.LastIndexOf('.'), c = f > 0 ? Address.LastIndexOf('.', f - 1) : -1;
            if (c <= 0) throw new CommandError($"\"{Address}\": a prefab's field is Object.Component.field");
            string objPath = Address[..c], type = Address[(c + 1)..f], field = Address[(f + 1)..];
            if (field.Length == 0 || field.StartsWith('$')) throw new CommandError($"\"{field}\" is not a field name");
            var o = data.FindPath(objPath) ?? throw new CommandError($"no {objPath} in {Path}");
            var comp = o.Components.FirstOrDefault(x => x.Type == type) ?? throw new CommandError($"{objPath} has no {type} in {Path}");
            old = comp.Get(field);
            comp.Set(field, NewValue);
            written = SceneFormat.Write(data, id => w.Files.Get(id)?.Path);
        }
        else
        {
            if (Address.Length == 0 || Address.StartsWith('$') || Address == "kettle") throw new CommandError($"\"{Address}\" is not a field of {Path}");
            JsonObject root;
            try { root = JsonNode.Parse(text) as JsonObject ?? throw new CommandError($"{Path} isn't a JSON object"); }
            catch (JsonException ex) { throw new CommandError($"{Path}: {ex.Message}"); }
            // "fields.sunColor": a key inside an object (a converted Unity asset keeps its fields under "fields"),
            // when the file has no key with the dot in it
            var at = root;
            string key = Address;
            if (root[Address] == null && Address.IndexOf('.') > 0)
            {
                var parts = Address.Split('.');
                for (int i = 0; i < parts.Length - 1; i++)
                    at = at[parts[i]] as JsonObject ?? throw new CommandError($"{Path} has no {string.Join('.', parts[..(i + 1)])}");
                key = parts[^1];
            }
            old = at[key] is { } node ? Value.ParseJson(node.ToJsonString()) : null;
            if (NewValue == null) at.Remove(key);
            else at[key] = JsonNode.Parse(NewValue.ToJson());
            written = root.ToJsonString(new JsonSerializerOptions { WriteIndented = true }) + "\n";
        }
        File.WriteAllText(abs, written, new UTF8Encoding(false));
        if (!Value.Same(old, NewValue))
            deltas.Add(new Delta(DeltaKind.FileMoved, null, e.Id, Field: Address, Old: old, New: NewValue, Path: Path, OldPath: Path));
        return new SetFileField(Path, Address, old);
    }

    static bool IsScene(string text)
    {
        try { using var doc = JsonDocument.Parse(text); return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("kettle", out var k) && k.ValueKind == JsonValueKind.String && k.GetString() == "scene"; }
        catch (JsonException) { return false; }
    }

    public override string Describe(Workspace w) => NewValue == null ? $"file clear {Path} {Address}" : $"file set {Path} {Address} {NewValue.ToJson()}";
    public override Value ToValue() => Obj(("op", S(Op)), ("path", S(Path)), ("address", S(Address)), ("value", NewValue ?? Value.Null));
    internal static Command From(Value v) => new SetFileField(v.Get("path").AsString, v.Get("address").AsString, v.Get("value") is { IsNull: false } x ? x : null);
}

public sealed partial class CommandText
{
    /// <summary><c>file set "path" ADDRESS value</c> · <c>file clear "path" ADDRESS</c></summary>
    Answer FileSet(Scanner s, Who who, bool clear)
    {
        string path = s.Text();
        string address = s.Word();
        var v = clear ? null : s.Value(k);
        s.End();
        k.Do(new SetFileField(path, address, v), who);
        return Answer.Yes(clear ? $"cleared {address} in {path}" : $"set {address} in {path} to {v.ToJson()}");
    }
}
