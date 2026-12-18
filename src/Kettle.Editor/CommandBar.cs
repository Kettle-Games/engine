using System;
using System.Collections;
using System.Collections.Generic;
using System.Globalization;
using System.Numerics;
using System.Reflection;
using ImGuiNET;
using Kettle.Compat;
using Kettle.Compat.Editing;
using Kettle.Compat.Loading;
using UnityEngine;
using Object = UnityEngine.Object;
using Vector2 = System.Numerics.Vector2;

namespace Kettle.Editor
{
    // E6, the command bar (docs/EditorLook.md, "One command bar"): type or talk; it finds anything and takes asks.
    // Results come grouped, best group first: Values (the selection's and the loaded profiles' fields, with "jump height
    // 3" setting one), Objects (by name in the loaded scenes), Do (the editor's actions, every named command, and
    // sentences the grammar understands), Assets (profiles and materials to inspect, models to import), and Ask (a
    // sentence handed to whatever answers asks: agents, M12). Matching is fuzzy (VS Code style: substrings first, then
    // the letters in order, word starts preferred). With nothing typed it shows what was run recently. Ctrl K opens it,
    // in Play too.
    public static partial class EditorApp
    {
        enum HitGroup { Recent, Values, Objects, Do, Assets, Ask }
        static readonly string[] GroupNames = { "Recent", "Values", "Objects", "Do", "Assets", "Ask" };

        sealed class Hit
        {
            public HitGroup Group;
            public string Label, Detail;
            public int Score;
            public Action Run;
            public bool Fill;   // Enter puts Label into the bar to finish (a command that needs arguments)
            public string Rich, RichQuery;   // the label with its matched letters lit (Kettle.UI rich text), for that query
        }

        static bool commandOpen, commandFocus, commandForced;
        static int commandPick;
        static string commandLast;
        static readonly List<Hit> commandHits = new List<Hit>();
        static readonly List<Hit> recent = new List<Hit>();
        const int PerGroup = 4, MaxHits = 14;

        static string CommandText() => commandText.Text.Trim();

        static void SetCommandText(string s)
        {
            commandText.Set(s);
            commandLast = null;
        }

        static void CloseCommand()
        {
            commandText.Clear();
            commandOpen = commandForced = false; commandPick = 0; commandHits.Clear(); commandLast = null;
            chrome?.Ui.StopEditing();
            playBar = false;
        }

        static void RunCommand(int i)
        {
            var hit = commandHits[i];
            if (hit.Fill)
            {
                // a command that wants arguments: put it in the bar and let them finish it
                SetCommandText(hit.Label + " ");
                commandFocus = true; commandPick = 0;
                return;
            }
            CloseCommand();
            if (hit.Group != HitGroup.Recent)
            {
                recent.RemoveAll(r => r.Label == hit.Label);
                recent.Insert(0, new Hit { Group = HitGroup.Recent, Label = hit.Label, Detail = GroupNames[(int)hit.Group], Run = hit.Run });
                if (recent.Count > 6) recent.RemoveAt(recent.Count - 1);
            }
            Log.Info($"command bar: {GroupNames[(int)hit.Group]} · {hit.Label}");
            using (EditCommands.As("typed")) hit.Run();
        }

        // ------------------------------------------------------------------ finding

