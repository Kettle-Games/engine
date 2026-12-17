using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;
using System.Text.Json;

namespace Kettle.Input
{
    /// <summary>One recorded input event. Frame is relative to the start of the recording (0 = the first frame).</summary>
    public struct InputRecordEvent
    {
        public int Frame;
        public string Type;      // key, text, mouseMove, mouseButton, scroll, padAdded, padRemoved, padAxis, padButton, end
        public string Name;      // key name, mouse button, pad axis / button, pad kind
        public bool Down;
        public uint Pad;
        public float X, Y, DX, DY;
        public bool HasPosition, HasDelta;
        public string Text;
    }

    /// <summary>The replay file format (JSON, easy to write by hand):
    /// <code>
    /// { "kettleInput": 1, "events": [
    ///   { "f": 0,  "type": "padAdded", "pad": 1, "kind": "Xbox" },
    ///   { "f": 10, "type": "key", "key": "w", "down": true },
    ///   { "f": 10, "type": "key", "key": "space", "frames": 2 },          // press now, release 2 frames later
    ///   { "f": 12, "type": "mouseMove", "x": 640, "y": 360, "dx": 30, "dy": 0 }, // x/y optional (default: x+dx)
    ///   { "f": 13, "type": "mouseButton", "button": "left", "down": true }, // left right middle back forward; "frames" too
    ///   { "f": 14, "type": "scroll", "x": 0, "y": 1 },                    // notches, +y = away from the user
    ///   { "f": 15, "type": "text", "text": "hello" },
    ///   { "f": 16, "type": "padAxis", "pad": 1, "axis": "leftX", "value": 0.5 }, // leftX leftY rightX rightY leftTrigger rightTrigger (SDL: +y down)
    ///   { "f": 17, "type": "padButton", "pad": 1, "button": "south", "down": true }, // "frames" too
    ///   { "f": 18, "type": "padRemoved", "pad": 1 },
    ///   { "f": 300, "type": "end" } ] }
    /// </code>
    /// Keys are named by their input-path control name ("a", "space", "leftShift", "upArrow", "1", "f1"; see KeyTable).</summary>
    public static class InputRecordFormat
    {
        public static string[] MouseButtonNames = { "left", "right", "middle", "back", "forward" };
        public static string[] PadButtonNames = { "south", "east", "west", "north", "back", "guide", "start", "leftStick", "rightStick", "leftShoulder", "rightShoulder", "dpadUp", "dpadDown", "dpadLeft", "dpadRight" };
        public static string[] PadAxisNames = { "leftX", "leftY", "rightX", "rightY", "leftTrigger", "rightTrigger" };

        public static int IndexOf(string[] names, string name)
        {
            for (int i = 0; i < names.Length; i++) if (string.Equals(names[i], name, StringComparison.OrdinalIgnoreCase)) return i;
            return -1;
        }

        public static void Write(string path, List<InputRecordEvent> events)
        {
            string dir = Path.GetDirectoryName(Path.GetFullPath(path));
            if (!string.IsNullOrEmpty(dir)) Directory.CreateDirectory(dir);
            var sb = new StringBuilder("{ \"kettleInput\": 1, \"events\": [\n");
            var buffer = new MemoryStream();
            for (int i = 0; i < events.Count; i++)
            {
                var e = events[i];
                buffer.SetLength(0);
                using (var w = new Utf8JsonWriter(buffer))
                {
                    w.WriteStartObject();
                    w.WriteNumber("f", e.Frame);
                    w.WriteString("type", e.Type);
                    switch (e.Type)
                    {
                        case "key": w.WriteString("key", e.Name); w.WriteBoolean("down", e.Down); break;
                        case "text": w.WriteString("text", e.Text); break;
                        case "mouseMove":
                            if (e.HasPosition) { w.WriteNumber("x", e.X); w.WriteNumber("y", e.Y); }
                            if (e.HasDelta) { w.WriteNumber("dx", e.DX); w.WriteNumber("dy", e.DY); }
                            break;
                        case "mouseButton": w.WriteString("button", e.Name); w.WriteBoolean("down", e.Down); break;
                        case "scroll": w.WriteNumber("x", e.X); w.WriteNumber("y", e.Y); break;
                        case "padAdded":
                            w.WriteNumber("pad", e.Pad); w.WriteString("kind", e.Name); if (e.Text != null) w.WriteString("name", e.Text);
                            if (e.Down != string.Equals(e.Name, nameof(PadKind.SwitchPro), StringComparison.OrdinalIgnoreCase)) w.WriteBoolean("nintendo", e.Down);
                            break;
                        case "padRemoved": w.WriteNumber("pad", e.Pad); break;
                        case "padAxis": w.WriteNumber("pad", e.Pad); w.WriteString("axis", e.Name); w.WriteNumber("value", e.X); break;
                        case "padButton": w.WriteNumber("pad", e.Pad); w.WriteString("button", e.Name); w.WriteBoolean("down", e.Down); break;
                    }
                    w.WriteEndObject();
                }
                sb.Append("  ").Append(Encoding.UTF8.GetString(buffer.GetBuffer(), 0, (int)buffer.Length));
                sb.Append(i + 1 < events.Count ? ",\n" : "\n");
            }
            sb.Append("] }\n");
            File.WriteAllText(path, sb.ToString());
        }

