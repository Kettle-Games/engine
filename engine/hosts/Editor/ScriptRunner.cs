using System.Globalization;
using Kettle;
using Kettle.Kernel;
using Kettle.Platform;

/// <summary>Runs a <c>.kcmd</c> script against a session. Every line is a command-language line for the kernel
/// (`create`, `set`, `save`, `expect` …) except these, which the host handles:
/// <code>
/// frames N               run N frames (also: wait N)
/// hold NAME [VALUE]      hold an axis at VALUE (default 1) or a button down, until released
/// release NAME|all       let go
/// press NAME             press a button for one frame
/// shot FILE              screenshot of the active scene (into the output folder)
/// dump FILE              the live state of the active scene, as a scene file
/// shell NAME|none        switch the editor shell (studio, level, template, director …: every one found)
/// type TEXT              type into the text field that has the keyboard (click one first)
/// key NAME[+NAME]        press editing keys: enter, escape, backspace, tab, delete, ctrl+z, ctrl+s …
/// drag LABEL by DX DY    press on a widget or handle (e.g. "move x"), move, release · drag at X Y to X Y · [held] keeps it down (drop lets go)
/// orbit by DX DY         the scene view's camera: Alt + left-drag from the view's middle (orbit the pivot);
/// look|pan|zoom by DX DY   right-drag (look), middle-drag (pan), Alt + right-drag (zoom)
/// fly KEYS FRAMES        right button held with view keys (w+a+shift …) held for FRAMES frames
/// wheel N [fly]          the wheel over the view (with "fly": while the right button is held, the fly speed)
/// pinch A B [by DX DY]   two fingers on the view's middle, A points apart, spread to B apart (and moved together)
/// frame                  press F (frame the selection) and let the move finish
/// hover LABEL | at X Y   rest the pointer there for 30 frames (handles fade in near the selection)
/// theme NAME|FILE        use an editor theme (frost, dark, or a .theme.json file)
/// panels focus|all       only what's needed (a top pill, the inspector on selection, toasts), or every panel
/// click LABEL            click a shell's widget by its label (Pine, Select, x +, …)
/// click cell X Z         click the shell's view at a world point
/// click at X Y           click at a screen point (pixels)
/// reload                 compile the scripts again and swap them in (a compile error keeps the old code)
/// write FILE <<END … END  write a project file (lines up to END) — for scripts that change code
/// wav FILE               the sound so far (headless sessions render it in step with the frames)
/// snapshot FILE          the kernel's state (history, selection, saved and live scene) as JSON
/// sync                   (shared session) wait until the server has handled everything sent so far
/// await N                (shared session) wait until the shared order reaches edit N
/// capture start FILE     capture the view from now on (async readback; FILE.y4m in the output folder)
/// capture stop           finish the capture
/// capture clip|social …  the kernel's: the replay buffer's last seconds rendered offline in the background
/// render replay FILE [frames N] [size WxH] [supersample N] [camera FILE] [layers no-ui] [mp4] [to DIR]
///                        render a recorded run offline (`kettle render`, a separate program) into DIR
/// build TARGET|all [pack] [to DIR]
///                        build the project as saved for a target (or every one this machine builds), optionally packed
/// render shotlist FILE replay FILE [size WxH] [supersample N] [mp4] [to DIR]
///                        render a shot list's shots of a recorded run
/// measure N [LABEL]     run N frames as the headless loop does and print what they cost: the editor's (shell's)
///                        CPU time a frame (mean and worst) and bytes allocated a frame, the game's bytes a frame
/// # …                    a comment
/// </code>
/// Stops at the first refused line. Input lines change only the live game, never the saved data.</summary>
sealed class ScriptRunner
{
    readonly Session s;
    readonly ShellHost shells;
    readonly string[] lines;
    readonly string output;
    int next;
    public int Line => next;
    public string Failure { get; private set; }
    public int Commands { get; private set; }
    public int Frames { get; private set; }
    public readonly List<string> Written = new();
    /// <summary>Who the kernel lines are from (kettle mcp runs them as an agent).</summary>
    public Who Who { get; init; } = Who.Script;

