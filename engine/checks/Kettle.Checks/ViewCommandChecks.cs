using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>`shot` and `capture` are kernel commands: a host that draws (the editor) takes them through the command
/// language, into the project's build/ folder and nowhere else; a host that doesn't refuses them.</summary>
static class ViewCommandChecks
{
    sealed class Views : IViews
    {
        public readonly List<string> Calls = new();
        public string Shot(string path) { Calls.Add("shot " + path); return "shot → " + path; }
        public string StartCapture(string path) { Calls.Add("start " + path); return path; }
        public string StopCapture() { Calls.Add("stop"); return "stopped"; }
        public string Mark(string label) { Calls.Add("mark " + label); return "marked " + label; }
    }

    [Check("kernel-view-commands", Order = 23)]
    static void ViewCommands()
    {
        string dir = Paths.Scratch("kernel-view-commands");
        KernelChecks.CopyMeadow(dir);
        using var k = Kernel.Kernel.Open(dir);
        var none = k.Run("shot a.png", Who.Script);
        Expect.That(!none.Ok && none.Text.Contains("draws no view"), "no view, no shot: " + none.Text);

        var views = new Views();
        k.Views = views;
        string build = Path.Combine(dir, "build");
        Expect.That(k.Run("shot hill", Who.Script).Ok, "a shot");
        Expect.That(k.Run("capture start ride.y4m", Who.Script).Ok, "a capture starts");
        Expect.That(k.Run("capture mark \"the jump\"", Who.Script).Ok, "a mark");
        Expect.That(k.Run("capture stop", Who.Script).Ok, "a capture stops");
        Expect.Equal(string.Join(" | ", $"shot {Path.Combine(build, "shots", "hill.png")}", $"start {Path.Combine(build, "captures", "ride.y4m")}", "mark the jump", "stop"),
            string.Join(" | ", views.Calls), "what the host was asked");
        foreach (var bad in new[] { "shot ../../escape.png", "shot /tmp/escape.png", "capture start ../x" })
        {
            var a = k.Run(bad, Who.Script);
            Expect.That(!a.Ok && a.Text.Contains("build/"), $"{bad}: refused, inside build/ only: {a.Text}");
        }
        var usage = k.Run("capture go", Who.Script);
        Expect.That(!usage.Ok && usage.Text.Contains("capture stop"), "a wrong capture line names the right ones: " + usage.Text);
        Expect.Equal(4, views.Calls.Count, "nothing more was asked of the host");
        Note.Add("shot, capture start/mark/stop through the kernel into build/; paths out of it refused; no view: refused");
    }
}