        /// <summary>Reads a replay file; "frames" shorthands expand into a press and a later release. Sorted by frame (stable).</summary>
        public static List<InputRecordEvent> Read(string path)
        {
            var list = new List<InputRecordEvent>();
            using var doc = JsonDocument.Parse(File.ReadAllText(path), new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            var root = doc.RootElement;
            JsonElement events = root.ValueKind == JsonValueKind.Array ? root : root.GetProperty("events");
            foreach (var el in events.EnumerateArray())
            {
                var e = new InputRecordEvent
                {
                    Frame = Int(el, "f", Int(el, "frame", 0)),
                    Type = Str(el, "type") ?? "",
                };
                int hold = Int(el, "frames", 0);
                e.Down = hold > 0 || Bool(el, "down", true);
                switch (e.Type)
                {
                    case "key": e.Name = Str(el, "key"); break;
                    case "text": e.Text = Str(el, "text") ?? ""; break;
                    case "mouseMove":
                        e.HasPosition = el.TryGetProperty("x", out _) || el.TryGetProperty("y", out _);
                        e.HasDelta = el.TryGetProperty("dx", out _) || el.TryGetProperty("dy", out _);
                        e.X = Float(el, "x", 0); e.Y = Float(el, "y", 0); e.DX = Float(el, "dx", 0); e.DY = Float(el, "dy", 0);
                        break;
                    case "mouseButton": e.Name = Str(el, "button") ?? "left"; break;
                    case "scroll": e.X = Float(el, "x", 0); e.Y = Float(el, "y", 0); break;
                    case "padAdded":
                        e.Pad = (uint)Int(el, "pad", 1); e.Name = Str(el, "kind") ?? "Xbox"; e.Text = Str(el, "name");
                        // "nintendo": face buttons labelled the Nintendo way (A east); defaults to kind SwitchPro
                        e.Down = el.TryGetProperty("nintendo", out var nin) && (nin.ValueKind == JsonValueKind.True || nin.ValueKind == JsonValueKind.False)
                            ? nin.GetBoolean() : string.Equals(e.Name, nameof(PadKind.SwitchPro), StringComparison.OrdinalIgnoreCase);
                        break;
                    case "padRemoved": e.Pad = (uint)Int(el, "pad", 1); break;
                    case "padAxis": e.Pad = (uint)Int(el, "pad", 1); e.Name = Str(el, "axis"); e.X = Float(el, "value", 0); break;
                    case "padButton": e.Pad = (uint)Int(el, "pad", 1); e.Name = Str(el, "button"); break;
                }
                list.Add(e);
                if (hold > 0 && (e.Type == "key" || e.Type == "mouseButton" || e.Type == "padButton"))
                {
                    var up = e; up.Frame = e.Frame + hold; up.Down = false;
                    list.Add(up);
                }
            }
            // stable sort by frame
            var indexed = new List<(InputRecordEvent e, int i)>(list.Count);
            for (int i = 0; i < list.Count; i++) indexed.Add((list[i], i));
            indexed.Sort((a, b) => a.e.Frame != b.e.Frame ? a.e.Frame.CompareTo(b.e.Frame) : a.i.CompareTo(b.i));
            for (int i = 0; i < list.Count; i++) list[i] = indexed[i].e;
            return list;
        }

        static string Str(JsonElement el, string name) => el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        static int Int(JsonElement el, string name, int def) => el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? (int)v.GetDouble() : def;
        static float Float(JsonElement el, string name, float def) => el.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number ? (float)v.GetDouble() : def;
        static bool Bool(JsonElement el, string name, bool def) => el.TryGetProperty(name, out var v) ? v.ValueKind == JsonValueKind.True : def;
    }

