using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary><c>file set</c>: one field of a prefab or a flat JSON asset, through History (undo, redo), the file
/// rewritten and read back.</summary>
static class FileSetChecks
{
    static string Ok(Kernel.Kernel k, string line)
    {
        var a = k.Run(line, Who.Check);
        Expect.That(a.Ok, $"`{line}` was refused: {a.Text}");
        return a.Text;
    }

    [Check("file-set", Order = 27)]
    static void FileSet()
    {
        string dir = Paths.Scratch("file-set");
        KernelChecks.CopyMeadow(dir);
        File.WriteAllText(Path.Combine(dir, "prefabs", "grass.material.json"), "{ \"kettle\": \"material\", \"color\": \"#55AA44\", \"roughness\": 0.8 }\n");
        using var k = Kernel.Kernel.Open(dir);
        string pine = Path.Combine(dir, "prefabs", "pine.prefab.json");
        string Crown() => SceneFormat.Load(pine).FindPath("Pine/Crown").Components.First(c => c.Type == "Shape").Get("color")?.ToJson();

        // a prefab's field
        int undo = k.History.UndoStack.Count;
        Ok(k, "file set prefabs/pine.prefab.json Pine/Crown.Shape.color \"#3A8040\"");
        Expect.Equal("\"#3A8040\"", Crown(), "the crown's colour in the prefab file");
        Expect.Equal(undo + 1, k.History.UndoStack.Count, "one step in History");
        Ok(k, "undo");
        Expect.Equal("\"#2F6B3A\"", Crown(), "undo puts the old colour back");
        Ok(k, "redo");
        Expect.Equal("\"#3A8040\"", Crown(), "redo again");
        Ok(k, "file clear prefabs/pine.prefab.json Pine/Crown.Shape.color");
        Expect.Equal(null, Crown(), "clear removes the field (the default)");
        Ok(k, "undo");
        Expect.That(!k.Run("file set prefabs/pine.prefab.json Pine/Nope.Shape.color 1", Who.Check).Ok, "an object that isn't there is refused");
        Expect.That(!k.Run("file set prefabs/pine.prefab.json Pine/Crown.Light.color 1", Who.Check).Ok, "a component that isn't there is refused");

        // a flat asset's key
        string mat = Path.Combine(dir, "prefabs", "grass.material.json");
        Ok(k, "file set prefabs/grass.material.json roughness 0.3");
        Expect.That(Value.ParseJson(File.ReadAllText(mat)).Get("roughness").ToJson() == "0.3", "a material's key: " + File.ReadAllText(mat));
        Ok(k, "undo");
        Expect.That(Value.ParseJson(File.ReadAllText(mat)).Get("roughness").ToJson() == "0.8", "and back");
        Expect.That(!k.Run("file set prefabs/grass.material.json kettle 1", Who.Check).Ok, "the format's own key is refused");
        Note.Add("file set/clear: a prefab's Object.Component.field or an asset's key, through History");
    }
}
