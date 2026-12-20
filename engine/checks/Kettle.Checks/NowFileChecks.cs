using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>A data asset of the check's own, as Bards' atmosphere profiles.</summary>
public sealed class NowProfile : ScriptableObject
{
    public float fogEnd = 100;
}

/// <summary><c>now file</c>: with Live edit off, an asset edited while running changes the running game's copy only,
/// until Stop (docs/EditorLook.md). <c>file set</c> is the Live-edit-on path: the file and the running copy both.</summary>
static class NowFileChecks
{
    static string Ok(Kernel.Kernel k, string line)
    {
        var a = k.Run(line, Who.Check);
        Expect.That(a.Ok, $"`{line}` was refused: {a.Text}");
        return a.Text;
    }

    [Check("now-file", Order = 27)]
    static void NowFile()
    {
        string dir = Paths.Scratch("now-file");
        KernelChecks.CopyMeadow(dir);
        string noon = Path.Combine(dir, "prefabs", "Noon.asset");
        File.WriteAllText(noon, "{ \"kettle\": \"asset\", \"type\": \"NowProfile\", \"fields\": { \"fogEnd\": 900 } }\n");
        File.WriteAllText(Path.Combine(dir, "prefabs", "Dusk.asset"), "{ \"kettle\": \"asset\", \"type\": \"NowProfile\", \"fields\": { \"fogEnd\": 300 } }\n");
        using var k = Kernel.Kernel.Open(dir);
        var r = new Runtime { Deterministic = true, Editing = true };
        r.Types.Register(typeof(NowFileChecks).Assembly);
        r.ReadFile = path => File.Exists(Path.Combine(dir, path)) ? File.ReadAllBytes(Path.Combine(dir, path)) : null;
        var live = new LiveBridge(k, r);
        live.Start();
        string Fog() => Value.ParseJson(File.ReadAllText(noon)).Get("fields").Get("fogEnd").ToJson();
        const string path = "prefabs/Noon.asset";

        var p = r.Asset<NowProfile>(path);
        Expect.That(p is { fogEnd: 900 }, "the asset loads with the file's value");
        Expect.That(!k.Run("now file prefabs/nope.asset fields.fogEnd 1", Who.Check).Ok, "a file that isn't there is refused");
        Expect.That(!k.Run("now file prefabs/Dusk.asset fields.fogEnd 1", Who.Check).Ok, "an asset nothing running has loaded is refused");
        Expect.That(!k.Run($"now file {path} fields.nope 1", Who.Check).Ok, "a field it doesn't have is refused");

        // Live edit off: the running copy only, not the file, not History; Stop puts it back
        int undo = k.History.UndoStack.Count;
        string said = Ok(k, $"now file {path} fields.fogEnd 600");
        Expect.Equal(600f, p.fogEnd, "now file changes the running copy");
        Expect.Equal("900", Fog(), "and not the file");
        Expect.Equal(undo, k.History.UndoStack.Count, "nor History");
        Expect.That(r.ChangedForNow(path, "fogEnd") && r.AssetsForNow == 1, "it's counted as a change for now");
        Expect.That(said.Contains("900"), "the answer says what Stop puts back: " + said);
        Ok(k, $"now file {path} fields.fogEnd 650");
        Expect.Equal(650f, p.fogEnd, "a second edit for now");
        r.Stop();
        Expect.Equal(900f, p.fogEnd, "Stop puts the file's value back (the first edit's before, not the second's)");
        Expect.That(!r.ChangedForNow(path, "fogEnd") && r.AssetsForNow == 0, "nothing left for now");

        // Live edit on while running: the file and the running copy; a value for now on that field is forgotten
        r.Play();
        live.Start();
        Ok(k, $"now file {path} fields.fogEnd 500");
        Ok(k, $"file set {path} fields.fogEnd 700");
        Expect.Equal(700f, p.fogEnd, "file set reaches the running copy");
        Expect.Equal("700", Fog(), "and the file");
        Expect.That(!r.ChangedForNow(path, "fogEnd"), "the value for now is forgotten: the file's is the truth");
        r.Stop();
        Expect.Equal(700f, p.fogEnd, "Stop keeps the file's value");
        Ok(k, "undo");
        Expect.Equal(900f, p.fogEnd, "undo reaches the running copy too");
        Expect.Equal("900", Fog(), "and the file");

        Expect.That(!k.Run($"now file {path} fields.fogEnd 1", Who.Check).Ok, "stopped, there's no running game to change for now");
        Note.Add("now file: the running copy only, put back at Stop; file set: the file and the running copy");
    }
}