        /// <summary>What the bar offers for some text, grouped and ranked.</summary>
        static void FindCommands(string q)
        {
            commandHits.Clear();
            if (q.Length == 0)
            {
                foreach (var r in recent) commandHits.Add(r);
                if (commandHits.Count == 0)
                    commandHits.Add(new Hit { Group = HitGroup.Recent, Label = "Type a value, an object, an action or a question", Detail = "", Run = () => { } });
                commandPick = 0;
                return;
            }
            var found = new List<Hit>();
            FindDo(q, found);
            FindValues(q, found);
            FindObjects(q, found);
            FindAssets(q, found);
            // a sentence nothing else understood: ask
            if (q.IndexOf(' ') > 0)
            {
                bool understood = found.Exists(h => (h.Group == HitGroup.Do && h.Score >= 1000) || h.Score >= 450);
                if (!understood)
                {
                    var said = q;
                    var prov = Asks.Provider;
                    found.Add(new Hit
                    {
                        Group = HitGroup.Ask, Label = q, Score = 40,
                        Detail = prov.Ready ? "ask " + prov.Name : "ask " + prov.Name + " (none listening yet)",
                        Run = () => { var a = Asks.Post(said, "typed"); Notify($"Asked #{a.Id}: the answer shows here and in History"); },
                    });
                }
            }
            // each group's best few, the groups in the order of their best hit
            found.Sort((a, b) => b.Score.CompareTo(a.Score));
            var best = new Dictionary<HitGroup, int>();
            var counts = new Dictionary<HitGroup, int>();
            var kept = new List<Hit>();
            var shown = new HashSet<string>();
            foreach (var h in found)
            {
                if (!shown.Add(h.Group + "|" + h.Label + "|" + h.Detail)) continue;
                counts.TryGetValue(h.Group, out int n);
                if (n >= PerGroup || kept.Count >= MaxHits) continue;
                counts[h.Group] = n + 1;
                if (!best.ContainsKey(h.Group)) best[h.Group] = h.Score;
                kept.Add(h);
            }
            kept.Sort((a, b) => a.Group == b.Group ? b.Score.CompareTo(a.Score) : best[b.Group] != best[a.Group] ? best[b.Group].CompareTo(best[a.Group]) : a.Group.CompareTo(b.Group));
            commandHits.AddRange(kept);
            commandPick = Math.Clamp(commandPick, 0, Math.Max(0, commandHits.Count - 1));
        }

        static void FindDo(string q, List<Hit> found)
        {
            void Act(string label, string keys, Action a)
            {
                int sc = Score(label, q);
                if (sc > 0) found.Add(new Hit { Group = HitGroup.Do, Label = label, Detail = keys, Score = sc + 5, Run = a });
            }
            // a sentence ("move it up 2 metres") or a command line ("set Horse Rigidbody.m_Mass 300") goes first
            if (q.IndexOf(' ') > 0 && Intents.ToCommand(q) is string line)
            {
                var said = q;
                found.Add(new Hit { Group = HitGroup.Do, Label = q, Detail = line, Score = 1000, Run = () => Voice.Submit(said, "typed") });
            }
            Act("Save", "Ctrl+S", Save);
            Act("Undo", "Ctrl+Z", Undo);
            Act("Redo", "Ctrl+Y", Redo);
            Act(PlayerLoop.Paused ? "Resume the game" : "Pause the game", "click Live", () => PlayerLoop.Paused = !PlayerLoop.Paused);
            Act(Open ? "Play" : "Edit", "F1", () => SetMode(!Open));
            if (Offers("Hierarchy")) Act("Show the hierarchy", "H", () => { if (!Open) SetMode(true); showHierarchy = true; });
            if (Offers("History")) Act("Show the history", "Ctrl+H", () => { if (!Open) SetMode(true); showHistory = true; });
            if (Offers("Jobs")) Act("Show the jobs", null, () => { if (!Open) SetMode(true); showJobs = true; });
            if (Offers("Frame")) Act("Show the frame time", null, () => { if (!Open) SetMode(true); showFrame = true; });
            if (Offers("sculpt")) Act("Sculpt the terrain", "T", () => { if (!Open) SetMode(true); SetTerrainMode(true); });
            if (Workspaces.Count > 1) foreach (var ws in Workspaces) { var n = ws.Name; Act("Workspace: " + n, null, () => { if (!Open) SetMode(true); UseWorkspace(n); }); }
            // scenes: open one in place, or make one ("new scene <name>")
            foreach (var sc in ProjectScenes())
            {
                var path = sc.Path;
                Act("Open scene " + sc.Name, sc.BuildIndex >= 0 ? "build " + sc.BuildIndex : "scene", () => Notify(OpenScene(path)));
            }
            if (q.StartsWith("new scene ", StringComparison.OrdinalIgnoreCase) && q.Length > 10)
            {
                var nm = q.Substring(10).Trim();
                found.Add(new Hit { Group = HitGroup.Do, Label = "New scene " + nm, Detail = "in the edit layer", Score = 1100, Run = () => Notify(NewScene(nm)) });
            }
            else Act("New scene…", null, () => { SetCommandText("new scene "); commandFocus = true; commandOpen = true; });
            Act("Frame the selection", "F", FrameSelected);
            Act("Duplicate the selection", "Ctrl+D", () => { if (Selected) DuplicateSelected(); });
            Act("Delete the selection", "Del", () => { if (Selected) DeleteSelected(); });
            Act("Mark a checkpoint", null, () => { SetCommandText("checkpoint "); commandFocus = true; commandOpen = true; });
            foreach (var name in Theme.Available()) { var n = name; Act("Theme: " + n, null, () => Theme.Use(n)); }
            // the named commands (M12): the name finishes in the bar; a typed line with arguments runs as it is
            var first = q.Split(' ', 2)[0];
            foreach (var (name, usage, help) in Commands.List())
            {
                if (q.Length > name.Length && string.Equals(first, name, StringComparison.OrdinalIgnoreCase))
                {
                    if (found.Exists(h => h.Score >= 1000)) continue;
                    var l = q;
                    found.Add(new Hit { Group = HitGroup.Do, Label = l, Detail = help, Score = 900, Run = () => Notify(Commands.Run(l, "typed")) });
                    continue;
                }
                int sc = Math.Max(Score(name, q), Score(help, q) / 2);
                if (sc <= 0) continue;
                bool args = usage.IndexOf('<') >= 0;
                var nm = name;
                found.Add(new Hit { Group = HitGroup.Do, Label = name, Detail = args ? usage.Substring(name.Length).Trim() : help, Score = sc, Fill = args, Run = () => Notify(Commands.Run(nm, "typed")) });
            }
        }

