using System;
using System.Collections.Generic;
using UnityEngine;

namespace Kettle.Compat.Editing
{
    /// <summary>
    /// Live edits that can't break the running game (M12). A safe edit runs a command, then watches the next frames: if
    /// the command throws, if scripts start throwing, or if the frame time climbs past a limit, every step it made is
    /// undone, the change feed says why, and the game keeps running. Without a limit, it is 2× the frame time before
    /// the edit plus 4 ms.
    /// </summary>
    public static class SafeEdits
    {
        const int WatchFrames = 30, Settle = 5;

        sealed class Watch
        {
            public string Line, Who;
            public int Position, Frames, Exceptions;
            public float Baseline, Limit;
            public readonly List<float> Times = new List<float>();
        }

        static readonly List<Watch> watching = new List<Watch>();
        static bool hooked;
        /// <summary>What happened to each safe edit: "kept", "rolled back: …" (tests and the editor read it).</summary>
        public static event Action<string, string> Finished;
        public static string LastResult;

        public static string Run(string line, string who, float limitMs)
        {
            if (!hooked) { hooked = true; HostSystems.AfterFrame += Tick; Log.Logged += (level, msg) => { if (level == LogLevel.Error && msg.Contains("Exception")) foreach (var w in watching) w.Exceptions++; }; }
            int before = EditCommands.UndoCount;
            float baseline = FrameTimes.AverageFrameMs;
            string answer = Commands.Run(line, who);
            if (answer.StartsWith(Commands.No, StringComparison.Ordinal))
            {
                RollBack(before, "it failed: " + answer.Substring(Commands.No.Length), line);
                return Commands.No + "rolled back (" + answer.Substring(Commands.No.Length) + ")";
            }
            watching.Add(new Watch { Line = line, Who = who, Position = before, Baseline = baseline, Limit = limitMs > 0 ? limitMs : baseline * 2f + 4f });
            return answer + " (watching)";
        }

        static void Tick()
        {
            for (int i = watching.Count - 1; i >= 0; i--)
            {
                var w = watching[i];
                w.Frames++;
                if (w.Frames > Settle) w.Times.Add(FrameTimes.LastFrameMs);
                string why = null;
                if (w.Exceptions > 0) why = $"{w.Exceptions} exception(s) in the game after it";
                else if (w.Times.Count >= 10 && Median(w.Times) > w.Limit) why = $"frame time {Median(w.Times):0.0} ms past the limit {w.Limit:0.0} ms (was {w.Baseline:0.0})";
                if (why != null) { watching.RemoveAt(i); RollBack(w.Position, why, w.Line); continue; }
                if (w.Frames >= WatchFrames + Settle)
                {
                    watching.RemoveAt(i);
                    LastResult = "kept";
                    Log.Info($"safe edit kept: {w.Line} (frame {Median(w.Times):0.0} ms, limit {w.Limit:0.0})");
                    Finished?.Invoke(w.Line, "kept");
                }
            }
        }

        static float Median(List<float> l)
        {
            var a = l.ToArray(); Array.Sort(a);
            return a.Length == 0 ? 0 : a[a.Length / 2];
        }

        static void RollBack(int position, string why, string line)
        {
            int n = 0;
            using var who = EditCommands.As("safety");
            while (EditCommands.UndoCount > position && EditCommands.Undo()) n++;
            LastResult = "rolled back: " + why;
            Log.Warn($"safe edit rolled back ({n} step(s)): {line}: {why}");
            EditCommands.Note("rolled back " + line, why);
            Finished?.Invoke(line, LastResult);
        }
    }
}
