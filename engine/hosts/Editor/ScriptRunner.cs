using System.Globalization;
using Kettle;
using Kettle.Kernel;
using Kettle.Platform;

/// <summary>Runs a <c>.kcmd</c> script against a session. Every line is a command-language line for the kernel
/// (`create`, `set`, `save`, `expect` …) except these, which the host handles:
/// <code>
/// wait N                 run N frames
/// hold NAME [VALUE]      hold an axis at VALUE (default 1) or a button down, until released
/// release NAME|all       let go
/// press NAME             press a button for one frame
/// shot FILE              screenshot of the active scene (into the output folder)
/// dump FILE              the live state of the active scene, as a scene file
/// # …                    a comment
/// </code>
/// Stops at the first refused line. Input lines change only the live game, never the saved data.</summary>
sealed class ScriptRunner
{
    readonly Session s;
    readonly string[] lines;
    readonly string output;
    int next;
    public int Line => next;
    public string Failure { get; private set; }
    public int Commands { get; private set; }
    public int Frames { get; private set; }
    public readonly List<string> Written = new();

    public ScriptRunner(Session session, string[] lines, string output)
    {
        s = session; this.lines = lines; this.output = output;
        Input.Clear();
    }

    public bool Done => next >= lines.Length || Failure != null;

    /// <summary>Runs lines until a <c>wait</c> (returns its frame count) or the end (returns 0).</summary>
    public int Advance()
    {
        while (!Done)
        {
            int number = next + 1;
            string line = lines[next++].Trim();
            if (line.Length == 0 || line[0] == '#') continue;
            try
            {
                int wait = Host(line);
                if (wait >= 0) { if (wait > 0) { Frames += wait; return wait; } continue; }
                var a = s.Kernel.Run(line, Who.Script);
                Commands++;
                if (a.Text.Length > 0) Console.WriteLine($"{number,4}  {line}\n      {a}");
                if (!a.Ok) Failure = $"line {number}: `{line}` was refused: {a.Text}";
            }
            catch (Exception e) when (e is FormatException or IOException or InvalidOperationException or ArgumentException)
            {
                Failure = $"line {number}: `{line}`: {e.Message}";
            }
        }
        return 0;
    }

    /// <summary>A host line: returns the frames to wait (0 for none), or -1 if the line is for the kernel.</summary>
    int Host(string line)
    {
        var w = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        switch (w[0])
        {
            case "wait":
                if (w.Length != 2 || !int.TryParse(w[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) || n < 1)
                    throw new FormatException("wait takes a number of frames (1 or more)");
                return n;
            case "hold":
            {
                if (w.Length is < 2 or > 3) throw new FormatException("hold NAME [VALUE]");
                float v = w.Length == 3 ? float.Parse(w[2], CultureInfo.InvariantCulture) : 1;
                Input.SetAxis(w[1], v);
                Input.SetButton(w[1], v != 0);
                return 0;
            }
            case "release":
                if (w.Length != 2) throw new FormatException("release NAME|all");
                if (w[1] == "all") Input.Clear(); else { Input.SetAxis(w[1], 0); Input.SetButton(w[1], false); }
                return 0;
            case "press":
                if (w.Length != 2) throw new FormatException("press NAME");
                Input.Tap(w[1]);
                return 0;
            case "shot":
            {
                if (w.Length != 2) throw new FormatException("shot FILE");
                var scene = s.Live.Active ?? throw new InvalidOperationException("no scene is running");
                if (s.Renderer == null) throw new InvalidOperationException("no renderer (run without --no-render)");
                string path = Out(w[1]);
                GpuDevice.WritePng(path, s.Renderer.RenderAndRead(scene), s.Device.Width, s.Device.Height);
                Console.WriteLine($"      shot → {path} (frame {s.Runtime.Frame})");
                return 0;
            }
            case "dump":
            {
                if (w.Length != 2) throw new FormatException("dump FILE");
                var scene = s.Live.Active ?? throw new InvalidOperationException("no scene is running");
                string path = Out(w[1]);
                File.WriteAllText(path, SceneFormat.Write(scene.Dump()));
                Console.WriteLine($"      state → {path} (frame {s.Runtime.Frame})");
                return 0;
            }
            default: return -1;
        }
    }

    string Out(string file)
    {
        string path = Path.GetFullPath(Path.Combine(output, file));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Written.Add(path);
        return path;
    }
}