    /// <summary>Records everything fed into InputHub (live SDL input or injected) to a replay file.
    /// <c>InputRecorder.Start(path)</c> at startup, <c>InputRecorder.Stop()</c> (writes the file) at exit.</summary>
    public sealed class InputRecorder
    {
        readonly string path;
        readonly List<InputRecordEvent> events = new List<InputRecordEvent>(4096);
        int startFrame = -1, frame;

        InputRecorder(string path) { this.path = path; }

        public static InputRecorder Current => InputHub.Recorder;

        /// <summary>Starts recording from the next frame; the state already held (pads connected, keys down) is written first.</summary>
        public static InputRecorder Start(string path)
        {
            var r = new InputRecorder(path);
            InputHub.Recorder = r;
            r.startFrame = InputHub.Frame + 1;
            foreach (var pad in InputHub.Gamepads)
                r.PadAdded(pad);
            for (int i = 0; i < InputHub.KeyCount; i++)
                if (InputHub.Keys.Down[i]) r.Key(i, true);
            Log.Info("input: recording to " + path);
            AppDomain.CurrentDomain.ProcessExit += (_, _) => { if (InputHub.Recorder == r) Stop(); };
            return r;
        }

        /// <summary>Stops and writes the file.</summary>
        public static void Stop()
        {
            var r = InputHub.Recorder;
            if (r == null) return;
            InputHub.Recorder = null;
            r.events.Add(new InputRecordEvent { Frame = Math.Max(0, InputHub.Frame - r.startFrame), Type = "end" });
            try { InputRecordFormat.Write(r.path, r.events); Log.Info($"input: wrote {r.events.Count} events to {r.path}"); }
            catch (Exception e) { Log.Exception(e, "input: writing " + r.path); }
        }

        internal void BeginFrame(int hubFrame) { frame = Math.Max(0, hubFrame - startFrame); }

        void Add(InputRecordEvent e) { e.Frame = frame; events.Add(e); }

        internal void Key(int scancode, bool down) => Add(new InputRecordEvent { Type = "key", Name = KeyTable.NameOfScancode(scancode), Down = down });
        internal void TextInput(ReadOnlySpan<char> text) => Add(new InputRecordEvent { Type = "text", Text = text.ToString() });
        internal void MouseMotion(float x, float y, float dx, float dy) => Add(new InputRecordEvent { Type = "mouseMove", X = x, Y = y, DX = dx, DY = dy, HasPosition = true, HasDelta = true });
        internal void MouseButtonEvent(MouseButton b, bool down) => Add(new InputRecordEvent { Type = "mouseButton", Name = InputRecordFormat.MouseButtonNames[(int)b], Down = down });
        internal void Scroll(float x, float y) => Add(new InputRecordEvent { Type = "scroll", X = x, Y = y });
        internal void PadAdded(GamepadState pad) => Add(new InputRecordEvent { Type = "padAdded", Pad = pad.Id, Name = pad.Kind.ToString(), Text = pad.Name, Down = pad.NintendoLayout });
        internal void PadRemoved(uint id) => Add(new InputRecordEvent { Type = "padRemoved", Pad = id });
        internal void PadAxis(uint id, PadAxis axis, float value) => Add(new InputRecordEvent { Type = "padAxis", Pad = id, Name = InputRecordFormat.PadAxisNames[(int)axis], X = value });
        internal void PadButtonEvent(uint id, PadButton b, bool down) => Add(new InputRecordEvent { Type = "padButton", Pad = id, Name = InputRecordFormat.PadButtonNames[(int)b], Down = down });
    }

    /// <summary>Plays a replay file back through InputHub's injection API, frame by frame (in EndFrame).
    /// Exclusive by default: live SDL input is ignored meanwhile. <see cref="Finished"/> once past the last event.</summary>
    public sealed class InputReplayer
    {
        readonly List<InputRecordEvent> events;
        int next, startFrame;
        public bool Finished { get; private set; }
        /// <summary>The frame of the "end" event (or the last event), relative to the replay's start.</summary>
        public int LastFrame { get; }
        public string Path { get; }

