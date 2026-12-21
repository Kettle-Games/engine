using Kettle.Kernel;

namespace Kettle.Checks;

/// <summary>
/// Links cut at random points of a busy session: three people over TLS (two through relays that can be cut and held
/// shut), each making their own objects, moving them and undoing, while the links drop and stay down for a while and
/// those offline keep editing and undoing. In the end every copy is the server's and every edit is there once: what each person
/// made, moved and undid, offline or not.
/// </summary>
static class SessionChaosChecks
{
    [Check("live-sessions-chaos", Order = 18)]
    static void Chaos()
    {
        int seed = int.TryParse(Environment.GetEnvironmentVariable("KETTLE_CHAOS_SEED"), out int s) ? s : 7;
        int steps = int.TryParse(Environment.GetEnvironmentVariable("KETTLE_CHAOS_STEPS"), out int n) ? n : 240;
        var rng = new Random(seed);
        using var host = new SessionLinkChecks.Host("link-chaos");
        using var relayB = new SessionSecureChecks.Relay(host.Port);
        using var relayC = new SessionSecureChecks.Relay(host.Port);
        host.Join("ada");
        host.Join("bo", relayB.Address);
        host.Join("cy", relayC.Address);
        var relays = new Dictionary<string, SessionSecureChecks.Relay> { ["bo"] = relayB, ["cy"] = relayC };
        var downFor = new Dictionary<string, int> { ["bo"] = 0, ["cy"] = 0 };
        string[] people = { "ada", "bo", "cy" };

        // the model: each person's objects and where they are (null: undone away); each person's undo stack
        var where = new Dictionary<string, int?>();
        var stack = people.ToDictionary(p => p, _ => new List<(string name, int? before, int? after)>());
        var count = people.ToDictionary(p => p, _ => 0);
        int cuts = 0, offlineEdits = 0, undos = 0, offlineUndos = 0;

        for (int step = 0; step < steps; step++)
        {
            string p = people[rng.Next(people.Length)];
            var c = host.People[p];
            int roll = rng.Next(100);
            var mine = where.Where(kv => kv.Key.StartsWith(p + " ", StringComparison.Ordinal) && kv.Value != null).Select(kv => kv.Key).ToList();
            if (roll < 35 || mine.Count == 0)
            {
                string name = $"{p} {++count[p]}";
                int x = rng.Next(-50, 50);
                host.Ok(p, $"create \"{name}\" in World with Transform localPosition=({x}, 0, 0)");
                where[name] = x;
                stack[p].Add((name, null, x));
                if (c.Offline) offlineEdits++;
            }
            else if (roll < 75)
            {
                string name = mine[rng.Next(mine.Count)];
                int x = rng.Next(-50, 50);
                host.Ok(p, $"set \"World/{name}\".Transform.localPosition ({x}, 0, 0)");
                stack[p].Add((name, where[name], x));
                where[name] = x;
                if (c.Offline) offlineEdits++;
            }
            else if (roll < 87)
            {
                if (stack[p].Count == 0) continue;
                // undo is kept and sent like an edit: offline, it waits, in its place after their edits
                bool wasOffline = !c.Connected || !c.Welcomed;
                var a = c.Run("undo", Who.Check);
                Expect.That(a.Ok, $"{p}'s undo is taken, offline or not: {a.Text}");
                if (wasOffline) offlineUndos++;
                var (name, before, _) = stack[p][^1];
                stack[p].RemoveAt(stack[p].Count - 1);
                where[name] = before;
                undos++;
            }
            else if (p != "ada" && downFor[p] == 0)
            {
                // the link goes, for a few steps (its edits meanwhile wait)
                relays[p].Hold = true;
                relays[p].Cut();
                downFor[p] = 1 + rng.Next(12);
                cuts++;
            }
            // the network moves on a little (or a lot) between steps
            for (int r = rng.Next(4); r > 0; r--) host.Until(() => true, "a pump");
            foreach (var q in downFor.Keys.ToList())
                if (downFor[q] > 0 && --downFor[q] == 0) relays[q].Hold = false;
        }

        foreach (var q in relays.Keys) relays[q].Hold = false;
        try
        {
            host.Until(() => host.People.Values.All(c => c.Welcomed && !c.Offline), "everyone back in");
            host.Settle("after the storm");
        }
        catch (CheckFailed f)
        {
            // what each was told, for the seed that failed
            throw new CheckFailed($"{f.Message} (seed {seed})\n" + string.Join("\n", people.Select(q => $"{q} was told: " + string.Join(" | ", host.Said[q].TakeLast(15)))));
        }
        host.Same("after the storm");
        var scene = host.Server.Kernel.Scene;
        foreach (var (name, x) in where)
        {
            int copies = host.Count(name);
            if (x == null) { Expect.Equal(0, copies, $"{name} was undone away (seed {seed})"); continue; }
            Expect.Equal(1, copies, $"{name} is there once (seed {seed})");
            string at = host.Server.Kernel.Run($"get \"World/{name}\".Transform.localPosition", Who.Check).Text;
            Expect.That(at.StartsWith($"[{x}, 0, 0]", StringComparison.Ordinal), $"{name} is where its maker left it: {at}, not [{x}, 0, 0] (seed {seed})");
        }
        Note.Add($"seed {seed}, {steps} steps: {cuts} cuts, {offlineEdits} edits made offline, {undos} undos ({offlineUndos} made offline); " +
                 $"{where.Count(kv => kv.Value != null)} objects where their makers left them, every copy the server's ({host.Server.Seq} edits)");
    }
}
