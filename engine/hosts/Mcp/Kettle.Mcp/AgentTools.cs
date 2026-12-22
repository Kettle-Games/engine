using System.Text;
using System.Text.Json.Nodes;

namespace Kettle.Mcp;

/// <summary>What ran: whether it was refused, what it printed, and the changes it made (one line each, from the
/// kernel's change feed).</summary>
public sealed class Ran
{
    public bool Ok = true;
    public string Text = "";
    public string Refusal;
    public readonly List<string> Changes = new();
}

/// <summary>What the tools need of a running Kettle: the editor program implements it over its headless session (a
/// local project, or a copy joined to a shared session).</summary>
public interface IAgentHost
{
    /// <summary>"Meadow, local" or "Meadow, joined to host:port as agent-1 (agent)".</summary>
    string Describe();
    /// <summary>Runs command lines as an agent, in order, stopping at the first refused one: the kernel's command
    /// language and the script host's lines (frames N, look at X Y Z, shell …), then one frame so the game follows.</summary>
    Ran Run(string lines);
    /// <summary>A PNG of the running game's active scene as it is now (with the view's camera when a shell is on), with
    /// or without the editor's panels and handles drawn over it.</summary>
    byte[] Screenshot(bool ui, out string about);
    /// <summary>Opens another project in place of this one (headless); returns what opened.</summary>
    string Open(string folder);
    /// <summary>The command language's help (the kernel's `help`).</summary>
    string Help();
    /// <summary>What the people in the session are doing now (all, or one): their selection, what they point at, their
    /// camera, the field they're editing, their scene and whether they play. Outside a session, this server's own.</summary>
    string Context(string person);
    /// <summary>A person's camera as look-at words (X Y Z DISTANCE YAW PITCH), to see what they see; throws if they have none.</summary>
    string ViewOf(string person);
    /// <summary>Begins (or ends) a burst of edits that is one step in the undo and one line in the feed, labelled; what
    /// ended says how many edits it took in. Refused (Ok false) when one is already open, or none is.</summary>
    Ran Group(bool begin, string label);
}

/// <summary>
/// The tools an agent sees. Every one is a thin layer over command lines, so what an agent does here it could do in a
/// script, `kettle do` or the command bar, and it shows in the change feed and the undo history as an agent's.
/// </summary>
public sealed class AgentTools
{
    readonly IAgentHost host;
    static readonly LinkedList<string> log = new();
    static bool listening;
    const int LogKeep = 500;

    /// <summary>Starts keeping the engine's log for the log tool (call before opening the project, to have its lines).</summary>
    public static void Listen()
    {
        if (listening) return;
        listening = true;
        Kettle.Log.Written += (level, message) =>
        {
            lock (log)
            {
                log.AddLast(level == "info" ? message : level + ": " + message);
                while (log.Count > LogKeep) log.RemoveFirst();
            }
        };
    }

    /// <summary>The words of lines that only read (the query tool refuses the rest).</summary>
    public static readonly HashSet<string> ReadWords = new(StringComparer.Ordinal)
    {
        "get", "find", "count", "children", "selection", "scenes", "files", "history", "feed", "now", "uses", "memory",
        "changes", "diff", "help", "expect", "look", "live", "with",
    };

    public AgentTools(IAgentHost host)
    {
        this.host = host;
        Listen();
    }

    public const string Instructions = """
        Kettle is a game engine with an editor you drive by command lines. This server holds one project open headless
        (or a copy joined to a shared session). Look before and after you change things:
        - `objects` and `query` read the world (paths like World/Oak, ids like #1a2b…); `screenshot` shows it.
        - `run` changes it: one command per line, e.g.
          `create Pine in World with Transform localPosition=(2, 0, 3) with Shape mesh=cylinder color=#2E7D32`,
          `set World/Oak.Transform.localPosition (1, 0, 2)`, `place prefabs/pine.prefab.json at (4, 0, 1)`, `save`.
          `help` lists every command.
        - Every change is one step in the undo history and the change feed, marked as an agent's: `undo` takes yours back.
        - `game` plays, stops, pauses and steps the running game; edits apply to it live.
        - Nothing is written to the project's files until `run save` (a killed server's edits are recovered on reopen).
        A refused line says why and what would work; nothing after it runs.
        When a person is talking to you (a voice tool), or sharing the editor with you:
        - Call `context` first: it says what they have selected, where they're looking and what they just did, so
          "this", "that one" and "over there" have a meaning.
        - Put each request inside `group` begin/end with a short label: one sentence, one step they can undo.
        - Act without asking for confirmation: every change can be undone. Ask only when the request is ambiguous.
        - Reply in one short sentence saying what changed.
        """;