        // values: the selection's components, then every loaded profile (ScriptableObject)
        static readonly List<Component> barComponents = new List<Component>();
        static readonly List<ScriptableObject> barAssets = new List<ScriptableObject>();

        static void FindValues(string q, List<Hit> found)
        {
            // "jump height 3", "jump height = 3", "jump height to 3": set it
            string name = q, value = null;
            int sp = q.LastIndexOf(' ');
            if (sp > 0)
            {
                var last = q.Substring(sp + 1);
                if (float.TryParse(last, NumberStyles.Float, CultureInfo.InvariantCulture, out _) || last is "on" or "off" or "true" or "false")
                {
                    value = last;
                    name = q.Substring(0, sp).Trim();
                    if (name.EndsWith(" to", StringComparison.OrdinalIgnoreCase)) name = name.Substring(0, name.Length - 3).Trim();
                    name = name.TrimEnd('=', ' ');
                }
            }
            if (Selected)
            {
                barComponents.Clear();
                Selected.GetComponents(barComponents);
                foreach (var c in barComponents)
                    if (c != null && c is not Transform && c.GetType().Assembly != typeof(Object).Assembly) ValuesOf(c, name, value, found, 30);
            }
            barAssets.Clear();
            AssetLoader.LoadedAssets(barAssets);
            int n = 0;
            foreach (var a in barAssets)
            {
                if (++n > 400) break;
                ValuesOf(a, name, value, found, 0);
            }
        }