    /// <summary>The headless loop's frames, timed: the shell's frame (UI, picking, hierarchy and inspector) apart from the
    /// game's tick. Bytes are this thread's.</summary>
    void Measure(int n, string label)
    {
        var input = new Kettle.Shells.ShellInput { Pointer = shells.Resting };
        long uiBytes = 0, gameBytes = 0, uiTicks = 0, worst = 0;
        var allocating = new System.Text.StringBuilder();   // the frames that allocated, for a reader looking for why
        int allocatingFrames = 0;
        var clock = new System.Diagnostics.Stopwatch();
        for (int i = 0; i < n; i++)
        {
            s.PumpSession();
            s.FollowGame();
            long a0 = GC.GetAllocatedBytesForCurrentThread();
            s.Runtime.Tick(0);
            long a1 = GC.GetAllocatedBytesForCurrentThread();
            clock.Restart();
            shells.Frame(input);
            clock.Stop();
            long a2 = GC.GetAllocatedBytesForCurrentThread();
            gameBytes += a1 - a0; uiBytes += a2 - a1;
            if (a2 > a1 && allocatingFrames++ < 8) allocating.Append(CultureInfo.InvariantCulture, $" {i}:{a2 - a1}");
            uiTicks += clock.ElapsedTicks; worst = Math.Max(worst, clock.ElapsedTicks);
            Frames++;
        }
        double ms = uiTicks * 1000.0 / System.Diagnostics.Stopwatch.Frequency / n, worstMs = worst * 1000.0 / System.Diagnostics.Stopwatch.Frequency;
        Console.WriteLine(FormattableString.Invariant($"      measure {label}: editor {ms:0.000} ms a frame (worst {worstMs:0.00}), {uiBytes / n} B a frame; game {gameBytes / n} B a frame, over {n} frames"));
        if (allocatingFrames > 0) Console.WriteLine($"        the editor allocated in {allocatingFrames} frames (frame:bytes){allocating}");
        LastMeasure = (ms, worstMs, uiBytes / n, gameBytes / n);
    }

    /// <summary>The last <c>measure</c>: the editor's mean and worst ms a frame, its bytes a frame, the game's bytes a frame.</summary>
    public (double ms, double worstMs, long uiBytes, long gameBytes) LastMeasure { get; private set; }