    public IEnumerable<Tool> All() => new[]
    {
        new Tool("run",
            "Run Kettle command lines as an agent, one per line, stopping at the first refused one. Edits: create, set, rename, " +
            "delete, reparent, place, add, remove, file …, terrain …, save. Also the script lines: frames N (advance the game), " +
            "look at X Y Z [DISTANCE [YAW PITCH]] (the view's camera, with shell level|studio), shot FILE. The answer lists every change made.",
            McpServer.Schema(("lines", "string", "one or more command lines, newline-separated", true)),
            a => Run(McpServer.Text(a, "lines"))),
        new Tool("query",
            "Read the world without changing it: get PATH[.Component[.field]], find PATH (its id), children root|PATH, with COMPONENT, " +
            "count objects|COMPONENT, selection, " +
            "scenes, files, history, feed N, now, uses …, diff, live …, expect QUERY == VALUE. Refuses a line that changes something.",
            McpServer.Schema(("query", "string", "one read-only command line", true)),
            a => Query(McpServer.Text(a, "query"))),
        new Tool("objects",
            "List objects of the active scene: the children of a path (the top level when none), or every object with a component.",
            McpServer.Schema(("under", "string", "a path such as World (optional)", false), ("with", "string", "a component type such as Light (optional)", false)),
            a => Objects(McpServer.Text(a, "under", ""), McpServer.Text(a, "with", ""))),
        new Tool("select",
            "Select objects (the editor's selection, which `frame`, the inspector and some commands use).",
            McpServer.Schema(("objects", "string", "paths or #ids, comma-separated; empty clears", true)),
            a => Select(McpServer.Text(a, "objects"))),
        new Tool("undo",
            "Take back the last change (or the last N): this server's own edits, as Ctrl Z would.",
            McpServer.Schema(("steps", "integer", "how many steps (default 1)", false)),
            a => Undo(McpServer.Int(a, "steps", 1))),
        new Tool("group",
            "Make a burst of edits one step: `begin` with a label, run the edits (as many calls as it takes: \"rounder… a bit more… " +
            "no, back\"), then `end`. One undo takes the whole burst back, and the feed and the people in a session see it as one change.",
            McpServer.Schema(("action", "string", "begin | end", true), ("label", "string", "what the burst does, as the undo and feed show it (begin; default \"agent edits\")", false)),
            a => McpServer.Text(a, "action", "") switch
            {
                "begin" => Report(host.Group(true, McpServer.Text(a, "label", "agent edits"))),
                "end" => Report(host.Group(false, "")),
                var x => ToolResult.No($"action is begin or end, not \"{x}\""),
            }),
        new Tool("screenshot",
            "A picture of the running game's active scene, as a PNG: the game's camera, or the editor view's once a shell is on " +
            "(run `shell level`), which look_at aims first. The editor's panels are left out unless ui is true.",
            McpServer.Schema(("look_at", "string", "X Y Z [DISTANCE [YAW PITCH]] to aim the view's camera at first (optional)", false),
                ("view_of", "string", "a person in the session: see what they see, from their camera (optional)", false),
                ("ui", "boolean", "draw the editor's panels and handles over it (default false)", false)),
            a => Screenshot(McpServer.Text(a, "view_of", "") is { Length: > 0 } who ? host.ViewOf(who) : McpServer.Text(a, "look_at", ""),
                a["ui"] is JsonValue u && u.TryGetValue<bool>(out var b) && b)),
        new Tool("context",
            "What the people in the session are doing now, for \"this\", \"that one\" and \"over there\": what each has selected " +
            "(paths and #ids), the point they're pointing at, their camera, the field they're editing, their scene, editing or playing. " +
            "Read it at any moment; it follows them live.",
            McpServer.Schema(("person", "string", "one person's name (default: everyone else)", false)),
            a => ToolResult.Ok(host.Context(McpServer.Text(a, "person", "")))),
        new Tool("feed",
            "The latest changes, whoever made them (you, people in a shared session, scripts): one line each, newest last.",
            McpServer.Schema(("count", "integer", "how many (default 20)", false)),
            a => Lines($"feed {Math.Clamp(McpServer.Int(a, "count", 20), 1, 1000)}", read: true)),
        new Tool("log",
            "The engine's log since this server started: script errors, warnings, what loaded.",
            McpServer.Schema(("count", "integer", "how many lines, newest last (default 40)", false), ("level", "string", "all | warn | error (default all)", false)),
            a => LogLines(McpServer.Int(a, "count", 40), McpServer.Text(a, "level", "all"))),
        new Tool("game",
            "Control the running game: play (from the scene as saved), stop (back to editing), pause, resume, step (one frame while paused), " +
            "or advance (run N frames). Edits apply to the running game live.",
            McpServer.Schema(("action", "string", "play | stop | pause | resume | step | advance", true), ("frames", "integer", "for advance or step: how many frames (default 1)", false)),
            a => Game(McpServer.Text(a, "action"), McpServer.Int(a, "frames", 1))),
        new Tool("open",
            "Open another project folder (headless) in place of the current one. Unsaved edits are kept in the old project's log.",
            McpServer.Schema(("project", "string", "the project's folder", true)),
            a => ToolResult.Ok(host.Open(McpServer.Text(a, "project")))),
        new Tool("help",
            "The whole command language, with an example of each command.",
            McpServer.Schema(),
            _ => ToolResult.Ok(host.Help())),
    };