        static void ValuesOf(Object owner, string q, string value, List<Hit> found, int bonus)
        {
            foreach (var f in SerializedFields(owner.GetType()))
            {
                var ft = f.FieldType;
                bool simple = ft.IsPrimitive || ft.IsEnum || ft == typeof(string) || ft == typeof(UnityEngine.Vector2) || ft == typeof(UnityEngine.Vector3) || ft == typeof(Color);
                if (!simple) continue;
                string nice = Nice(f.Name);
                int sc = Score(nice, q);
                string where = null;
                if (sc <= 0)
                {
                    // the owner's name may be part of it: "player movement jump height"
                    if (q.IndexOf(' ') < 0) continue;
                    where = Where(owner);
                    sc = Score(nice + " " + where, q) - 30;
                    if (sc <= 0) continue;
                }
                where ??= Where(owner);
                object v = f.GetValue(owner);
                var o = owner; var path = f.Name;
                bool settable = value != null && (ft == typeof(float) || ft == typeof(int) || ft == typeof(double) || ft == typeof(bool));
                if (settable)
                {
                    var val = value is "on" ? "true" : value is "off" ? "false" : value;
                    found.Add(new Hit
                    {
                        Group = HitGroup.Values, Label = $"{nice} → {val}", Detail = $"now {Show(v)} · {where}", Score = sc + bonus + 60,
                        Run = () => { if (EditCommands.Set(o, path, val)) ShowValue(o, path); else Notify($"Couldn't set {nice} to {val}"); },
                    });
                }
                else if (value == null)
                    found.Add(new Hit { Group = HitGroup.Values, Label = nice, Detail = $"{Show(v)} · {where}", Score = sc + bonus, Run = () => ShowValue(o, path) });
            }
        }

        static string Where(Object owner) => owner is Component c
            ? (c.gameObject.name == Nice(c.GetType().Name) ? c.gameObject.name : $"{c.gameObject.name} · {Nice(c.GetType().Name)}")
            : owner.name;

        /// <summary>Opens the inspector on a value: its object or profile, the card unfolded, filtered to it and lit.</summary>
        static void ShowValue(Object owner, string path)
        {
            if (!Open) SetMode(true);
            if (owner is Component c) { Select(c.gameObject); expandComponent = c.GetType().Name; }
            else Inspect(owner);
            inspectorFilter = Nice(path);
            litField = path; litUntil = Time.realtimeSinceStartup + 2f;
        }

        static string Show(object v) => v switch
        {
            null => "none",
            float f => f.ToString("0.###", CultureInfo.InvariantCulture),
            double d => d.ToString("0.###", CultureInfo.InvariantCulture),
            bool b => b ? "on" : "off",
            string s => s.Length > 24 ? "\"" + s.Substring(0, 22) + "…\"" : "\"" + s + "\"",
            UnityEngine.Vector3 v3 => FormattableString.Invariant($"{v3.x:0.##}, {v3.y:0.##}, {v3.z:0.##}"),
            UnityEngine.Vector2 v2 => FormattableString.Invariant($"{v2.x:0.##}, {v2.y:0.##}"),
            Color c => FormattableString.Invariant($"rgb {c.r:0.##} {c.g:0.##} {c.b:0.##}"),
            _ => Convert.ToString(v, CultureInfo.InvariantCulture),
        };

        static void FindObjects(string q, List<Hit> found)
        {
            int seen = 0;
            for (int si = 0; si < UnityEngine.SceneManagement.SceneManager.sceneCount; si++)
            {
                var scene = UnityEngine.SceneManagement.SceneManager.GetSceneAt(si);
                foreach (var root in scene.GetRootGameObjects()) ObjectsUnder(root.transform, q, found, 0, ref seen);
            }
        }

        static void ObjectsUnder(Transform t, string q, List<Hit> found, int depth, ref int seen)
        {
            if (t == null || ++seen > 20000) return;
            var go = t.gameObject;
            int sc = Score(go.name, q);
            if (sc > 0)
            {
                var g = go;
                // shallow objects first: "Horse" before "Horse/Saddle/Strap"
                found.Add(new Hit { Group = HitGroup.Objects, Label = go.name, Detail = t.parent != null ? "in " + t.parent.name : go.scene.name, Score = sc + 20 - Math.Min(depth * 4, 20), Run = () => { if (!Open) SetMode(true); Select(g); FrameSelected(); } });
            }
            for (int i = 0; i < t.childCount; i++) ObjectsUnder(t.GetChild(i), q, found, depth + 1, ref seen);
        }

