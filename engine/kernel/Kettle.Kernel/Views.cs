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
    /// <summary>Saves the replay buffer's last seconds into <paramref name="folder"/> and renders them offline (in the
    /// background: its manifest.json says when it's done). A host with no replay buffer refuses.</summary>
    string Clip(string folder, ClipOptions options) => throw new CommandError("this host keeps no replay buffer");
    /// <summary>Draws a change's before and after from one camera framing what changed (goal 9) into
    /// <paramref name="folder"/>: before.png, after.png, compare.png. Returns compare.png's path, or null when this
    /// host can't draw (the words are still given).</summary>
    string ChangePictures(ChangeView view, string folder) => null;
}

/// <summary>A clip's choices: its last <see cref="Seconds"/> of play, a social preset's shape (vertical, square, wide;
/// null for the view's own), the UI drawn or not, and an MP4 beside the masters where ffmpeg is installed.</summary>
public sealed record ClipOptions(double Seconds, string Social, bool Ui, bool Mp4);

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
            case "clip" or "social": return ClipLine(views, sub, s);
            default: throw new CommandError("capture start [name] | capture stop | capture mark <label> | capture clip [seconds] [no-ui] [mp4] [as <name>] | capture social vertical|square|wide [seconds] [no-ui] [mp4] [as <name>]") { Syntax = true };
        }
    }

    /// <summary><c>capture clip [SECONDS] [no-ui] [mp4] [as NAME]</c> (30 s by default) and <c>capture social
    /// vertical|square|wide [SECONDS] …</c> (the preset's longest by default): into build/clips/NAME.</summary>
    Answer ClipLine(IViews views, string sub, Scanner s)
    {
        string social = null;
        if (sub == "social")
        {
            social = s.AtEnd ? throw new CommandError("capture social vertical|square|wide [seconds] [no-ui] [mp4] [as <name>]") { Syntax = true } : s.Word();
            if (social is not ("vertical" or "square" or "wide" or "9:16" or "1:1" or "16:9")) throw new CommandError($"no social preset \"{social}\": vertical, square or wide");
        }
        double seconds = social == null ? 30 : double.PositiveInfinity;
        bool ui = true, mp4 = false;
        string name = null;
        while (!s.AtEnd)
        {
            string w = s.Word();
            if (w == "no-ui") ui = false;
            else if (w == "mp4") mp4 = true;
            else if (w == "as") name = s.Text();
            else if (double.TryParse(w, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out double sec) && sec > 0) seconds = sec;
            else throw new CommandError($"\"{w}\": seconds, no-ui, mp4 or as <name>") { Syntax = true };
        }
        name ??= (social ?? "clip") + "-" + DateTime.Now.ToString("yyyy-MM-dd-HHmmss", System.Globalization.CultureInfo.InvariantCulture);
        string folder = BuildPath("clips", name);
        Directory.CreateDirectory(folder);
        return Answer.Yes(views.Clip(folder, new ClipOptions(seconds, social, ui, mp4)));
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
