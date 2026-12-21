using System.Globalization;
using Kettle.Terrain;

namespace Kettle.Kernel;

/// <summary>
/// <c>file-terrain-layer</c>: one change to a terrain file's edit layer, the strokes kept as they are: shown or
/// hidden (<c>visible</c>), faded (<c>opacity</c>, 0..1), renamed (<c>name</c>), moved to another place in the order
/// (<c>index</c>: later layers apply over earlier ones), or added and deleted whole (<c>layer</c>: the layer's JSON as
/// the file writes it, or null to delete). Undo is the same command with the old value. The live terrain reads the
/// file again (heights, paint, grass and props from every visible layer, in order).
/// </summary>
public sealed class TerrainLayerEdit : Command
{
    public readonly string Path, Layer, Field;   // Field: "visible", "opacity", "name", "index" or "layer"
    public readonly Value To;
    public readonly int At;   // "layer": where it goes (-1: the end)
    public TerrainLayerEdit(string path, string layer, string field, Value to, int at = -1)
    { Path = path; Layer = layer; Field = field; To = to; At = at; }
    public override string Op => "file-terrain-layer";

    public override Command Apply(Workspace w, List<Delta> deltas)
    {
        var e = w.Files.Get(Path) ?? throw new CommandError($"no file {Path}");
        var f = TerrainBrush.Read(w, Path);
        int i = f.Layers.FindIndex(l => l.Name == Layer);
        var l = i >= 0 ? f.Layers[i] : null;
        if (Field != "layer" || To.IsNull)
            if (l == null) throw new CommandError($"{Path} has no layer \"{Layer}\" ({Names(f)})");
        Command undo;
        Value old, now;
        switch (Field)
        {
            case "visible":
            {
                bool v = To.Kind == ValueKind.Bool ? To.AsBool : throw new CommandError("visible is true or false");
                old = Value.Of(l.Visible); l.Visible = v; now = To;
                undo = new TerrainLayerEdit(Path, Layer, Field, old);
                break;
            }
            case "opacity":
            {
                if (To.Kind != ValueKind.Number || !double.IsFinite(To.AsNumber)) throw new CommandError("opacity is a number, 0..1");
                float v = Math.Clamp((float)To.AsNumber, 0, 1);
                old = Value.Of(l.Opacity); l.Opacity = v; now = Value.Of(v);
                undo = new TerrainLayerEdit(Path, Layer, Field, old);
                break;
            }
            case "name":
            {
                string n = To.Kind == ValueKind.String && !string.IsNullOrWhiteSpace(To.AsString) ? To.AsString : throw new CommandError("a layer's name is some text");
                if (n != Layer && f.Layers.Any(x => x.Name == n)) throw new CommandError($"{Path} has a layer \"{n}\" already");
                old = Value.Of(Layer); l.Name = n; now = To;
                undo = new TerrainLayerEdit(Path, n, Field, old);
                break;
            }
            case "index":
            {
                if (To.Kind != ValueKind.Number) throw new CommandError("a layer's place is a number (0: applied first)");
                int to = Math.Clamp((int)To.AsNumber, 0, f.Layers.Count - 1);
                old = Value.Of(i); f.Layers.RemoveAt(i); f.Layers.Insert(to, l); now = Value.Of(to);
                undo = new TerrainLayerEdit(Path, Layer, Field, old);
                break;
            }
            case "layer" when To.IsNull:
            {
                old = Value.ParseJson(TerrainFile.LayerToJson(l)); f.Layers.RemoveAt(i); now = Value.Null;
                undo = new TerrainLayerEdit(Path, Layer, Field, old, i);
                break;
            }
            case "layer":
            {
                if (l != null) throw new CommandError($"{Path} has a layer \"{Layer}\" already");
                TerrainEditLayer made;
                try { made = TerrainFile.LayerFromJson(To.ToJson()); }
                catch (Exception ex) when (ex is InvalidDataException or System.Text.Json.JsonException or InvalidOperationException or KeyNotFoundException) { throw new CommandError("a layer: " + ex.Message); }
                made.Name = Layer;
                int at = At < 0 || At > f.Layers.Count ? f.Layers.Count : At;
                f.Layers.Insert(at, made);
                old = Value.Null; now = To;
                undo = new TerrainLayerEdit(Path, Layer, Field, Value.Null);
                break;
            }
            default: throw new CommandError($"a terrain layer has visible, opacity, name, index and layer, not \"{Field}\"");
        }
        TerrainBrush.Write(w, Path, f);
        deltas.Add(new Delta(DeltaKind.FileMoved, null, e.Id, Field: "terrain layer",
            Old: Obj(("layer", S(Layer)), ("field", S(Field)), ("value", old)), New: Obj(("layer", S(Field == "name" ? now.AsString : Layer)), ("field", S(Field)), ("value", now)),
            Path: Path, OldPath: Path));
        return undo;
    }

    static string Names(TerrainFile f) => f.Layers.Count == 0 ? "it has none" : "it has " + string.Join(", ", f.Layers.Select(x => $"\"{x.Name}\""));

    public override string Describe(Workspace w) => Field switch
    {
        "visible" => $"terrain layer \"{Layer}\" of {Path} {(To.Kind == ValueKind.Bool && To.AsBool ? "shown" : "hidden")}",
        "opacity" => $"terrain layer \"{Layer}\" of {Path} at {(To.Kind == ValueKind.Number ? To.AsNumber.ToString("0.##", CultureInfo.InvariantCulture) : "?")} opacity",
        "name" => $"terrain layer \"{Layer}\" of {Path} renamed \"{To.AsString}\"",
        "index" => $"terrain layer \"{Layer}\" of {Path} moved to {To.AsNumber}",
        _ => To.IsNull ? $"terrain layer \"{Layer}\" deleted from {Path}" : $"terrain layer \"{Layer}\" added to {Path}",
    };

    public override Value ToValue() => Obj(("op", S(Op)), ("path", S(Path)), ("layer", S(Layer)), ("field", S(Field)), ("to", To ?? Value.Null), ("at", Value.Of(At)));
    internal static Command From(Value v) => new TerrainLayerEdit(v.Get("path").AsString, v.Get("layer").AsString, v.Get("field").AsString,
        v.Get("to") ?? Value.Null, v.Get("at") is { Kind: ValueKind.Number } a ? (int)a.AsNumber : -1);
}
