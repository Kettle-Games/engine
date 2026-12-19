using System.Diagnostics;
using Kettle;
using Kettle.Platform;

// kettle-player: runs a built game from the content folder beside it. No editor code is in this program.
var sw = Stopwatch.StartNew();
if (args.Contains("--version")) { Console.WriteLine($"kettle-player {KettleInfo.Version} {PlatformInfo.Describe()}"); return 0; }
string content = ArgValue(args, "--content") ?? Path.Combine(AppContext.BaseDirectory, "content");
try
{
    var project = Project.Load(content);
    Log.Info($"kettle-player {KettleInfo.Version}: {project.Name} on {PlatformInfo.Describe()}");
    Log.Info($"start scene: {project.StartScene}");
    Log.Info($"startup: {sw.Elapsed.TotalMilliseconds:F1} ms");
    return 0;
}
catch (Exception e)
{
    Log.Error(e.Message);
    return 1;
}

static string ArgValue(string[] a, string name)
{
    int i = Array.IndexOf(a, name);
    return i >= 0 && i + 1 < a.Length ? a[i + 1] : null;
}