        static void FindAssets(string q, List<Hit> found)
        {
            var db = AssetLoader.Db;
            if (db == null || q.Length < 2) return;
            foreach (var path in db.AssetPaths)
            {
                string ext = System.IO.Path.GetExtension(path).ToLowerInvariant();
                if (ext is not (".asset" or ".mat" or ".glb" or ".gltf" or ".prefab")) continue;
                string file = System.IO.Path.GetFileNameWithoutExtension(path);
                int sc = Score(file, q);
                if (sc <= 0) continue;
                var p = path;
                string dir = System.IO.Path.GetDirectoryName(path)?.Replace('\\', '/') ?? "";
                if (ext is ".glb" or ".gltf")
                    found.Add(new Hit { Group = HitGroup.Assets, Label = file, Detail = "import here · " + dir, Score = sc - 5, Run = () => Notify(Commands.Run($"import {p}", "typed")) });
                else if (ext == ".prefab")
                    found.Add(new Hit { Group = HitGroup.Assets, Label = file, Detail = "prefab · " + dir, Score = sc - 10, Run = () => { var a = AssetLoader.LoadMain(p, typeof(Object)); if (a) { if (!Open) SetMode(true); Inspect(a); } } });
                else
                    found.Add(new Hit { Group = HitGroup.Assets, Label = file, Detail = (ext == ".mat" ? "material · " : "") + dir, Score = sc - 5, Run = () => { var a = AssetLoader.LoadMain(p, typeof(Object)); if (a) { if (!Open) SetMode(true); Inspect(a); } else Notify("Couldn't load " + p); } });
            }
        }

        // ------------------------------------------------------------------ fuzzy matching

        /// <summary>How well text matches the query, 0 = not at all: a prefix beats a word start beats a substring beats
        /// the letters in order (word starts and runs counting most). Every word of the query must match.</summary>
        static int Score(string text, string q)
        {
            if (string.IsNullOrEmpty(text) || q.Length == 0) return 0;
            int total = 0;
            foreach (var word in q.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                int s = WordScore(text, word);
                if (s <= 0) return 0;
                total += s;
            }
            return total - Math.Min(text.Length, 40) / 4;
        }

        static int WordScore(string text, string w)
        {
            int at = text.IndexOf(w, StringComparison.OrdinalIgnoreCase);
            if (at == 0) return text.Length == w.Length ? 400 : 300;
            if (at > 0)
            {
                // a word start ("height" in "Jump Height", "Height" in "jumpHeight")
                for (int i = at; i >= 0; i = i > 0 ? text.IndexOf(w, i + 1, StringComparison.OrdinalIgnoreCase) : -1)
                {
                    if (i < 0) break;
                    if (WordStart(text, i)) return 220;
                    if (i + 1 >= text.Length) break;
                }
                return 150;
            }
            // the letters in order
            int score = 0, ti = 0, run = 0;
            foreach (char c in w)
            {
                int found = -1;
                for (; ti < text.Length; ti++)
                    if (char.ToLowerInvariant(text[ti]) == char.ToLowerInvariant(c)) { found = ti++; break; }
                if (found < 0) return 0;
                score += WordStart(text, found) ? 10 : 2;
                run = found > 0 && ti - 1 == found && run > 0 ? run + 1 : 1;
                score += run;
            }
            return w.Length < 2 ? 0 : 30 + score;
        }

        static bool WordStart(string s, int i) =>
            i == 0 || !char.IsLetterOrDigit(s[i - 1]) || (char.IsUpper(s[i]) && char.IsLower(s[i - 1])) || (char.IsDigit(s[i]) && !char.IsDigit(s[i - 1]));

        /// <summary>Marks the letters of label that the query matched (for drawing).</summary>
        static void Matches(string label, string q, Span<bool> mark)
        {
            foreach (var w in q.Split(' ', StringSplitOptions.RemoveEmptyEntries))
            {
                int at = label.IndexOf(w, StringComparison.OrdinalIgnoreCase);
                if (at >= 0) { for (int i = 0; i < w.Length; i++) mark[at + i] = true; continue; }
                int ti = 0;
                foreach (char c in w)
                    for (; ti < label.Length; ti++)
                        if (char.ToLowerInvariant(label[ti]) == char.ToLowerInvariant(c)) { mark[ti++] = true; break; }
            }
        }

        // ------------------------------------------------------------------ in Play

        /// <summary>Play mode shows the bar alone at the top (Ctrl K), over the game (NativeChrome draws it).</summary>
        static bool playBar;
    }
}
