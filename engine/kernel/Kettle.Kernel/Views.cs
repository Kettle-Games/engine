namespace Kettle.Kernel;

/// <summary>Pictures and clips of the view, from a host that draws the game (the editor; <c>kettle mcp</c> through it).
/// The kernel's <c>shot</c> and <c>capture</c> commands go here, so shells and agents take them through the command
/// language. Paths are absolute; the commands keep them inside the project's build/ folder.</summary>
public interface IViews
{
    /// <summary>Writes a PNG of the view as it is now. Returns what to say ("path (frame n)").</summary>
    string Shot(string path);
    /// <summary>Starts recording the view, a frame for every game frame, until <see cref="StopCapture"/>.</summary>
    string StartCapture(string path);
    string StopCapture();
    /// <summary>Marks the current frame of the running capture.</summary>
    string Mark(string label);
}

public sealed partial class Kernel
{
    /// <summary>The host's view, when it draws one (null: <c>shot</c> and <c>capture</c> are refused).</summary>
    public IViews Views { get; set; }
}

public sealed partial class CommandText
{
    /// <summary><c>shot NAME.png</c> · <c>capture start [NAME.y4m]</c> · <c>capture stop</c> · <c>capture mark LABEL</c>.
    /// Names are under the project's build/shots and build/captures (never outside it).</summary>
    Answer ViewLine(string verb, Scanner s)
    {
        var views = k.Views ?? throw new CommandError("this host draws no view (the editor does; a headless run needs a renderer)");
        if (verb == "shot")
        {
            string name = s.Text(); s.End();
            if (!name.EndsWith(".png", StringComparison.OrdinalIgnoreCase)) name += ".png";
            return Answer.Yes(views.Shot(BuildPath("shots", name)));
        }
        string sub = s.Word();
        switch (sub)
        {
            case "start":
            {
                string name = s.AtEnd ? DateTime.Now.ToString("yyyy-MM-dd-HHmmss", System.Globalization.CultureInfo.InvariantCulture) + ".y4m" : s.Text();
                s.End();
                if (!name.EndsWith(".y4m", StringComparison.OrdinalIgnoreCase)) name += ".y4m";
                return Answer.Yes("capture → " + views.StartCapture(BuildPath("captures", name)));
            }
            case "stop": s.End(); return Answer.Yes("capture: " + views.StopCapture());
            case "mark": { string label = Unquote(s.Rest()); return Answer.Yes(views.Mark(label.Length == 0 ? "mark" : label)); }
            default: throw new CommandError("capture start [name] | capture stop | capture mark <label>") { Syntax = true };
        }
    }

    string BuildPath(string folder, string name)
    {
        if (k.Workspace.Root == null) throw new CommandError("this workspace has no folder to write into");
        if (Path.IsPathRooted(name) || name.Replace('\\', '/').Split('/').Contains(".."))
            throw new CommandError($"\"{name}\": a name under the project's build/{folder} folder, not a path out of it");
        string path = Path.Combine(k.Workspace.Root, "build", folder, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        return path;
    }
}
