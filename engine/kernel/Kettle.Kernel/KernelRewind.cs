using System.Globalization;

namespace Kettle.Kernel;

/// <summary>
/// Rewind (goal 6): the world (the open scenes), some objects or a project file goes back to how it was at an earlier
/// time, "ten minutes ago", while later edits to anything else stay. One new undoable entry, made by whoever rewinds.
/// <list type="bullet">
/// <item>Scenes and objects: the scene as it was then (<see cref="TimeTravel.ViewAt"/>: every later entry's own reverse,
/// for a moment), then the commands that make the chosen objects (and their children) equal to it. Exact per object:
/// an edit that moved two objects at once has only the chosen one's part taken back.</item>
/// <item>A file: each later entry that changed it is taken back with its own reverse, newest first, and so is any later
/// entry that built on one of those (it touched the same thing after it).</item>
/// </list>
/// </summary>
public sealed partial class Kernel
{
    /// <summary>The timeline entry a rewind keeps: the last one made at or before <paramref name="time"/> (UTC);
    /// 0 when the history starts later.</summary>
    public long SeqAt(DateTime time)
    {
        long seq = 0;
        foreach (var e in History.Timeline)
        {
            if (e.Time > time) break;
            seq = e.Seq;
        }
        return seq;
    }

    /// <summary>How many entries after <paramref name="afterSeq"/> touched nothing <paramref name="inScope"/> covers:
    /// the later, unrelated edits a rewind keeps.</summary>
    public int KeptBy(long afterSeq, Func<string, bool> inScope)
    {
        int n = 0;
        foreach (var e in History.Timeline)
            if (e.Seq > afterSeq && e.Reverse != null && e.Keys is { Count: > 0 } && !e.Keys.Any(inScope)) n++;
        return n;
    }

    /// <summary>The open scenes (all, or with <paramref name="only"/> just those objects of the active one and their
    /// children) back as they were just after entry <paramref name="afterSeq"/>, as one new entry (null: nothing
    /// there changed since).</summary>
    public Entry RewindScenes(long afterSeq, IReadOnlyCollection<ObjectId> only, Who who, string label)
    {
        NotInGroup();
        var pasts = new List<(string scene, SceneData past, HashSet<ObjectId> ids)>();
        foreach (var scene in Workspace.OpenScenes.ToList())
        {
            if (only != null && scene != ActiveScene) continue;
            var past = TimeTravel.ViewAt(this, afterSeq, scene);
            if (past == null) continue;
            HashSet<ObjectId> ids = null;
            if (only != null)
            {
                ids = new HashSet<ObjectId>();
                var now = Workspace.Scene(scene).Data;
                foreach (var id in only) { Family(now, id, ids); Family(past, id, ids); }
            }
            pasts.Add((scene, past, ids));
        }
        if (pasts.Count == 0) return null;
        BeginGroup(label, who);
        try
        {
            foreach (var (scene, past, ids) in pasts) SceneDiff.DoInto(this, scene, past, who, ids);
            return EndGroup();
        }
        catch
        {
            if (InGroup) CancelGroup();
            throw;
        }
    }

    static void Family(SceneData data, ObjectId id, HashSet<ObjectId> into)
    {
        into.Add(id);
        if (data.Get(id) is { } o) foreach (var c in o.Children) Family(data, c, into);
    }

    /// <summary>The entries after <paramref name="afterSeq"/> a rewind of <paramref name="inScope"/> takes back with
    /// their own reverses, oldest first: those that touched it, and later ones that built on one of those.</summary>
    public List<Entry> RewindPlan(long afterSeq, Func<string, bool> inScope)
    {
        var taken = new List<Entry>();
        foreach (var e in History.Timeline)
        {
            if (e.Seq <= afterSeq || e.Reverse == null || e.Keys is not { Count: > 0 }) continue;
            bool take = e.Keys.Any(inScope);
            if (!take) foreach (var t in taken) if (Touch(e, t)) { take = true; break; }
            if (take) taken.Add(e);
        }
        return taken;
    }

    static bool Touch(Entry a, Entry b)
    {
        foreach (var x in a.Keys) foreach (var y in b.Keys) if (Delta.Overlaps(x, y)) return true;
        return false;
    }

    /// <summary>Takes back <paramref name="taken"/> (from <see cref="RewindPlan"/>) as one new entry.</summary>
    public Entry Rewind(IReadOnlyList<Entry> taken, Who who, string label)
    {
        NotInGroup();
        if (taken.Count == 0) return null;
        var reverses = new List<Command>(taken.Count);
        for (int i = taken.Count - 1; i >= 0; i--) reverses.Add(taken[i].Reverse);
        return Do(new Group(label, reverses), who, label);
    }

    public static readonly Func<string, bool> ScopeOfScenes = key => !key.StartsWith("file:", StringComparison.Ordinal);
    public static Func<string, bool> ScopeOf(IReadOnlyList<string> keys) => key => keys.Any(k => Delta.Overlaps(key, k));

    /// <summary>A time a person says: "10 minutes ago", "ten minutes ago", "an hour ago", "14:32" (today, or yesterday
    /// if that's still to come). UTC.</summary>
    public static DateTime ParseWhen(string text, DateTime nowUtc)
    {
        string t = text.Trim().ToLowerInvariant();
        if (TimeOnly.TryParseExact(t, ["H:mm", "HH:mm", "H:mm:ss", "HH:mm:ss"], CultureInfo.InvariantCulture, DateTimeStyles.None, out var clock))
        {
            var local = nowUtc.ToLocalTime();
            var at = local.Date + clock.ToTimeSpan();
            if (at > local) at = at.AddDays(-1);
            return at.ToUniversalTime();
        }
        var words = t.Split(' ', StringSplitOptions.RemoveEmptyEntries);
        if (words.Length >= 2 && words[^1] == "ago")
        {
            double n = 1;
            int i = 0;
            if (words.Length == 4 && words[0] == "half" && words[1] is "an" or "a") { n = 0.5; i = 2; }
            else if (words.Length == 3)
            {
                n = Number(words[0]) ?? throw new CommandError($"\"{words[0]}\" isn't a number (10 minutes ago, ten minutes ago, an hour ago)");
                i = 1;
            }
            else if (words.Length != 2) throw new CommandError($"\"{text}\": say it as 10 minutes ago, an hour ago or 14:32");
            double seconds = words[i].TrimEnd('s') switch
            {
                "second" or "sec" => 1,
                "minute" or "min" => 60,
                "hour" or "hr" => 3600,
                "day" => 86400,
                _ => throw new CommandError($"\"{words[i]}\": seconds, minutes, hours or days"),
            };
            return nowUtc.AddSeconds(-n * seconds);
        }
        throw new CommandError($"\"{text}\": say when as 10 minutes ago, an hour ago, 14:32, #12 or a checkpoint's name");
    }

    static readonly string[] small = ["zero", "one", "two", "three", "four", "five", "six", "seven", "eight", "nine", "ten",
        "eleven", "twelve", "thirteen", "fourteen", "fifteen", "sixteen", "seventeen", "eighteen", "nineteen", "twenty"];

    static double? Number(string w)
    {
        if (double.TryParse(w, NumberStyles.Float, CultureInfo.InvariantCulture, out double d) && d >= 0) return d;
        if (w is "a" or "an") return 1;
        if (w == "a few") return 3;
        int i = Array.IndexOf(small, w);
        if (i >= 0) return i;
        return w switch { "thirty" => 30, "forty" => 40, "forty-five" => 45, "fifty" => 50, "sixty" => 60, "ninety" => 90, _ => null };
    }
}