    ToolResult Run(string lines) => Report(host.Run(lines));

    ToolResult Lines(string line, bool read) => Report(host.Run(line), read);

    ToolResult Query(string line)
    {
        line = line.Trim();
        if (line.Contains('\n')) return ToolResult.No("query takes one line; use run for several");
        string word = line.Split(' ', 2)[0];
        if (!ReadWords.Contains(word))
            return ToolResult.No($"query only reads, and `{word}` isn't one of its words ({string.Join(", ", ReadWords.Order())}): use run to change things");
        if (word == "look" && line != "look") return ToolResult.No("query: `look` alone says where the view is; aim it with run `look at X Y Z` or screenshot's look_at");
        return Report(host.Run(line), read: true);
    }

    ToolResult Objects(string under, string with)
    {
        if (with.Length > 0) return Report(host.Run("with " + with), read: true);
        return Report(host.Run(under.Length > 0 ? "children " + Quote(under) : "children root"), read: true);
    }

    ToolResult Select(string objects)
    {
        var list = objects.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        return Report(host.Run(list.Length == 0 ? "select none" : "select " + string.Join(" ", list.Select(Quote))));
    }

    ToolResult Undo(int steps)
    {
        if (steps < 1) return ToolResult.No("steps is 1 or more");
        return Report(host.Run(string.Join("\n", Enumerable.Repeat("undo", steps))));
    }

    ToolResult Screenshot(string lookAt, bool ui)
    {
        if (lookAt.Length > 0)
        {
            var parts = lookAt.Split(' ', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length is not (3 or 4 or 6) || !parts.All(p => float.TryParse(p, System.Globalization.NumberStyles.Float, System.Globalization.CultureInfo.InvariantCulture, out _)))
                return ToolResult.No($"look_at is X Y Z [DISTANCE [YAW PITCH]] in numbers, as \"4 0 1\" or \"4 0 1 9 30 35\", not \"{lookAt}\"");
            var r = host.Run("look at " + lookAt);
            if (!r.Ok)
            {
                if (r.Refusal?.Contains("no view") == true) r.Refusal += " (the game's own camera can't be aimed: run `shell level` or `shell studio` for an editor view, then look_at works)";
                return Report(r);
            }
        }
        byte[] png = host.Screenshot(ui, out string about);
        return new ToolResult { Text = about, Png = png };
    }

    ToolResult LogLines(int count, string level)
    {
        if (level is not ("all" or "warn" or "error")) return ToolResult.No("level is all, warn or error");
        List<string> lines;
        lock (log) lines = log.Where(l => level == "all" || l.StartsWith("error: ", StringComparison.Ordinal) || (level == "warn" && l.StartsWith("warn: ", StringComparison.Ordinal))).ToList();
        var shown = lines.TakeLast(Math.Clamp(count, 1, LogKeep)).ToList();
        return ToolResult.Ok(shown.Count == 0 ? $"(no {(level == "all" ? "" : level + " ")}lines)" : string.Join("\n", shown));
    }

    ToolResult Game(string action, int frames)
    {
        if (action is "step" or "advance" && frames is < 1 or > 100_000) return ToolResult.No($"frames is 1 to 100000, not {frames}");
        string lines = action switch
        {
            "play" or "stop" or "pause" or "resume" => action,
            "step" => "step " + frames,
            "advance" => "frames " + frames,
            _ => null,
        };
        if (lines == null) return ToolResult.No($"no game action {action}: play, stop, pause, resume, step or advance");
        var r = host.Run(lines);
        if (r.Ok && r.Text.Length == 0) r.Text = action == "advance" ? $"ran {frames} frame{(frames == 1 ? "" : "s")}" : action;
        return Report(r);
    }

    static string Quote(string s) => s.Contains(' ') && !s.StartsWith('"') ? "\"" + s + "\"" : s;

    static ToolResult Report(Ran r, bool read = false)
    {
        var sb = new StringBuilder();
        // a refused line's "no: …" is said once, below, with the line it was
        string text = r.Ok ? r.Text : string.Join("\n", r.Text.Split('\n').Where(l => !l.StartsWith("no: ", StringComparison.Ordinal)));
        if (text.Length > 0) sb.Append(text.TrimEnd());
        if (!read)
        {
            if (sb.Length > 0) sb.Append('\n');
            if (r.Changes.Count == 0) sb.Append("changed: nothing");
            else
            {
                sb.Append("changed:");
                foreach (var c in r.Changes) sb.Append("\n  ").Append(c);
            }
        }
        if (!r.Ok)
        {
            if (sb.Length > 0) sb.Append('\n');
            sb.Append("refused: ").Append(r.Refusal ?? "(no reason given)");
        }
        return new ToolResult { Text = sb.Length == 0 ? "ok" : sb.ToString(), Refused = !r.Ok };
    }
}
