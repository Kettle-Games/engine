using Kettle.Kernel;
using Kettle.Render;

namespace Kettle.Checks;

/// <summary>Kernel answers an agent can act on: a refusal says what would work (the usage, the nearest name, the
/// fields a type has), and a field, value or type the game doesn't have is refused rather than saved.</summary>
static class AnswerChecks
{
    [Check("kernel-answers", Order = 22)]
    static void Answers()
    {
        string dir = Paths.Scratch("kernel-answers");
        KernelChecks.CopyMeadow(dir);
        using var k = Kernel.Kernel.Open(dir);
        Expect.That(k.Run("open scenes/meadow.scene.json", Who.Script).Ok, "Meadow opens");
        string oak = k.Scene.PathOf(k.Scene.Objects.First(o => o.Name == "Oak").Id);

        void No(string line, params string[] says)
        {
            var a = k.Run(line, Who.Script);
            Expect.That(!a.Ok, $"refused: {line} (answered {a.Text})");
            foreach (var s in says) Expect.That(a.Text.Contains(s), $"{line}: the refusal names \"{s}\": {a.Text}");
        }

        // refusals that say what works (no game needed)
        No("create Pine at (2, 0, 3)", "child index", "localPosition=(x, y, z)", "place");
        No("open nope.scene.json", "no scene nope.scene.json", "scenes/meadow.scene.json");
        Expect.That(oak.Contains('/'), "Meadow's oak is under World: " + oak);
        No("delete Oak", "did you mean", oak);
        No($"set {oak}.Transfrom.localPosition (1, 2, 3)", "did you mean Transform", "it has Transform");
        No("place prefabs/lamp.prefab.json at 4 0 1", "at takes (x, y, z)");
        No($"rename {oak}", "usage: rename <obj> <name>");
        No("create", "usage: create <name>");
        No("step", "play first");
        No("frobnicate", "help lists them");
        No("selec Oak", "did you mean select");
        No("file move nope.txt x.txt", "no file nope.txt", "files lists them");
        No("place prefabs/lamp.json", "did you mean prefabs/lamp.prefab.json");

        // with the game's types: a field, a value or a type it doesn't have is refused
        var runtime = new Runtime { Deterministic = true };
        RenderModule.Register(runtime.Types);
        new LiveBridge(k, runtime).Start();
        No($"set {oak}.Transform.position (1, 0, 2)", "Transform has no field position", "localPosition");
        No($"set {oak}.Transform.localPosition 5", "doesn't fit a Vector3");
        No($"set {oak}.Transform.localPosition (1, 0)", "doesn't fit a Vector3");
        string shaped = k.Scene.FindPath(oak).Components.FirstOrDefault(c => c.Type == "Shape") != null ? oak
            : k.Scene.PathOf(k.Scene.Objects.First(o => o.Components.Any(c => c.Type == "Shape")).Id);
        No($"set {shaped}.Shape.color red", "isn't a colour");
        No($"add {oak} Nope", "no component type Nope");
        No($"add {oak} Shap", "did you mean Shape");
        No("count Nope", "no component type Nope");
        No($"get {shaped}.Shape.colour", "Shape has no field colour", "did you mean color");
        No($"create Pine with Transform localPositon=(1, 2, 3)", "did you mean localPosition");

        // what fits still goes in
        Expect.That(k.Run($"set {oak}.Transform.localPosition (1, 0, 2)", Who.Script).Ok, "a 3-vector into localPosition");
        Expect.That(k.Run($"set {shaped}.Shape.color #7DB35A", Who.Script).Ok, "a colour into a colour");
        Expect.That(k.Run("create Pine at 0 with Transform localPosition=(1, 2, 3)", Who.Script).Ok, "create at a child index");
        Expect.That(k.Run("count Shape", Who.Script).Ok, "count a known type");
        Note.Add("21 refusals, each naming what works; what fits still goes in");
    }
}