    /// <param name="keepInput">Keep what an earlier runner held (`hold`): an agent's calls are one script, run in parts.</param>
    public ScriptRunner(Session session, ShellHost shells, string[] lines, string output, bool keepInput = false)
    {
        s = session; this.shells = shells; this.lines = lines; this.output = output;
        if (!keepInput) Input.Clear();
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
                var a = s.Run(line, Who);
                Commands++;
                if (a.Text.Length > 0) Console.WriteLine($"{number,4}  {line}\n      {a}");
                if (!a.Ok) Failure = $"line {number}: `{line}` was refused: {a.Text}";
            }
            catch (Exception e) when (e is FormatException or IOException or InvalidOperationException or ArgumentException or UnauthorizedAccessException)
            {
                Failure = $"line {number}: `{line}`: {e.Message}";
            }
        }
        return 0;
    }

    /// <summary>person NAME [agent] [select PATH,PATH…] [at X Y Z] [doing "WORDS"] [editing PATH.Component.field]
    /// [progress 0.6] [play] [scene PATH] [gone]: someone else in the studio's presence, as a session would show
    /// them (for screenshots of presence without a second editor).</summary>
    void Person(string line)
    {
        if (shells.Current is not Kettle.Shells.Studio.StudioShell studio) throw new InvalidOperationException("person: only the studio shows people");
        var t = new List<string>();
        foreach (System.Text.RegularExpressions.Match m in System.Text.RegularExpressions.Regex.Matches(line, "\"([^\"]*)\"|(\\S+)"))
            t.Add(m.Groups[1].Success ? m.Groups[1].Value : m.Groups[2].Value);
        if (t.Count < 2) throw new FormatException("person NAME [agent] [select PATH,…] [at X Y Z] [doing \"WORDS\"] [editing PATH.Component.field] [progress N] [play] [scene PATH] [gone]");
        bool agent = t.Contains("agent");
        var p = studio.People.Add(t[1], agent);
        var scene = s.Kernel.Scene;
        for (int i = 2; i < t.Count; i++)
            switch (t[i])
            {
                case "agent": break;
                case "play": p.Playing = true; break;
                case "gone": p.Online = false; break;
                case "select":
                    p.Selection.Clear();
                    foreach (var path in t[++i].Split(','))
                        p.Selection.Add(scene.FindPath(path)?.Id ?? throw new FormatException("person: no " + path));
                    break;
                case "at": p.Pointer = new System.Numerics.Vector3(F(t[i + 1]), F(t[i + 2]), F(t[i + 3])); i += 3; break;
                case "doing": p.Doing = t[++i]; break;
                case "progress": p.Progress = F(t[++i]); break;
                case "scene": p.Scene = t[++i]; break;
                case "editing":
                {
                    string a = t[++i];
                    int f = a.LastIndexOf('.'), c = a.LastIndexOf('.', f - 1);
                    var o = scene.FindPath(a[..c]) ?? throw new FormatException("person: no " + a[..c]);
                    p.EditingObject = o.Id;
                    p.EditingComponent = o.GetComponent(a[(c + 1)..f])?.Id ?? throw new FormatException("person: no " + a[(c + 1)..f]);
                    p.EditingField = a[(f + 1)..];
                    break;
                }
                default: throw new FormatException("person: what's " + t[i] + "?");
            }
        Console.WriteLine($"      person {p.Name} ({p.Initials}{(agent ? ", agent" : "")}): {p.Selection.Count} selected");
    }

    /// <summary>A host line: returns the frames to wait (0 for none), or -1 if the line is for the kernel.</summary>
    int Host(string line)
    {
        var w = line.Split((char[])null, StringSplitOptions.RemoveEmptyEntries);
        switch (w[0])
        {
            case "as" when w.Length >= 3 && w[1] is "agent" or "me":
            {
                // as agent LINE · as me LINE: a kernel line made by an agent, or by you at this machine (the mouse)
                string rest = line.TrimStart()[2..].TrimStart()[w[1].Length..].Trim();
                var a = s.Run(rest, w[1] == "agent" ? Who.Agent : Who.Mouse);
                Console.WriteLine($"      as {w[1]}: {a}");
                if (!a.Ok) throw new InvalidOperationException($"`{rest}` was refused: {a.Text}");
                return 0;
            }
            case "undo" or "redo" when w.Length == 2 && w[1] == "mine" && shells.Current is Kettle.Shells.Studio.StudioShell studio:
                studio.UndoMine(redo: w[0] == "redo");   // as Ctrl Z / Ctrl Shift Z: with the studio's toasts
                Console.WriteLine($"      {line}: {studio.Toasts.Latest}");
                return 0;
            case "time" when w.Length >= 2:
            {
                // time LINE: the line (a host verb or a command), then one whole frame (the game's tick, the shell, the
                // picture), timed from the line's start to that frame drawn: what someone waits after `play` or `reload`
                string rest = line.TrimStart()[4..].Trim();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var paused = GC.GetTotalPauseDuration();
                int full = GC.CollectionCount(2);
                int wait = Host(rest);
                if (wait < 0)
                {
                    var a = s.Run(rest, Who);
                    Commands++;
                    if (!a.Ok) throw new InvalidOperationException($"`{rest}` was refused: {a.Text}");
                }
                double command = clock.Elapsed.TotalMilliseconds;
                s.PumpSession();
                s.FollowGame();
                s.Runtime.Tick(0);
                double ran = clock.Elapsed.TotalMilliseconds;
                shells.Frame(new Kettle.Shells.ShellInput { Pointer = shells.Resting });
                if (s.Renderer != null) s.RenderFrame();
                Frames++;
                // run: what the new code needs before it runs; drawn: the picture too (on a software GPU, mostly its wait)
                Console.WriteLine(FormattableString.Invariant($"      time {rest}: {ran:0.0} ms to the game's next frame run (the line {command:0.0} ms), {clock.Elapsed.TotalMilliseconds:0.0} ms to it drawn (collector {(GC.GetTotalPauseDuration() - paused).TotalMilliseconds:0} ms, {GC.CollectionCount(2) - full} full, heap {GC.GetTotalMemory(false) >> 20} MB)"));
                return wait > 0 ? wait : 0;
            }
            case "frames":
            case "wait":
                if (w.Length != 2 || !int.TryParse(w[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int n) || n < 1)
                    throw new FormatException(w[0] + " takes a number of frames (1 or more)");
                return n;
            case "hold":
            {
                if (w.Length is < 2 or > 3) throw new FormatException("hold NAME [VALUE]");
                float v = w.Length == 3 ? float.Parse(w[2], CultureInfo.InvariantCulture) : 1;
                Input.SetAxis(w[1], v);
                Input.SetButton(w[1], v != 0);
                return 0;
            }
            case "drop":
                if (w.Length != 1) throw new FormatException("drop");
                shells.Drop();
                Console.WriteLine("      drop");
                return 0;
            case "release":
                if (w.Length != 2) throw new FormatException("release NAME|all");
                if (w[1] == "all") Input.Clear(); else { Input.SetAxis(w[1], 0); Input.SetButton(w[1], false); }
                return 0;
            case "gamekey" when w.Length == 3 && w[2] is "down" or "up":
                // gamekey SCANCODE down|up: a key held for the game (its input actions read it), as on a keyboard
                Kettle.Platform.Keyboard.Hold(int.Parse(w[1], CultureInfo.InvariantCulture), w[2] == "down");
                return 0;
            case "press":
                if (w.Length != 2) throw new FormatException("press NAME");
                Input.Tap(w[1]);
                return 0;
            case "shot":
            {
                if (w.Length != 2) throw new FormatException("shot FILE: a PNG's name, as `shot oak.png` (into the output folder)");
                var scene = s.Live.Active ?? throw new InvalidOperationException("no scene is running");
                if (s.Renderer == null) throw new InvalidOperationException("no renderer (run without --no-render)");
                string path = Out(w[1]);
                shells.Frame(new Kettle.Shells.ShellInput { Pointer = shells.Resting });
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
            case "wav":
            {
                if (w.Length != 2) throw new FormatException("wav FILE");
                var audio = s.Runtime.System<Kettle.Audio.AudioSystem>() ?? throw new InvalidOperationException("no audio");
                string path = Out(w[1]);
                audio.WriteWav(path);
                Console.WriteLine($"      sound → {path} ({audio.CapturedFrames} samples, frame {s.Runtime.Frame})");
                return 0;
            }
            case "shell":
                if (w.Length != 2) throw new FormatException("shell NAME|none (shells: " + string.Join(", ", ShellHost.Names) + ")");
                shells.Switch(w[1]);
                return 0;
            case "click":
            {
                if (w.Length < 2) throw new FormatException("click LABEL | click cell X Z | click at X Y");
                System.Numerics.Vector2 at;
                if (w[1] == "cell" && w.Length == 4)
                    at = shells.Current?.ScreenOf(new System.Numerics.Vector3(F(w[2]), 0, F(w[3]))) ?? throw new InvalidOperationException("this shell has no view");
                else if (w[1] == "at" && w.Length == 4) at = new(F(w[2]), F(w[3]));
                else at = shells.Locate(line[(line.IndexOf(' ') + 1)..].Trim().Trim('"'));
                shells.Click(at);
                Console.WriteLine($"      click ({at.X:0}, {at.Y:0})");
                return 0;
            }
            case "type":
            {
                // type TEXT: what's after the word, quotes taken off, typed in one frame
                string text = line[(line.IndexOf("type", StringComparison.Ordinal) + 4)..].Trim();
                if (text.Length >= 2 && text[0] == '"' && text[^1] == '"') text = text[1..^1];
                shells.Type(text);
                Console.WriteLine($"      typed \"{text}\"");
                return 0;
            }
            case "key":
            {
                if (w.Length != 2) throw new FormatException("key NAME[+NAME…] (enter, escape, backspace, tab, delete, ctrl+z, ctrl+s …)");
                var keys = Kettle.Shells.ShellKeys.None;
                foreach (var part in w[1].Split('+'))
                    keys |= Enum.TryParse<Kettle.Shells.ShellKeys>(part, true, out var k1) ? k1
                        : part.Equals("ctrl", StringComparison.OrdinalIgnoreCase) ? Kettle.Shells.ShellKeys.Ctrl
                        : throw new FormatException("no key " + part);
                shells.Key(keys);
                Console.WriteLine("      key " + w[1]);
                return 0;
            }
            case "fly":
            {
                if (w.Length != 3) throw new FormatException("fly KEYS FRAMES (keys: w a s d q e shift, joined with +)");
                var keys = Kettle.Shells.ViewKeys.None;
                foreach (var part in w[1].Split('+'))
                    keys |= Enum.TryParse<Kettle.Shells.ViewKeys>(part, true, out var vk) ? vk : throw new FormatException("no view key " + part);
                shells.Fly(keys, int.Parse(w[2], CultureInfo.InvariantCulture));
                Console.WriteLine($"      fly {w[1]} {w[2]}");
                return 0;
            }
            case "wheel" when w.Length == 5 && w[2] == "at":
                // wheel N at X Y: turned over a point (a panel's list scrolls)
                shells.Wheel(F(w[1]), new System.Numerics.Vector2(F(w[3]), F(w[4])));
                return 0;
            case "pinch":
                if (!(w.Length == 3 || (w.Length == 6 && w[3] == "by"))) throw new FormatException("pinch A B [by DX DY]");
                shells.TwoFingers(F(w[1]), F(w[2]), w.Length == 6 ? new System.Numerics.Vector2(F(w[4]), F(w[5])) : default);
                return 0;
            case "wheel":
                if (w.Length is < 2 or > 3) throw new FormatException("wheel N [fly] | wheel N at X Y");
                shells.Wheel(F(w[1]), rightHeld: w.Length == 3 && w[2] == "fly");
                return 0;
            case "frame":
                shells.Tap(Kettle.Shells.ViewKeys.F);
                return 0;
            case "look" when w.Length == 1:
            {
                var cam = shells.Current?.Camera ?? throw new InvalidOperationException("this shell has no view");
                Console.WriteLine($"      camera on ({cam.Pivot.X:0.##}, {cam.Pivot.Y:0.##}, {cam.Pivot.Z:0.##}), {cam.Distance:0.#} m away, yaw {cam.Yaw:0} pitch {cam.Pitch:0}");
                return 0;
            }
            case "look" when w.Length >= 2 && w[1] == "at" && (w.Length is not (5 or 6 or 8) || !w[2..].All(x => float.TryParse(x, NumberStyles.Float, CultureInfo.InvariantCulture, out _))):
                throw new FormatException($"look at X Y Z [DISTANCE [YAW PITCH]]: numbers, as `look at 4 0 1` or `look at 4 0 1 9 30 35`, not \"{string.Join(' ', w[2..])}\"");
            case "look" when w.Length >= 5 && w[1] == "at":
            {
                // look at X Y Z [DISTANCE [YAW PITCH]]: the view's camera on a point, at once
                var cam = shells.Current?.Camera ?? throw new InvalidOperationException("this shell has no view");
                cam.Pivot = new System.Numerics.Vector3(F(w[2]), F(w[3]), F(w[4]));
                if (w.Length >= 6) cam.Distance = F(w[5]);
                if (w.Length >= 8) { cam.Yaw = F(w[6]); cam.Pitch = F(w[7]); }
                Console.WriteLine($"      camera on ({w[2]}, {w[3]}, {w[4]})");
                return 0;
            }
            case "keys" when w.Length is 2 or 3 && w[1] is "down" or "up":
            {
                // keys down KEY[+KEY…] · keys up: held through every frame until let go (alt: the key badges)
                var keys = Kettle.Shells.ViewKeys.None;
                if (w[1] == "down")
                    foreach (var part in w[2].Split('+'))
                        keys |= Enum.TryParse<Kettle.Shells.ViewKeys>(part, true, out var vk) ? vk : throw new FormatException("no key " + part);
                shells.Holding = keys;
                return 0;
            }
            case "open-folder":
            {
                // open-folder PATH: the start window's Open folder, with the folder the picker would answer
                if (shells.Current is not Kettle.Shells.Start.StartShell start) throw new FormatException("open-folder: only in the start window");
                start.OpenFolder(Path.GetFullPath(line[(line.IndexOf(w[0], StringComparison.Ordinal) + w[0].Length)..].Trim().Trim('"')));
                return 0;
            }
            case "hotkey":
            {
                // hotkey KEY[+KEY…]: the shell's keys tapped once (h, i, p, ctrl+k, f2, f3, f4, q, w, e, r, x …)
                if (w.Length != 2) throw new FormatException("hotkey KEY[+KEY…] (h, i, p, ctrl+k, ctrl+shift+n, f2, f3, f4, q, w, e, r, x)");
                var keys = Kettle.Shells.ViewKeys.None;
                foreach (var part in w[1].Split('+'))
                    keys |= Enum.TryParse<Kettle.Shells.ViewKeys>(part, true, out var vk) ? vk : throw new FormatException("no key " + part);
                shells.Tap(keys);
                Console.WriteLine("      hotkey " + w[1]);
                return 0;
            }
            case "measure" when w.Length >= 3 && w[1] == "render":
            {
                // measure render N [LABEL]: the scene drawn N frames as a shot draws it (the game stepped, the picture
                // rendered and waited for): its time a frame, draws and bytes allocated a frame
                if (!int.TryParse(w[2], NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) || count < 1) throw new FormatException("measure render N [LABEL]");
                var scene = s.Live.Active ?? throw new InvalidOperationException("no scene is running");
                if (s.Renderer == null) throw new InvalidOperationException("no renderer (run without --no-render)");
                string label = w.Length > 3 ? string.Join(' ', w[3..]).Trim('"') : "render";
                for (int i = 0; i < 3; i++) { s.Runtime.Tick(0); s.Renderer.Render(scene); }
                s.Device.WaitIdle();
                var clock = System.Diagnostics.Stopwatch.StartNew();
                long a0 = GC.GetAllocatedBytesForCurrentThread(), game = 0;
                for (int i = 0; i < count; i++)
                {
                    long g0 = GC.GetAllocatedBytesForCurrentThread();
                    s.Runtime.Tick(0);
                    game += GC.GetAllocatedBytesForCurrentThread() - g0;
                    s.Renderer.Render(scene); Frames++;
                }
                long a1 = GC.GetAllocatedBytesForCurrentThread();
                s.Device.WaitIdle();
                double ms = clock.Elapsed.TotalMilliseconds / count;
                Console.WriteLine(FormattableString.Invariant($"      measure render {label}: {ms:0.0} ms a frame, {s.Renderer.Draws} draws ({s.Renderer.InstancedDraws} instanced), {(a1 - a0) / count} B a frame ({game / count} B of it the game's), over {count} frames"));
                return 0;
            }
            case "measure":
            {
                if (w.Length < 2 || !int.TryParse(w[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out int count) || count < 1)
                    throw new FormatException("measure N [LABEL]");
                string label = w.Length > 2 ? string.Join(' ', w[2..]).Trim('"') : "frames";
                Measure(count, label);
                return 0;
            }
            case "log" when w.Length >= 3 && w[1] is "info" or "warn" or "error":
            {
                // log info|warn|error TEXT: a line in the engine's log, as a game or the engine would write it (a script's
                // fault: "Horse 2.HorseGait threw in Update: NullReferenceException: …"); \n starts a new line
                string text = line[(line.IndexOf(w[1], StringComparison.Ordinal) + w[1].Length)..].Trim().Trim('"').Replace("\\n", "\n");
                if (w[1] == "info") Log.Info(text); else if (w[1] == "warn") Log.Warn(text); else Log.Error(text);
                return 0;
            }
            case "hover":
            {
                // hover LABEL · hover at X Y: the pointer rests there (then `shot` shows what hovering shows)
                var at = w.Length == 4 && w[1] == "at" ? new System.Numerics.Vector2(F(w[2]), F(w[3]))
                    : w.Length >= 2 ? shells.Locate(line[(line.IndexOf(' ') + 1)..].Trim().Trim('"')) : throw new FormatException("hover LABEL | hover at X Y");
                shells.Hover(at);
                return 0;
            }
            case "person":
                Person(line);
                return 0;
            case "panels":
                if (w.Length != 2) throw new FormatException("panels focus|all");
                shells.Panels = Kettle.Shells.EditorSettings.ParsePanels(w[1]);
                return 0;
            case "save" when w.Length == 4 && w[1] == "edits" && w[2] == "default" && w[3] is "on" or "off":
                // Preferences › Save play mode edits for this run of the script (not kept in the settings)
                if (shells.Current is Kettle.Shells.Studio.StudioShell prefs) prefs.SaveEditsByDefault = w[3] == "on";
                else throw new InvalidOperationException("save edits default: run `shell studio` first");
                Console.WriteLine("      save edits default " + w[3]);
                return 0;
            case "live" when w.Length == 4 && w[1] == "read" && w[2] == "every":
                // how often a running object's inspector reads the game again (LiveBridge.LiveObjectEvery): a headless
                // script's frames take no real time, so a picture of a value moving needs 0
                if (s.Kernel.Live is not { } liveBridge) throw new InvalidOperationException("live read every: nothing runs");
                liveBridge.LiveObjectEvery = double.Parse(w[3], CultureInfo.InvariantCulture);
                Console.WriteLine("      live read every " + w[3]);
                return 0;
            case "theme":
                if (w.Length != 2) throw new FormatException("theme frost|dark|FILE");
                shells.UseTheme(w[1].Trim('"'));
                return 0;
            case "drag" or "orbit" or "look" or "pan" or "zoom":
            {
                // drag LABEL by DX DY · drag at X Y to X Y · orbit|look|pan|zoom by DX DY (the view's camera);
                // a drag ending "held" keeps the button down (a shot then shows the drag under way)
                bool held = w.Length > 1 && w[^1] == "held";
                if (held) w = w[..^1];
                System.Numerics.Vector2 from, to;
                int by = Array.IndexOf(w, "by");
                if (w[0] != "drag")
                {
                    if (by != 1 || w.Length != 4) throw new FormatException(w[0] + " by DX DY");
                    from = shells.ViewCentre();
                    to = from + new System.Numerics.Vector2(F(w[2]), F(w[3]));
                    var (button, hold) = w[0] switch
                    {
                        "orbit" => (ShellHost.Button.Left, Kettle.Shells.ViewKeys.Alt),
                        "look" => (ShellHost.Button.Right, Kettle.Shells.ViewKeys.None),
                        "pan" => (ShellHost.Button.Middle, Kettle.Shells.ViewKeys.None),
                        _ => (ShellHost.Button.Right, Kettle.Shells.ViewKeys.Alt),
                    };
                    shells.Drag(from, to, button, hold);
                    Console.WriteLine($"      {w[0]} ({from.X:0}, {from.Y:0}) → ({to.X:0}, {to.Y:0})");
                    return 0;
                }
                else if (w.Length == 7 && w[1] == "at" && w[4] == "to") { from = new(F(w[2]), F(w[3])); to = new(F(w[5]), F(w[6])); }
                else if (w.Length == 5 && w[1] == "handle" && by == 2)
                {
                    // drag handle by DX DY: the selected object's handles from their centre (the move tool's ground square)
                    from = (shells.Current as Kettle.Shells.Studio.StudioShell)?.HandleOnScreen() ?? throw new InvalidOperationException("no handles on screen (select something in the studio)");
                    to = from + new System.Numerics.Vector2(F(w[3]), F(w[4]));
                }
                else if (by > 1 && by == w.Length - 3)
                {
                    from = shells.Locate(string.Join(' ', w[1..by]).Trim('"'));
                    to = from + new System.Numerics.Vector2(F(w[by + 1]), F(w[by + 2]));
                }
                else throw new FormatException("drag LABEL by DX DY | drag handle by DX DY | drag at X Y to X Y [held]");
                shells.Drag(from, to, release: !held);
                Console.WriteLine($"      {w[0]} ({from.X:0}, {from.Y:0}) → ({to.X:0}, {to.Y:0})");
                return 0;
            }
            case "settle":
            {
                // as someone opening a project takes a moment before their first edit: the compiler warms up meanwhile
                if (w.Length != 1) throw new FormatException("settle");
                var waited = s.ScriptHost?.Settle() ?? TimeSpan.Zero;
                Console.WriteLine(FormattableString.Invariant($"      settled: waited {waited.TotalMilliseconds:0} ms for the scripts' compiler"));
                return 0;
            }
            case "reload":
            {
                if (w.Length != 1) throw new FormatException("reload");
                var clock = System.Diagnostics.Stopwatch.StartNew();
                var r = s.ReloadScripts();
                Console.WriteLine(r == null ? $"      reload: compile errors, old code kept: {string.Join("; ", s.ScriptHost?.Errors ?? Array.Empty<string>())}"
                                            : FormattableString.Invariant($"      reload: generation {s.ScriptHost.Generation}, {r} ({clock.Elapsed.TotalMilliseconds:0} ms)"));
                return 0;
            }
            case "write":
            {
                if (w.Length != 3 || !w[2].StartsWith("<<", StringComparison.Ordinal)) throw new FormatException("write FILE <<END, then lines, then END");
                string end = w[2][2..];
                var text = new System.Text.StringBuilder();
                while (next < lines.Length && lines[next].Trim() != end) text.Append(lines[next++]).Append('\n');
                if (next >= lines.Length) throw new FormatException($"write: no {end} line");
                next++;
                string path = Path.GetFullPath(Path.Combine(s.Project.Root, w[1]));
                if (!path.StartsWith(s.Project.Root, StringComparison.Ordinal)) throw new ArgumentException("write stays inside the project");
                File.WriteAllText(path, text.ToString());
                Console.WriteLine($"      wrote {w[1]}");
                return 0;
            }
            case "snapshot":
            {
                if (w.Length != 2) throw new FormatException("snapshot FILE");
                string path = Out(w[1]);
                File.WriteAllText(path, Snapshot());
                Console.WriteLine($"      snapshot → {path}");
                return 0;
            }
            case "sync":
                if (w.Length != 1) throw new FormatException("sync");
                s.Sync();
                Console.WriteLine($"      in sync at edit {s.Client?.Seq ?? 0}");
                return 0;
            case "await":
                // await N [SECONDS]: a session where others act for minutes (a late joiner loading the game) waits longer
                if (w.Length is not (2 or 3) || !long.TryParse(w[1], NumberStyles.Integer, CultureInfo.InvariantCulture, out long upTo)
                    || (w.Length == 3 && !double.TryParse(w[2], NumberStyles.Float, CultureInfo.InvariantCulture, out _)))
                    throw new FormatException("await N [SECONDS] (an edit number in the shared order; 60 s unless said)");
                s.Await(upTo, w.Length == 3 ? double.Parse(w[2], CultureInfo.InvariantCulture) : 60);
                Console.WriteLine($"      at edit {s.Client.Seq}");
                return 0;
            case "capture" when w.Length >= 2 && w[1] is "clip" or "social":
                return -1;   // the kernel's (the session's replay buffer)
            case "capture":
            {
                if (w.Length == 3 && w[1] == "start") { Console.WriteLine("      capture → " + s.StartCapture(Out(w[2]))); return 0; }
                if (w.Length == 2 && w[1] == "stop") { Console.WriteLine("      capture: " + s.StopCapture()); return 0; }
                return -1;   // the kernel's: capture start [name], mark, clip, social, and its usage for anything else
            }
            case "render" when w.Length >= 3 && w[1] is "replay" or "shotlist":
            {
                var args = new List<string> { "render", "--project", s.Project.Root };
                args.Add(w[1] == "replay" ? "--replay" : "--shots"); args.Add(Path.GetFullPath(Path.Combine(s.Project.Root, w[2])));
                string to = null;
                for (int i = 3; i < w.Length; i++)
                {
                    string Next() => i + 1 < w.Length ? w[++i] : throw new FormatException($"render: {w[i]} needs a value");
                    switch (w[i])
                    {
                        case "frames": args.Add("--frames"); args.Add(Next()); break;
                        case "size": args.Add("--size"); args.Add(Next()); break;
                        case "supersample": args.Add("--supersample"); args.Add(Next()); break;
                        case "layers": args.Add("--layers"); args.Add(Next()); break;
                        case "camera": args.Add("--camera"); args.Add(Path.GetFullPath(Path.Combine(s.Project.Root, Next()))); break;
                        case "replay": args.Add("--replay"); args.Add(Path.GetFullPath(Path.Combine(s.Project.Root, Next()))); break;
                        case "mp4": args.Add("--mp4"); break;
                        case "pictures": args.Add("--pictures"); break;
                        case "to": to = Next(); break;
                        default: throw new FormatException($"render: unknown \"{w[i]}\"");
                    }
                }
                string dir = Out(Path.Combine(to ?? Path.GetFileNameWithoutExtension(w[2]), "manifest.json"));
                args.Add("--out"); args.Add(Path.GetDirectoryName(dir));
                var (code, text) = Cli.Self(args.ToArray());
                foreach (var l in text.Split('\n', StringSplitOptions.RemoveEmptyEntries)) Console.WriteLine("      " + l);
                if (code != 0) throw new InvalidOperationException($"render {w[1]} failed (exit {code})");
                return 0;
            }
            case "build" when w.Length >= 2:
            {
                // build TARGET|all [pack] [to DIR]: the shipped folder (and archive) of the project as it's saved now
                bool pack = w.Contains("pack");
                int to = Array.IndexOf(w, "to");
                string root = to > 0 && to + 1 < w.Length ? Path.GetFullPath(Path.Combine(s.Project.Root, w[to + 1])) : Path.Combine(s.Project.Root, "build");
                var names = w[1] == "all"
                    ? Kettle.Pipeline.Targets.Defaults.Where(t => t.Ready && t.BuildOn.Contains(Kettle.Pipeline.Targets.HostOs)).Select(t => t.Name).ToArray()
                    : new[] { w[1] };
                foreach (var name in names)
                {
                    var r = Kettle.Pipeline.Builder.Build(Project.Load(s.Project.Root), name, Path.Combine(root, name), pack: pack);
                    Console.WriteLine($"      built {name}: {Path.GetFileName(r.Player)}, {r.Files} files in {r.Time.TotalSeconds:F1} s → {r.Output}" + (r.Archive != null ? $"; packed → {r.Archive}" : ""));
                }
                return 0;
            }
            default: return -1;
        }
    }

    static float F(string t) => float.Parse(t, CultureInfo.InvariantCulture);

    /// <summary>What a shell switch must not change: the timeline, the selection, the saved and the live scene.</summary>
    string Snapshot()
    {
        var k = s.Kernel;
        var o = new System.Text.Json.Nodes.JsonObject
        {
            ["history"] = new System.Text.Json.Nodes.JsonArray(k.History.Timeline.Select(e => (System.Text.Json.Nodes.JsonNode)e.ToString()).ToArray()),
            ["selection"] = k.Selection.ToString(),
            ["frame"] = s.Runtime.Frame,
            ["paused"] = s.Runtime.Paused,
            ["saved"] = k.ActiveScene == null ? null : SceneFormat.Write(k.Scene),
            ["live"] = s.Live.Active == null ? null : SceneFormat.Write(s.Live.Active.Dump()),
        };
        return o.ToJsonString(new System.Text.Json.JsonSerializerOptions { WriteIndented = true });
    }

    string Out(string file)
    {
        string path = Path.GetFullPath(Path.Combine(output, file));
        // an agent's relative names stay in its folder (a "../" was written beside it unasked); a full path is meant
        if (Who == Kettle.Kernel.Who.Agent && !Path.IsPathRooted(file) && !path.StartsWith(Path.GetFullPath(output).TrimEnd(Path.DirectorySeparatorChar) + Path.DirectorySeparatorChar, StringComparison.Ordinal))
            throw new FormatException($"\"{file}\": a name in {Path.GetFullPath(output)}, not a path out of it (give a full path to write elsewhere)");
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        Written.Add(path);
        return path;
    }
}