        InputReplayer(string path, List<InputRecordEvent> events)
        {
            Path = path; this.events = events;
            LastFrame = events.Count > 0 ? events[events.Count - 1].Frame : 0;
        }

        public static InputReplayer Current => InputHub.Replayer;

        /// <summary>Loads a replay; it starts at the next frame. exclusive: ignore live input while it plays.</summary>
        public static InputReplayer Start(string path, bool exclusive = true)
        {
            var r = new InputReplayer(path, InputRecordFormat.Read(path));
            r.startFrame = InputHub.Frame + 1;
            InputHub.Replayer = r;
            InputHub.IgnoreLiveInput = exclusive;
            Log.Info($"input: replaying {r.events.Count} events from {path} (last frame {r.LastFrame})");
            return r;
        }

        public static void Stop()
        {
            InputHub.Replayer = null;
            InputHub.IgnoreLiveInput = false;
        }

        internal void InjectFrame()
        {
            int frame = InputHub.Frame - startFrame;
            if (frame < 0) return;
            while (next < events.Count && events[next].Frame <= frame)
            {
                Apply(events[next]);
                next++;
            }
            if (next >= events.Count && !Finished)
            {
                Finished = true;
                Log.Info("input: replay finished at frame " + frame);
            }
        }

        static void Apply(in InputRecordEvent e)
        {
            switch (e.Type)
            {
                case "key":
                {
                    int sc = KeyTable.ScancodeOf(e.Name);
                    if (sc >= 0) InputHub.InjectKey(sc, e.Down); else Log.Warn("input replay: unknown key " + e.Name);
                    break;
                }
                case "text": InputHub.InjectText(e.Text); break;
                case "mouseMove":
                {
                    float x = e.HasPosition ? e.X : InputHub.MouseX + e.DX;
                    float y = e.HasPosition ? e.Y : InputHub.MouseY + e.DY;
                    float dx = e.HasDelta ? e.DX : x - InputHub.MouseX;
                    float dy = e.HasDelta ? e.DY : y - InputHub.MouseY;
                    InputHub.InjectMouseMotion(x, y, dx, dy);
                    break;
                }
                case "mouseButton":
                {
                    int b = InputRecordFormat.IndexOf(InputRecordFormat.MouseButtonNames, e.Name);
                    if (b >= 0) InputHub.InjectMouseButton((MouseButton)b, e.Down);
                    break;
                }
                case "scroll": InputHub.InjectScroll(e.X, e.Y); break;
                case "padAdded":
                    InputHub.InjectGamepadAdded(e.Pad, Enum.TryParse<PadKind>(e.Name, true, out var kind) ? kind : PadKind.Xbox, e.Text, e.Down);
                    break;
                case "padRemoved": InputHub.InjectGamepadRemoved(e.Pad); break;
                case "padAxis":
                {
                    int a = InputRecordFormat.IndexOf(InputRecordFormat.PadAxisNames, e.Name);
                    if (a >= 0) InputHub.InjectGamepadAxis(e.Pad, (PadAxis)a, e.X);
                    break;
                }
                case "padButton":
                {
                    int b = InputRecordFormat.IndexOf(InputRecordFormat.PadButtonNames, e.Name);
                    if (b >= 0) InputHub.InjectGamepadButton(e.Pad, (PadButton)b, e.Down);
                    break;
                }
            }
        }
    }
}

namespace Kettle.Input
{
    /// <summary>The host's command-line switches for input: <c>--record [path]</c> records this session's input
    /// (default <c>logs/input.json</c>), <c>--replay path</c> plays a recording back (ignoring live input). Call
    /// <see cref="Apply"/> once at startup (before the first frame) and <see cref="Shutdown"/> at exit (the recording
    /// is also written on process exit).</summary>
    public static class InputCommandLine
    {
        public static void Apply(string[] args)
        {
            for (int i = 0; i < args.Length; i++)
            {
                if (args[i] == "--replay" && i + 1 < args.Length) InputReplayer.Start(args[++i]);
                else if (args[i] == "--record")
                {
                    string path = i + 1 < args.Length && !args[i + 1].StartsWith("--", StringComparison.Ordinal) ? args[++i] : System.IO.Path.Combine("logs", "input.json");
                    InputRecorder.Start(path);
                }
            }
        }

        public static void Shutdown()
        {
            InputRecorder.Stop();
            InputReplayer.Stop();
        }
    }
}
