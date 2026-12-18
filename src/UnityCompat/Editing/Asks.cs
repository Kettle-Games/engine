using System;
using System.Collections.Generic;
using System.IO;
using System.Text.Json;
using UnityEngine;

namespace Kettle.Compat.Editing
{
    /// <summary>
    /// Plain-language asks ("make the mist thicker by the pond") that the command grammar doesn't cover, handed to
    /// whatever answers them (docs/EditorLook.md, the command bar's Ask group; M12). The engine names no AI: the
    /// provider is pluggable, and the one built in is a folder that agents watch (KETTLE_ASKS, else <c>.asks</c> in the
    /// edit layer). An ask is written as <c>{id}.ask.json</c> <c>{"id","question","who","asked","context"}</c> (context
    /// is <see cref="EditContext.Describe"/>: the selection, what's pointed at, the view). The agent answers with
    /// <c>{id}.answer.txt</c> (any text) and makes its changes through the command inbox, so they land in the change feed
    /// under its own name. Answers are read once a second while asks are open.
    /// </summary>
    public static class Asks
    {
        public sealed class Ask
        {
            public int Id;
            public string Question, Who, Answer;
            public float AskedAt;
            public bool Answered => Answer != null;
        }

        public interface IProvider
        {
            string Name { get; }
            /// <summary>Whether anything is there to answer (sentences voice doesn't understand go to it only then).</summary>
            bool Ready { get; }
            void Post(Ask ask, string context);
            /// <summary>Called once a second while asks are open; returns true when it filled in answers.</summary>
            bool Poll(List<Ask> open);
        }

        static readonly List<Ask> all = new List<Ask>(), open = new List<Ask>();
        static int nextId = 1;
        static float nextPoll;
        static bool installed;
        public static IProvider Provider = new FolderProvider();
        public static IReadOnlyList<Ask> List => all;
        public static event Action<Ask> Answered;

        /// <summary>Sends a question on; returns the ask (its answer comes later through <see cref="Answered"/>).</summary>
        public static Ask Post(string question, string who = "typed")
        {
            if (!installed) { installed = true; PlayerLoop.EarlyUpdate += Poll; }
            var a = new Ask { Id = nextId++, Question = question.Trim(), Who = who, AskedAt = Time.realtimeSinceStartup };
            all.Add(a); open.Add(a);
            string ctx;
            try { ctx = EditContext.Describe(); } catch (Exception e) { ctx = "{}"; Log.Warn("asks: context: " + e.Message); }
            Provider.Post(a, ctx);
            using (EditCommands.As(who)) EditCommands.Note($"asked: {a.Question}", $"#{a.Id} to {Provider.Name}");
            Log.Info($"ask #{a.Id} [{who}] \"{a.Question}\" → {Provider.Name}");
            return a;
        }

        static void Poll()
        {
            if (open.Count == 0 || Time.realtimeSinceStartup < nextPoll) return;
            nextPoll = Time.realtimeSinceStartup + 1f;
            if (!Provider.Poll(open)) return;
            for (int i = open.Count - 1; i >= 0; i--)
            {
                var a = open[i];
                if (!a.Answered) continue;
                open.RemoveAt(i);
                using (EditCommands.As(Provider.Name)) EditCommands.Note($"answer #{a.Id}: {Short(a.Answer)}", a.Question);
                Log.Info($"ask #{a.Id} answered: {a.Answer}");
                Answered?.Invoke(a);
            }
        }

        static string Short(string s) { s = s.Replace('\n', ' ').Trim(); return s.Length > 80 ? s.Substring(0, 79) + "…" : s; }

        /// <summary>The built-in provider: a folder agents watch (see the class summary).</summary>
        public sealed class FolderProvider : IProvider
        {
            public string Folder;
            public string Name => "agents";
            public bool Ready => Resolve() is string f && Directory.Exists(f);

            string Resolve()
            {
                if (Folder != null) return Folder;
                var env = Environment.GetEnvironmentVariable("KETTLE_ASKS");
                if (!string.IsNullOrEmpty(env)) return Folder = env;
                var root = Kettle.Compat.Loading.AssetLoader.Db?.EditRoot;
                return root != null ? Folder = Path.Combine(root, ".asks") : null;
            }

            public void Post(Ask ask, string context)
            {
                var f = Resolve();
                if (f == null) { Log.Warn("asks: no folder (no edit layer and no KETTLE_ASKS)"); return; }
                Directory.CreateDirectory(f);
                // ids restart each run: name the file by the run as well so an old answer can't match a new ask
                string name = Stem(ask);
                using var s = File.Create(Path.Combine(f, name + ".ask.json"));
                using var w = new Utf8JsonWriter(s, new JsonWriterOptions { Indented = true });
                w.WriteStartObject();
                w.WriteString("id", name);
                w.WriteString("question", ask.Question);
                w.WriteString("who", ask.Who);
                w.WriteString("asked", DateTime.UtcNow.ToString("o"));
                w.WritePropertyName("context");
                try { using var doc = JsonDocument.Parse(context); doc.RootElement.WriteTo(w); } catch { w.WriteStringValue(context); }
                w.WriteEndObject();
            }

            static readonly string run = DateTime.UtcNow.ToString("yyyyMMdd-HHmmss");
            static string Stem(Ask a) => $"{run}-{a.Id}";

            public bool Poll(List<Ask> open)
            {
                var f = Resolve();
                if (f == null || !Directory.Exists(f)) return false;
                bool any = false;
                foreach (var a in open)
                {
                    var p = Path.Combine(f, Stem(a) + ".answer.txt");
                    if (!File.Exists(p)) continue;
                    try { a.Answer = File.ReadAllText(p).Trim(); any = true; }
                    catch (IOException) { }   // still being written: next second
                }
                return any;
            }
        }
    }
}
